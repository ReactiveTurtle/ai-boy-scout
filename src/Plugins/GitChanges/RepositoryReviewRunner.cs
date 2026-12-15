using Microsoft.EntityFrameworkCore;
using ModuleContracts.Sessions;
using ModuleContracts.Plugins;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace TodoGraph.GitChangesPlugin;

public sealed class RepositoryReviewRunner(IServiceScopeFactory scopes, IChatSessions chats, IReadOnlyChatRuns runs, ILogger<RepositoryReviewRunner> logger)
{
    public async Task ProcessAsync(Guid id, CancellationToken hostToken)
    {
        var owner = Guid.NewGuid().ToString("N"); var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<RepositoryReviewDbContext>();
            var project = await db.RepositoryReviewJobs.Where(x => x.Id == id).Select(x => x.ProjectId).SingleAsync(hostToken);
            await ReviewAdmission.DemandAsync(scope.ServiceProvider, project, hostToken);
            if (await db.RepositoryReviewJobs.Where(x => x.Id == id && x.LeaseUntil <= now && (x.Status == "Queued" || x.Status == "Running"))
                .ExecuteUpdateAsync(update => update.SetProperty(x => x.LeaseOwner, owner).SetProperty(x => x.LeaseUntil, now + 120000).SetProperty(x => x.Status, "Running"), hostToken) != 1) return;
        }
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(hostToken);
        var heartbeat = Heartbeat(id, owner, lifetime);
        try
        {
            while (true)
            {
                await using var scope = scopes.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<RepositoryReviewDbContext>();
                await Demand(db, id, owner, lifetime.Token);
                var item = await db.RepositoryReviewItems.AsNoTracking().Where(x => x.JobId == id && (x.Status == "Pending" || x.Status == "CreatingChat" || x.Status == "Awaiting"))
                    .OrderBy(x => x.Sequence).FirstOrDefaultAsync(lifetime.Token);
                if (item is null)
                {
                    if (await db.RepositoryReviewItems.AnyAsync(x => x.JobId == id && x.Status != "Answered" && x.Status != "NeedsClarification" && x.Status != "Blocked" && x.Status != "Failed", lifetime.Token))
                        throw new InvalidOperationException("Неизвестная историческая фаза ревью сохранена как fence. Автоматическое завершение/повтор запрещены; требуется адресное восстановление исходной операции.");
                    var failed = await db.RepositoryReviewItems.AnyAsync(x => x.JobId == id && x.Status == "Failed", lifetime.Token);
                    await db.RepositoryReviewJobs.Where(x => x.Id == id && x.LeaseOwner == owner).ExecuteUpdateAsync(update =>
                        update.SetProperty(x => x.Status, failed ? "CompletedWithIssues" : "Completed").SetProperty(x => x.ActiveScope, (string?)null)
                            .SetProperty(x => x.CompletedAt, DateTimeOffset.UtcNow), lifetime.Token);
                    break;
                }
                await ProcessItem(id, owner, item, lifetime.Token);
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) { logger.LogWarning(error, "Repository review job {JobId} will resume from its durable phase.", id); }
        finally
        {
            lifetime.Cancel(); await heartbeat;
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<RepositoryReviewDbContext>().RepositoryReviewJobs.Where(x => x.Id == id && x.LeaseOwner == owner)
                .ExecuteUpdateAsync(update => update.SetProperty(x => x.LeaseOwner, (string?)null).SetProperty(x => x.LeaseUntil, 0L), cleanup.Token);
        }
    }

