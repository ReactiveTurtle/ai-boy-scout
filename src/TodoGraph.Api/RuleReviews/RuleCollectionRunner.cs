using Microsoft.EntityFrameworkCore;
using ModuleContracts.Sessions;
using TodoGraph.Domain.RuleReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.RuleReviews;

namespace TodoGraph.Api.RuleReviews;

public sealed class RuleCollectionRunner(IServiceScopeFactory scopes, IChatSessions chats, IRuleCollectionAgent agent, ILogger<RuleCollectionRunner> logger)
{
    public async Task ProcessAsync(Guid id, CancellationToken hostToken)
    {
        var owner = Guid.NewGuid().ToString("N"); var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            if (await db.ProjectRuleCollections.Where(row => row.Id == id && row.LeaseUntil <= now &&
                    (row.Status == "Queued" || row.Status == "CreatingChat" || row.Status == "Collecting"))
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.LeaseOwner, owner).SetProperty(row => row.LeaseUntil, now + 60000), hostToken) != 1) return;
        }
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(hostToken);
        var heartbeat = KeepAliveAsync(id, owner, lifetime);
        try { await RunOwnedAsync(id, owner, lifetime.Token); }
        catch (OperationCanceledException) when (hostToken.IsCancellationRequested) { }
        catch (Exception error)
        {
            logger.LogWarning(error, "Project rule collection {CollectionId} did not produce a usable draft.", id);
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await using var scope = scopes.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            await db.ProjectRuleCollections.Where(row => row.Id == id && row.LeaseOwner == owner && row.LeaseUntil > now &&
                    (row.Status == "Queued" || row.Status == "CreatingChat" || row.Status == "Collecting"))
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.Status, row => row.Status == "CreatingChat" ? "NeedsReconciliation" : "Failed")
                    .SetProperty(row => row.Error, error is OperationCanceledException ? "Сборщик прерван или истёк срок ожидания." : error.Message)
                    .SetProperty(row => row.CompletedAt, row => row.Status == "CreatingChat" ? (long?)null : now)
                    .SetProperty(row => row.Revision, row => row.Revision + 1), cleanup.Token);
        }
        finally
        {
            lifetime.Cancel(); await heartbeat;
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await using var scope = scopes.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            await db.ProjectRuleCollections.Where(row => row.Id == id && row.LeaseOwner == owner)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.LeaseOwner, (string?)null).SetProperty(row => row.LeaseUntil, 0L), cleanup.Token);
        }
    }

    private async Task RunOwnedAsync(Guid id, string owner, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        var row = await db.ProjectRuleCollections.AsNoTracking().SingleAsync(item => item.Id == id, token);
        var input = ProjectStageRulePublications.ReadInput(row);
        if (input.ContractVersion != RuleCollection.ContractVersion) throw new InvalidOperationException("Контракт сборщика изменился; начните новый сбор.");
        await DemandAsync(id, owner, token);
        if (row.Status == "CreatingChat") throw new InvalidOperationException("Исход создания чата неизвестен. Сверьте существующий зарегистрированный чат; слепой повтор запрещён.");
        if (row.Status == "Queued")
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (await db.ProjectRuleCollections.Where(item => item.Id == id && item.LeaseOwner == owner && item.LeaseUntil > now && item.Status == "Queued")
                .ExecuteUpdateAsync(update => update.SetProperty(item => item.Status, "CreatingChat").SetProperty(item => item.Revision, item => item.Revision + 1), token) != 1)
                throw new UnauthorizedAccessException("Сбор потерял lease до создания чата.");
            var chat = await chats.CreateAsync(new(RuleCollectionService.ChatTitle(id), input.Directory, null), token);
            now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (await db.ProjectRuleCollections.Where(item => item.Id == id && item.LeaseOwner == owner && item.LeaseUntil > now && item.Status == "CreatingChat")
                .ExecuteUpdateAsync(update => update.SetProperty(item => item.ChatId, chat.ChatId).SetProperty(item => item.Status, "Collecting")
                    .SetProperty(item => item.Revision, item => item.Revision + 1), token) != 1)
                throw new UnauthorizedAccessException("Сбор потерял lease после создания чата; результат создания требует сверки.");
            row.ChatId = chat.ChatId;
        }
        if (row.ChatId is not { } chatId) throw new InvalidOperationException("У сборщика отсутствует зарегистрированный чат.");
        var draft = await agent.CollectAsync(id, chatId, input, check => DemandAsync(id, owner, check), token);
        RuleCollection.Validate(id, input, ProjectStageRulePublications.StageIds(input), draft);
        var json = RuleReviewJson.Write(draft);
        if (json.Length > 256000) throw new InvalidOperationException("Черновик сборщика превышает лимит.");
        var completed = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (await db.ProjectRuleCollections.Where(item => item.Id == id && item.LeaseOwner == owner && item.LeaseUntil > completed && item.Status == "Collecting")
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.DraftJson, json)
                .SetProperty(item => item.Status, draft.Sources.Any(source => source.Status == "Blocked") ? "PartialDraft" : "Draft")
                .SetProperty(item => item.CompletedAt, completed).SetProperty(item => item.Error, (string?)null)
                .SetProperty(item => item.Revision, item => item.Revision + 1), token) != 1)
            throw new UnauthorizedAccessException("Поздний ответ отменённого или потерявшего lease сборщика не принят.");
    }

    private async Task DemandAsync(Guid id, string owner, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (!await db.ProjectRuleCollections.AsNoTracking().AnyAsync(row => row.Id == id && row.LeaseOwner == owner && row.LeaseUntil > now &&
                (row.Status == "Queued" || row.Status == "CreatingChat" || row.Status == "Collecting"), token))
            throw new UnauthorizedAccessException("Сбор отменён или потерял lease.");
    }
    private async Task KeepAliveAsync(Guid id, string owner, CancellationTokenSource lifetime)
    {
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(10), lifetime.Token);
                await DemandAsync(id, owner, lifetime.Token);
                await using var scope = scopes.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
                var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                if (await db.ProjectRuleCollections.Where(row => row.Id == id && row.LeaseOwner == owner && row.LeaseUntil > now &&
                        (row.Status == "Queued" || row.Status == "CreatingChat" || row.Status == "Collecting"))
                    .ExecuteUpdateAsync(update => update.SetProperty(row => row.LeaseUntil, now + 60000), lifetime.Token) != 1) { lifetime.Cancel(); return; }
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) { logger.LogWarning(error, "Rule collector lease lost."); lifetime.Cancel(); }
    }
}

public sealed class RuleCollectionWorker(IServiceScopeFactory scopes, RuleCollectionRunner runner, ILogger<RuleCollectionWorker> logger) : BackgroundService
{
    public async Task ProcessPendingAsync(CancellationToken token)
    {
        Guid[] ids;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            ids = await db.ProjectRuleCollections.AsNoTracking().Where(row => row.LeaseUntil <= now &&
                    (row.Status == "Queued" || row.Status == "CreatingChat" || row.Status == "Collecting"))
                .OrderBy(row => row.CreatedAt).Select(row => row.Id).Take(20).ToArrayAsync(token);
        }
        foreach (var id in ids) await runner.ProcessAsync(id, token);
    }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await ProcessPendingAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogWarning(error, "Rule collector will resume saved requests."); }
            try { await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); } catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
}
