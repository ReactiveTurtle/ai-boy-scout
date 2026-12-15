using Microsoft.EntityFrameworkCore;
using ModuleContracts.Sessions;
using TodoGraph.Domain.Processes;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Api.RuleReviews;

public sealed class StageRuleFindingRecheckRunner(IServiceScopeFactory scopes, IChatSessions chats, IStageRuleFindingRechecker checker, ILogger<StageRuleFindingRecheckRunner> logger)
{
    public async Task ProcessAsync(Guid id, CancellationToken hostToken)
    {
        var owner = Guid.NewGuid().ToString("N"); long epoch;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            await using var transaction = await db.Database.BeginTransactionAsync(hostToken);
            if (await Eligible(db).Where(row => row.RecheckId == id && row.LeaseUntil <= now &&
                    (row.Phase == "Queued" || row.Phase == "Ready" || row.Phase == "Sending" || row.Phase == "CreatingChat"))
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.LeaseOwner, owner).SetProperty(row => row.LeaseUntil, now + 60000)
                    .SetProperty(row => row.Epoch, row => row.Epoch + 1), hostToken) != 1) return;
            epoch = await db.StageRuleFindingRecheckDispatches.Where(row => row.RecheckId == id).Select(row => row.Epoch).SingleAsync(hostToken);
            await transaction.CommitAsync(hostToken);
        }
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(hostToken); lifetime.CancelAfter(TimeSpan.FromMinutes(10));
        var heartbeat = KeepAliveAsync(id, owner, epoch, lifetime);
        try { await RunOwnedAsync(id, owner, epoch, lifetime.Token); }
        catch (OperationCanceledException) when (hostToken.IsCancellationRequested) { } // Keep phase: restored Sending never resends.
        catch (Exception error)
        {
            logger.LogWarning(error, "Finding recheck {RecheckId} did not save a current opinion.", id);
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10)); await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleFindingRecheckDispatches.Where(row => row.RecheckId == id && row.LeaseOwner == owner && row.Epoch == epoch &&
                    (row.Phase == "Queued" || row.Phase == "Ready" || row.Phase == "Sending" || row.Phase == "CreatingChat"))
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.Phase, row => row.Phase == "CreatingChat" || row.Phase == "Sending" ? "NeedsReconciliation" : "Blocked")
                    .SetProperty(row => row.Error, error is OperationCanceledException ? "Перепроверка прервана или потеряла полномочия." : error.Message), cleanup.Token);
        }
        finally
        {
            lifetime.Cancel(); await heartbeat;
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10)); await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleFindingRecheckDispatches.Where(row => row.RecheckId == id && row.LeaseOwner == owner && row.Epoch == epoch)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.LeaseOwner, (string?)null).SetProperty(row => row.LeaseUntil, 0L), cleanup.Token);
        }
    }
    private async Task RunOwnedAsync(Guid id, string owner, long epoch, CancellationToken token)
    {
        var work = await FreshAsync(id, owner, epoch, token); var row = work.Entry; var directory = work.Assignment.Inputs.TargetInputs.WorkingDirectory;
        if (row.Phase == "CreatingChat") throw new InvalidOperationException("Исход создания recheck чата неизвестен; повтор create запрещён.");
        if (row.Phase == "Queued")
        {
            await SetPhaseAsync(id, owner, epoch, "Queued", "CreatingChat", token);
            var chat = await chats.CreateAsync(new(StageRuleFindingRecheckDispatch.ChatTitle(id), directory, null), token); DemandChat(chat, id, directory);
            await using var scope = scopes.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            if (await Owned(db, id, owner, epoch).Where(item => item.Phase == "CreatingChat")
                .ExecuteUpdateAsync(update => update.SetProperty(item => item.ChatId, chat.ChatId).SetProperty(item => item.Phase, "Ready"), token) != 1)
                throw new UnauthorizedAccessException("Потерян lease после создания чата; нужна сверка.");
            row.ChatId = chat.ChatId;
        }
        if (row.ChatId is not { } chatId) throw new InvalidDataException("Нет зарегистрированного recheck чата.");
        DemandChat(await chats.GetAsync(chatId, token) ?? throw new InvalidDataException("Чат отсутствует в реестре."), id, directory);
        work = await FreshAsync(id, owner, epoch, token); var allowNewTurn = work.Entry.Phase == "Ready";
        if (allowNewTurn) await SetPhaseAsync(id, owner, epoch, "Ready", "Sending", token);
        else if (work.Entry.Phase != "Sending") throw new InvalidDataException("Некорректная фаза перепроверки.");
        var answer = await checker.CheckAsync(chatId, work.Assignment, allowNewTurn, async check => { await FreshAsync(id, owner, epoch, check); }, token);
        if (answer is null) throw new InvalidOperationException("Не найден сохранённый ответ неизвестной отправки; нужен reconcile, не новый model POST.");
        StageRuleFindingRecheckDispatch.Parse(answer.Raw, work.Assignment); // Never trust the adapter's supplied typed opinion as authority.
        await using var finalScope = scopes.CreateAsyncScope(); var finalDb = finalScope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        await using var transaction = await finalDb.Database.BeginTransactionAsync(token);
        if (!await Owned(finalDb, id, owner, epoch).AnyAsync(token)) throw new UnauthorizedAccessException("Поздний ответ потерявшего lease rechecker.");
        var fresh = await finalScope.ServiceProvider.GetRequiredService<StageRuleFindingRecheckDispatch>().LoadWorkAsync(id, token) ?? throw new InvalidDataException("Нет постановки.");
        var materials = finalScope.ServiceProvider.GetRequiredService<StageRuleFindingRecheckMaterials>(); await materials.DemandCurrentAsync(fresh.Assignment.Inputs, token);
        var hash = StageRuleFindingRecheckDispatch.AnswerHash(fresh.Entry, answer.Raw);
        if (await Owned(finalDb, id, owner, epoch).Where(item => item.Phase == "Sending" && item.ChatId == chatId)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.Phase, "AnswerSaved").SetProperty(item => item.AnswerText, answer.Raw)
                .SetProperty(item => item.AnswerSha256, hash).SetProperty(item => item.Error, (string?)null), token) != 1) throw new UnauthorizedAccessException("Late answer не сохранён.");
        var saved = await finalScope.ServiceProvider.GetRequiredService<StageRuleFindingRecheckDispatch>().LoadWorkAsync(id, token) ?? throw new InvalidDataException("Ответ не сохранился.");
        if (saved.Entry.Phase != "AnswerSaved" || saved.Entry.AnswerText != answer.Raw) throw new InvalidDataException("Фактический readback не совпал с ответом.");
        await materials.DemandCurrentAsync(saved.Assignment.Inputs, token);
        await transaction.CommitAsync(token);
    }
    private async Task<StageRuleFindingRecheckWork> FreshAsync(Guid id, string owner, long epoch, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        if (!await Owned(db, id, owner, epoch).AnyAsync(token)) throw new UnauthorizedAccessException("Rechecker остановлен, заменён или потерял lease.");
        var work = await scope.ServiceProvider.GetRequiredService<StageRuleFindingRecheckDispatch>().LoadWorkAsync(id, token) ?? throw new InvalidDataException("Нет постановки.");
        await scope.ServiceProvider.GetRequiredService<StageRuleFindingRecheckMaterials>().DemandCurrentAsync(work.Assignment.Inputs, token); return work;
    }
    private async Task SetPhaseAsync(Guid id, string owner, long epoch, string before, string after, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        if (await Owned(scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(), id, owner, epoch).Where(row => row.Phase == before)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.Phase, after), token) != 1) throw new UnauthorizedAccessException("Фаза перепроверки изменилась.");
    }
    private static void DemandChat(ChatInfo chat, Guid id, string directory)
    {
        if (chat.ChatId == Guid.Empty || chat.Title != StageRuleFindingRecheckDispatch.ChatTitle(id) ||
            !Path.GetFullPath(chat.Directory).Equals(directory, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InvalidDataException("Чат не принадлежит этому recheck/каталогу.");
    }
    private static IQueryable<StageRuleFindingRecheckDispatchRecord> Owned(TodoGraphDbContext db, Guid id, string owner, long epoch)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return Eligible(db).Where(row => row.RecheckId == id && row.LeaseOwner == owner && row.Epoch == epoch && row.LeaseUntil > now &&
            (row.Phase == "Queued" || row.Phase == "CreatingChat" || row.Phase == "Ready" || row.Phase == "Sending"));
    }
    internal static IQueryable<StageRuleFindingRecheckDispatchRecord> Eligible(TodoGraphDbContext db) => db.StageRuleFindingRecheckDispatches.Where(row =>
        db.StageRuleFindingRechecks.Any(job => job.Id == row.RecheckId && db.StageRuleFixClaims.Any(claim => claim.Id == job.ClaimId &&
            db.StageRuleFixClaimHeads.Any(head => head.SourceAttemptId == claim.SourceAttemptId && head.FindingId == claim.FindingId && head.LastClaimSha256 == claim.ClaimSha256) &&
            db.StageRuleDispatchRounds.Any(manifest => manifest.RoundId == claim.TargetRoundId && manifest.IsCurrent && db.StageRuleCheckBatches.Any(batch => batch.Id == manifest.BatchId &&
                db.ProcessRuns.Any(run => run.Id == batch.RunId && run.CurrentStageExecutionId == batch.ExecutionId &&
                    (run.Status == ProcessRunStatus.Running || run.Status == ProcessRunStatus.WaitingForUser || run.Status == ProcessRunStatus.Blocked) &&
                    !db.TaskSupplements.Any(supplement => supplement.TaskId == run.ProjectTaskId && supplement.BlocksExecution) &&
                    (db.RepositoryWorkspaces.Any(workspace => workspace.Id == run.WorkspaceId && !workspace.IsArchived) ||
                     db.Projects.Any(project => project.Tasks.Any(task => task.Id == run.ProjectTaskId && !task.IsArchived)))))))));
    private async Task KeepAliveAsync(Guid id, string owner, long epoch, CancellationTokenSource lifetime)
    {
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(10), lifetime.Token); await using var scope = scopes.CreateAsyncScope();
                if (await Owned(scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(), id, owner, epoch)
                    .ExecuteUpdateAsync(update => update.SetProperty(row => row.LeaseUntil, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 60000), lifetime.Token) != 1)
                { lifetime.Cancel(); return; }
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) { logger.LogWarning(error, "Finding recheck lease lost."); lifetime.Cancel(); }
    }
}

public sealed class StageRuleFindingRecheckWorker(IServiceScopeFactory scopes, StageRuleFindingRecheckRunner runner, ILogger<StageRuleFindingRecheckWorker> logger) : BackgroundService
{
    public async Task ProcessPendingAsync(CancellationToken token)
    {
        Guid[] pending; await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            pending = await StageRuleFindingRecheckRunner.Eligible(db).AsNoTracking().Where(row => row.LeaseUntil <= now &&
                (row.Phase == "Queued" || row.Phase == "CreatingChat" || row.Phase == "Ready" || row.Phase == "Sending"))
                .OrderBy(row => row.RecheckId).Select(row => row.RecheckId).Take(20).ToArrayAsync(token);
        }
        foreach (var id in pending) await runner.ProcessAsync(id, token);
    }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await ProcessPendingAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogWarning(error, "Finding recheck worker will retry pending reads."); }
            try { await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); } catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
}