    private async Task ProcessItem(Guid jobId, string owner, RepositoryReviewItemRecord item, CancellationToken hostToken)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(hostToken); budget.CancelAfter(TimeSpan.FromMinutes(5)); var token = budget.Token;
        try
        {
            await using var scope = scopes.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<RepositoryReviewDbContext>();
            await Demand(db, jobId, owner, token);
            var job = await db.RepositoryReviewJobs.AsNoTracking().SingleAsync(x => x.Id == jobId, token);
            await ReviewAdmission.DemandAsync(scope.ServiceProvider, job.ProjectId, token);
            if (item.Status == "CreatingChat") throw new InvalidOperationException("Исход создания native-чата неизвестен. Автоматическое повторное создание запрещено.");
            if (item.Status == "Pending")
            {
                await db.RepositoryReviewItems.Where(x => x.Id == item.Id && x.Status == "Pending").ExecuteUpdateAsync(update => update.SetProperty(x => x.Status, "CreatingChat"), token);
                var created = await chats.CreateAsync(new("Ответ на замечание worktree · " + item.CommentId.ToString("N"), job.Directory, null), token);
                await Demand(db, jobId, owner, token);
                await db.RepositoryReviewItems.Where(x => x.Id == item.Id && x.Status == "CreatingChat")
                    .ExecuteUpdateAsync(update => update.SetProperty(x => x.ChatId, created.ChatId).SetProperty(x => x.Status, "Awaiting"), token);
                item.ChatId = created.ChatId;
            }
            if (item.ChatId is not { } chatId) throw new InvalidOperationException("Зарегистрированный чат замечания отсутствует.");
            // Awaiting is the historical durable unknown-admission fence. Never submit a replacement input.
            var text = await runs.RunAsync(new(chatId, job.Directory, "worktree-review", RepositoryReviewAgent.InstructionsFor(item.ContextJson),
                "msg_worktree_review_" + item.Id.ToString("N"), item.ContextJson, job.Model, job.Variant, item.Status != "Awaiting") { InterruptOnFailure = true },
                () => Guard(), () => Guard(), token);
            var answer = RepositoryReviewAgent.Parse(text, item.CommentId);
            async Task Guard()
            {
                await using var guarded = scopes.CreateAsyncScope();
                await ReviewAdmission.DemandAsync(guarded.ServiceProvider, job.ProjectId, token);
                await Demand(guarded.ServiceProvider.GetRequiredService<RepositoryReviewDbContext>(), jobId, owner, token);
            }
            if (answer.CommentId != item.CommentId || answer.Outcome is not ("Answered" or "NeedsClarification" or "Blocked") || string.IsNullOrWhiteSpace(answer.Reply) || answer.Reply.Length > 8000)
                throw new InvalidOperationException("Ответ не соответствует назначенному замечанию.");
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            await Demand(db, jobId, owner, token);
            await ReviewAdmission.DemandAsync(scope.ServiceProvider, job.ProjectId, token);
            await db.RepositoryReviewItems.Where(x => x.Id == item.Id && x.Status == "Awaiting").ExecuteUpdateAsync(update => update
                .SetProperty(x => x.Status, answer.Outcome).SetProperty(x => x.Reply, answer.Reply).SetProperty(x => x.Error, (string?)null)
                .SetProperty(x => x.CompletedAt, DateTimeOffset.UtcNow), token);
            await transaction.CommitAsync(token); // Never updates comment.Resolved or any Task/ProcessRun.
        }
        catch (OperationCanceledException) when (hostToken.IsCancellationRequested) { throw; }
        catch (UnauthorizedAccessException) { throw; } // Disabled owner/lost lease suspends, never rewrites a queued phase.
        catch (Exception error)
        {
            logger.LogWarning(error, "Worktree comment {CommentId} has an explicit review failure.", item.CommentId);
            await using var scope = scopes.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<RepositoryReviewDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync(hostToken);
            await Demand(db, jobId, owner, hostToken);
            await db.RepositoryReviewItems.Where(x => x.Id == item.Id && (x.Status == "Pending" || x.Status == "CreatingChat" || x.Status == "Awaiting"))
                .ExecuteUpdateAsync(update => update.SetProperty(x => x.Status, "Failed")
                    .SetProperty(x => x.Error, error is OperationCanceledException ? "Истекло ожидание ответа модели. Замечание остаётся открытым." : error.Message)
                    .SetProperty(x => x.CompletedAt, DateTimeOffset.UtcNow), hostToken);
            await transaction.CommitAsync(hostToken);
        }
    }

    private static async Task Demand(RepositoryReviewDbContext db, Guid id, string owner, CancellationToken token)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (!await db.RepositoryReviewJobs.AnyAsync(x => x.Id == id && x.Status == "Running" && x.LeaseOwner == owner && x.LeaseUntil > now, token))
            throw new UnauthorizedAccessException("Обработка ревью потеряла lease. Ответ не опубликован.");
    }
    private async Task Heartbeat(Guid id, string owner, CancellationTokenSource lifetime)
    {
        try
        {
            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(10), lifetime.Token);
                await using var scope = scopes.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<RepositoryReviewDbContext>();
                var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                if (await db.RepositoryReviewJobs.Where(x => x.Id == id && x.Status == "Running" && x.LeaseOwner == owner && x.LeaseUntil > now)
                    .ExecuteUpdateAsync(update => update.SetProperty(x => x.LeaseUntil, now + 120000), lifetime.Token) != 1) { lifetime.Cancel(); return; }
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) { logger.LogWarning(error, "Worktree review lease lost."); lifetime.Cancel(); }
    }
}

public sealed class RepositoryReviewWorker(IServiceScopeFactory scopes, ILogger<RepositoryReviewWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<RepositoryReviewDbContext>();
                var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                var pending = new List<Guid>(); var availability = new Dictionary<Guid, bool>(); long cursor = 0;
                // A disabled project's first jobs must not starve later enabled projects.
                // Bound each read, not the number of skipped durable jobs; never truncate the queue.
                while (pending.Count < 4)
                {
                    var page = await db.RepositoryReviewJobs.AsNoTracking().Where(x => x.Sequence > cursor && x.LeaseUntil <= now && (x.Status == "Queued" || x.Status == "Running") &&
                        !db.RepositoryReviewItems.Any(item => item.JobId == x.Id && item.Status != "Pending" && item.Status != "CreatingChat" && item.Status != "Awaiting" &&
                            item.Status != "Answered" && item.Status != "NeedsClarification" && item.Status != "Blocked" && item.Status != "Failed"))
                        .OrderBy(x => x.Sequence).Take(64).Select(x => new { x.Id, x.ProjectId, x.Sequence }).ToArrayAsync(stoppingToken);
                    if (page.Length == 0) break;
                    foreach (var candidate in page)
                    {
                        cursor = candidate.Sequence;
                        if (!availability.TryGetValue(candidate.ProjectId, out var enabled))
                        {
                            try { await ReviewAdmission.DemandAsync(scope.ServiceProvider, candidate.ProjectId, stoppingToken); enabled = true; }
                            catch (UnauthorizedAccessException) { enabled = false; }
                            availability[candidate.ProjectId] = enabled;
                        }
                        if (enabled) pending.Add(candidate.Id);
                        if (pending.Count == 4) break;
                    }
                    if (page.Length < 64) break;
                }
                await Task.WhenAll(pending.Select(async id =>
                {
                    await using var jobScope = scopes.CreateAsyncScope();
                    await jobScope.ServiceProvider.GetRequiredService<RepositoryReviewRunner>().ProcessAsync(id, stoppingToken);
                }));
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogWarning(error, "Worktree review queue will retry durable jobs."); }
            try { await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken); } catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
}
