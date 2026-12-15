using Microsoft.EntityFrameworkCore;
using ModuleContracts.Sessions;
using TodoGraph.Application.Processes;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.RuleReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.RuleReviews;

namespace TodoGraph.Api.RuleReviews;

public sealed class RuleReviewRunner(IServiceScopeFactory scopes, IChatSessions chats, IRuleReviewAgent agent, ILogger<RuleReviewRunner> logger)
{
    public async Task ProcessAsync(Guid id, CancellationToken hostToken)
    {
        var owner = Guid.NewGuid().ToString("N"); Guid generationId;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var candidate = await db.RuleReviewAttempts.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id, hostToken);
            if (candidate is null) return; generationId = candidate.GenerationId;
            var requirement = await db.TaskRuleReviews.AsNoTracking().SingleOrDefaultAsync(x => x.CurrentGenerationId == generationId, hostToken);
            if (requirement is null) return;
            var run = await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(requirement.TaskId, hostToken);
            var binding = RuleReviewJson.Read<RuleReviewBinding>(requirement.BindingJson);
            if (run?.CurrentStageId is not { } stage || !RuleReviewProcessBoundary.Matches(binding, run.Snapshot) ||
                stage != binding.EntryStageId && !binding.ProtectedStageIds.Contains(stage)) return;
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            if (await db.RuleReviewAttempts.Where(x => x.Id == id && x.LeaseUntil <= now &&
                    (x.Phase == "Queued" || x.Phase == "Reviewing" || x.Phase == "CreatingChat") &&
                    !db.RuleReviewAttempts.Any(other => other.LeaseUntil > now && db.RuleReviewGenerations.Any(g => g.Id == other.GenerationId && g.TaskId == requirement.TaskId)) &&
                    db.TaskRuleReviews.Any(task => task.CurrentGenerationId == generationId &&
                        db.ProcessRuns.Any(run => (run.ProjectTaskId == task.TaskId || run.WorkspaceId == task.TaskId) && run.Status != ProcessRunStatus.Stopped &&
                            run.Status != ProcessRunStatus.Stopping && run.Status != ProcessRunStatus.Completed && run.Status != ProcessRunStatus.Superseded)))
                .ExecuteUpdateAsync(update => update.SetProperty(x => x.LeaseOwner, owner).SetProperty(x => x.LeaseUntil, now + 60000), hostToken) != 1) return;
        }
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(hostToken);
        lifetime.CancelAfter(TimeSpan.FromMinutes(10));
        var heartbeat = KeepAliveAsync(id, owner, lifetime);
        try { await RunOwnedAsync(id, owner, lifetime.Token); }
        catch (OperationCanceledException) when (hostToken.IsCancellationRequested) { }
        catch (Exception error)
        {
            logger.LogWarning(error, "Rule review attempt {AttemptId} blocked; the gate remains closed.", id);
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await using var scope = scopes.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            await db.RuleReviewAttempts.Where(x => x.Id == id && x.LeaseOwner == owner)
                .ExecuteUpdateAsync(update => update.SetProperty(x => x.Phase, x => x.Phase == "Reported" || x.Phase == "Superseded" ? x.Phase : x.Phase == "CreatingChat" ? "NeedsReconciliation" : "Blocked")
                    .SetProperty(x => x.Error, error is OperationCanceledException ? "Проверка прервана или истёк срок ожидания." : error.Message), cleanup.Token);
        }
        finally
        {
            lifetime.Cancel(); await heartbeat;
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await using var scope = scopes.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            await db.RuleReviewAttempts.Where(x => x.Id == id && x.LeaseOwner == owner)
                .ExecuteUpdateAsync(update => update.SetProperty(x => x.LeaseOwner, (string?)null).SetProperty(x => x.LeaseUntil, 0L), cleanup.Token);
        }
    }

    private async Task RunOwnedAsync(Guid id, string owner, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        var row = await db.RuleReviewAttempts.AsNoTracking().SingleAsync(x => x.Id == id, token);
        var generation = await db.RuleReviewGenerations.AsNoTracking().SingleAsync(x => x.Id == row.GenerationId, token);
        var requirement = await db.TaskRuleReviews.AsNoTracking().SingleAsync(x => x.TaskId == generation.TaskId && x.CurrentGenerationId == generation.Id, token);
        var set = await db.ProjectRuleSets.AsNoTracking().SingleAsync(x => x.Id == generation.RuleSetId && x.ProjectId == requirement.ProjectId, token);
        var rule = RuleReviewJson.Read<ProjectReviewRule[]>(set.RulesJson).Single(x => x.Id == row.RuleId);
        var input = RuleReviewJson.Read<ReviewInputSnapshot>(generation.SnapshotJson);
        await DemandAsync(id, owner, token);
        RuleCheckReport report;
        if (rule.VerificationKind != RuleVerificationKind.Source)
            report = new(rule.Id, id, RuleCheckOutcome.Blocked, "Правило требует поведенческого/операционного receipt. Для этого вида проверки ещё не зарегистрирован доверенный checker.", [], []);
        else
        {
            if (row.Phase == "CreatingChat") throw new InvalidOperationException("Исход создания чата неизвестен. Автоматический повтор запрещён; требуется сверка зарегистрированного чата.");
            if (row.Phase == "Queued")
            {
                var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                if (await db.RuleReviewAttempts.Where(x => x.Id == id && x.LeaseOwner == owner && x.LeaseUntil > now && x.Phase == "Queued")
                    .ExecuteUpdateAsync(update => update.SetProperty(x => x.Phase, "CreatingChat"), token) != 1) throw new UnauthorizedAccessException("Попытка потеряла lease до создания чата.");
                row.Phase = "CreatingChat";
                var chat = await chats.CreateAsync(new($"Ревью правила {rule.Id} · {id:N}", input.Directory, null), token);
                now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                if (await db.RuleReviewAttempts.Where(x => x.Id == id && x.LeaseOwner == owner && x.LeaseUntil > now && x.Phase == "CreatingChat")
                    .ExecuteUpdateAsync(update => update.SetProperty(x => x.ChatId, chat.ChatId).SetProperty(x => x.Phase, "Reviewing"), token) != 1)
                    throw new UnauthorizedAccessException("Исход создания чата сохранит сверка: попытка потеряла lease.");
                row.ChatId = chat.ChatId; row.Phase = "Reviewing";
            }
            if (row.ChatId is not { } chatId || row.Phase != "Reviewing") throw new InvalidOperationException("Некорректное состояние попытки ревью.");
            var binding = RuleReviewJson.Read<RuleReviewBinding>(requirement.BindingJson);
            var profile = new ProcessDto(binding.ProcessId, "Rule review", false, input.Model, input.Variant, null, []);
            report = await agent.CheckAsync(chatId, id, rule, input, profile, check => DemandAsync(id, owner, check), token);
        }
        var run = await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(requirement.TaskId, token)
            ?? throw new InvalidOperationException("Текущий запуск отсутствует.");
        var fresh = await RuleReviewRuntime.CaptureAsync(db, requirement, run, token);
        if (fresh.Fingerprint != generation.Fingerprint) throw new InvalidOperationException("Входы изменились во время проверки; результат не принят.");
        // Ownership, active generation and publication are fenced by the same SQLite transaction.
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        await DemandAsync(db, id, owner, token);
        await new RuleReviewRepository(db).SaveReportAsync(generation.Id, report, token);
        await transaction.CommitAsync(token);
    }

    private async Task DemandAsync(Guid id, string owner, CancellationToken token)
    { await using var scope = scopes.CreateAsyncScope(); await DemandAsync(scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(), id, owner, token); }
    private static async Task DemandAsync(TodoGraphDbContext db, Guid id, string owner, CancellationToken token)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (!await db.RuleReviewAttempts.AsNoTracking().AnyAsync(attempt => attempt.Id == id && attempt.LeaseOwner == owner && attempt.LeaseUntil > now &&
                db.TaskRuleReviews.Any(task => task.CurrentGenerationId == attempt.GenerationId &&
                    !db.TaskSupplements.Any(supplement => supplement.TaskId == task.TaskId && supplement.BlocksExecution) &&
                    db.ProcessRuns.Any(run => (run.ProjectTaskId == task.TaskId || run.WorkspaceId == task.TaskId) && run.Status != ProcessRunStatus.Stopped && run.Status != ProcessRunStatus.Stopping &&
                        run.Status != ProcessRunStatus.Completed && run.Status != ProcessRunStatus.Superseded)), token))
            throw new UnauthorizedAccessException("Проверка остановлена, заменена или потеряла lease.");
    }
    private async Task KeepAliveAsync(Guid id, string owner, CancellationTokenSource lifetime)
    {
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(10), lifetime.Token);
                await using var scope = scopes.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
                await DemandAsync(db, id, owner, lifetime.Token);
                var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                if (await db.RuleReviewAttempts.Where(x => x.Id == id && x.LeaseOwner == owner && x.LeaseUntil > now)
                    .ExecuteUpdateAsync(update => update.SetProperty(x => x.LeaseUntil, now + 60000), lifetime.Token) != 1) { lifetime.Cancel(); return; }
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        catch (Exception error) { logger.LogWarning(error, "Rule checker lease lost."); lifetime.Cancel(); }
    }
}

public sealed class RuleReviewWorker(IServiceScopeFactory scopes, RuleReviewRunner runner, ILogger<RuleReviewWorker> logger) : BackgroundService
{
    public async Task ProcessPendingAsync(CancellationToken token)
    {
        Guid[] pending;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            pending = await db.RuleReviewAttempts.AsNoTracking().Where(x => x.LeaseUntil <= now &&
                    (x.Phase == "Queued" || x.Phase == "Reviewing" || x.Phase == "CreatingChat") && db.TaskRuleReviews.Any(task => task.CurrentGenerationId == x.GenerationId))
                .OrderBy(x => x.RuleId).Select(x => x.Id).Take(20).ToArrayAsync(token);
        }
        foreach (var id in pending) await runner.ProcessAsync(id, token);
    }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await ProcessPendingAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogWarning(error, "Rule review worker will resume durable jobs."); }
            try { await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); } catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
}
