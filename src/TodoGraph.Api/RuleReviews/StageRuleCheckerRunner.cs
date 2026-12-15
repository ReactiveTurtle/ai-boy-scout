using Microsoft.EntityFrameworkCore;
using ModuleContracts.Sessions;
using TodoGraph.Domain.Processes;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Api.RuleReviews;

public sealed class StageRuleCheckerRunner(IServiceScopeFactory scopes, IChatSessions chats, IStageRuleChecker checker, ILogger<StageRuleCheckerRunner> logger)
{
    public async Task ProcessAsync(Guid id, CancellationToken hostToken)
    {
        var owner = Guid.NewGuid().ToString("N"); long epoch;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            await using var transaction = await db.Database.BeginTransactionAsync(hostToken);
            if (await Live(db, id).Where(row => row.LeaseUntil <= now &&
                    (row.Phase == "Queued" || row.Phase == "Ready" || row.Phase == "Sending" || row.Phase == "CreatingChat"))
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.LeaseOwner, owner).SetProperty(row => row.LeaseUntil, now + 60000)
                    .SetProperty(row => row.Epoch, row => row.Epoch + 1), hostToken) != 1) return;
            epoch = await db.StageRuleAttemptDispatches.Where(row => row.AttemptId == id).Select(row => row.Epoch).SingleAsync(hostToken);
            await transaction.CommitAsync(hostToken);
        }
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(hostToken); lifetime.CancelAfter(TimeSpan.FromMinutes(10));
        var heartbeat = KeepAliveAsync(id, owner, epoch, lifetime);
        try { await RunOwnedAsync(id, owner, epoch, lifetime.Token); }
        catch (OperationCanceledException) when (hostToken.IsCancellationRequested) { } // Keep durable phase for restart, never manufacture a resend.
        catch (Exception error)
        {
            logger.LogWarning(error, "Stage rule attempt {AttemptId} did not produce an accepted result.", id);
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10)); await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            await db.StageRuleAttemptDispatches.Where(row => row.AttemptId == id && row.LeaseOwner == owner && row.Epoch == epoch &&
                    (row.Phase == "Queued" || row.Phase == "Ready" || row.Phase == "Sending" || row.Phase == "CreatingChat"))
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.Phase, row => row.Phase == "CreatingChat" || row.Phase == "Sending" ? "NeedsReconciliation" : "Blocked")
                    .SetProperty(row => row.Error, error is OperationCanceledException ? "Checker прерван или потерял полномочия." : error.Message), cleanup.Token);
        }
        finally
        {
            lifetime.Cancel(); await heartbeat;
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(10)); await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleAttemptDispatches.Where(row => row.AttemptId == id && row.LeaseOwner == owner && row.Epoch == epoch)
                .ExecuteUpdateAsync(update => update.SetProperty(row => row.LeaseOwner, (string?)null).SetProperty(row => row.LeaseUntil, 0L), cleanup.Token);
        }
    }
    private async Task RunOwnedAsync(Guid id, string owner, long epoch, CancellationToken token)
    {
        var work = await FreshAsync(id, owner, epoch, token); var row = work.Entry;
        if (row.Phase == "CreatingChat") throw new InvalidOperationException("Исход создания чата неизвестен; повтор create запрещён.");
        if (row.Phase == "Queued")
        {
            await SetPhaseAsync(id, owner, epoch, "Queued", "CreatingChat", token);
            var chat = await chats.CreateAsync(new(StageRuleDispatch.ChatTitle(id), work.Round.Inputs.WorkingDirectory, null), token);
            DemandChat(chat, id, work.Round.Inputs.WorkingDirectory);
            await using var scope = scopes.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            if (await Owned(db, id, owner, epoch).Where(item => item.Phase == "CreatingChat")
                .ExecuteUpdateAsync(update => update.SetProperty(item => item.ChatId, chat.ChatId).SetProperty(item => item.Phase, "Ready"), token) != 1)
                throw new UnauthorizedAccessException("Lease потерян после создания чата; нужна сверка.");
            row.ChatId = chat.ChatId; row.Phase = "Ready";
        }
        if (row.ChatId is not { } chatId) throw new InvalidDataException("Нет зарегистрированного чата checker.");
        DemandChat(await chats.GetAsync(chatId, token) ?? throw new InvalidDataException("Чат checker отсутствует в реестре."), id, work.Round.Inputs.WorkingDirectory);
        work = await FreshAsync(id, owner, epoch, token); row = work.Entry;
        var allowNewTurn = row.Phase == "Ready";
        if (allowNewTurn) await SetPhaseAsync(id, owner, epoch, "Ready", "Sending", token);
        else if (row.Phase != "Sending") throw new InvalidDataException("Некорректная фаза checker.");
        var identity = work.Round.Attempts.Single(item => item.AttemptId == id);
        var assignment = new StageRuleCheckerAssignment(id, identity.CheckId, identity.RequirementKey,
            work.Round.Plan.Requirements.Single(rule => rule.Key == identity.RequirementKey), work.Round.InputsSha256, work.Round.Inputs);
        var answer = await checker.CheckAsync(chatId, assignment, allowNewTurn, check => DemandAsync(id, owner, epoch, check), token);
        if (answer is null) throw new InvalidOperationException("Сохранённый ответ неизвестной отправки не найден. Нужна сверка, не новый model POST.");
        OpenCodeStageRuleChecker.DemandEnvelope(answer, assignment);
        await using var finalScope = scopes.CreateAsyncScope(); var finalDb = finalScope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        await using var transaction = await finalDb.Database.BeginTransactionAsync(token);
        var fresh = await finalScope.ServiceProvider.GetRequiredService<StageRuleDispatch>().LoadWorkAsync(id, token)
            ?? throw new InvalidDataException("Попытка отсутствует.");
        await finalScope.ServiceProvider.GetRequiredService<StageRuleCheckAttempts>().DemandFreshAsync(fresh.ProjectId, fresh.TaskId, fresh.Round, token);
        var hash = StageRuleDispatch.AnswerHash(fresh.Entry, fresh.Round.InputsSha256, answer);
        if (await Owned(finalDb, id, owner, epoch).Where(item => item.Phase == "Sending" && item.ChatId == chatId)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.Phase, "AnswerSaved").SetProperty(item => item.AnswerText, answer)
                .SetProperty(item => item.AnswerSha256, hash).SetProperty(item => item.Error, (string?)null), token) != 1)
            throw new UnauthorizedAccessException("Поздний ответ потерявшего lease checker не сохранён.");
        await transaction.CommitAsync(token);
    }
    private async Task<StageRuleDispatchWork> FreshAsync(Guid id, string owner, long epoch, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        if (!await Owned(db, id, owner, epoch).AnyAsync(token)) throw new UnauthorizedAccessException("Checker потерял полномочия.");
        var work = await scope.ServiceProvider.GetRequiredService<StageRuleDispatch>().LoadWorkAsync(id, token) ?? throw new InvalidDataException("Нет попытки.");
        await scope.ServiceProvider.GetRequiredService<StageRuleCheckAttempts>().DemandFreshAsync(work.ProjectId, work.TaskId, work.Round, token); return work;
    }
    private async Task DemandAsync(Guid id, string owner, long epoch, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        if (!await Owned(scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(), id, owner, epoch).AnyAsync(token))
            throw new UnauthorizedAccessException("Checker остановлен, заменён или потерял lease.");
    }
    private async Task SetPhaseAsync(Guid id, string owner, long epoch, string before, string after, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        if (await Owned(scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(), id, owner, epoch).Where(row => row.Phase == before)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.Phase, after), token) != 1) throw new UnauthorizedAccessException("Фаза checker изменилась.");
    }
    private static void DemandChat(ChatInfo chat, Guid id, string directory)
    {
        if (chat.ChatId == Guid.Empty || chat.Title != StageRuleDispatch.ChatTitle(id) ||
            !Path.GetFullPath(chat.Directory).Equals(directory, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InvalidDataException("Зарегистрированный чат не принадлежит этой попытке/каталогу.");
    }
    private static IQueryable<StageRuleAttemptDispatchRecord> Owned(TodoGraphDbContext db, Guid id, string owner, long epoch)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return Live(db, id).Where(row => row.LeaseOwner == owner && row.Epoch == epoch && row.LeaseUntil > now &&
            (row.Phase == "Queued" || row.Phase == "CreatingChat" || row.Phase == "Ready" || row.Phase == "Sending"));
    }
    private static IQueryable<StageRuleAttemptDispatchRecord> Live(TodoGraphDbContext db, Guid id) => Eligible(db).Where(row => row.AttemptId == id);
    internal static IQueryable<StageRuleAttemptDispatchRecord> Eligible(TodoGraphDbContext db) => db.StageRuleAttemptDispatches.Where(row =>
        db.StageRuleDispatchRounds.Any(manifest => manifest.RoundId == row.RoundId && manifest.IsCurrent && db.StageRuleCheckBatches.Any(batch => batch.Id == manifest.BatchId &&
            db.ProcessRuns.Any(run => run.Id == batch.RunId && run.CurrentStageExecutionId == batch.ExecutionId &&
                (run.Status == ProcessRunStatus.Running || run.Status == ProcessRunStatus.WaitingForUser || run.Status == ProcessRunStatus.Blocked) &&
                !db.TaskSupplements.Any(supplement => supplement.TaskId == run.ProjectTaskId && supplement.BlocksExecution) &&
                (db.RepositoryWorkspaces.Any(workspace => workspace.Id == run.WorkspaceId && !workspace.IsArchived) ||
                 db.Projects.Any(project => project.Tasks.Any(task => task.Id == run.ProjectTaskId && !task.IsArchived)))))));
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
        catch (Exception error) { logger.LogWarning(error, "Stage checker lease lost."); lifetime.Cancel(); }
    }
}

public sealed class StageRuleCheckerWorker(IServiceScopeFactory scopes, StageRuleCheckerRunner runner, ILogger<StageRuleCheckerWorker> logger) : BackgroundService
{
    public async Task ProcessPendingAsync(CancellationToken token)
    {
        Guid[] pending; await using (var scope = scopes.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            pending = await StageRuleCheckerRunner.Eligible(db).AsNoTracking().Where(row => row.LeaseUntil <= now &&
                (row.Phase == "Queued" || row.Phase == "Ready" || row.Phase == "CreatingChat" || row.Phase == "Sending") &&
                db.StageRuleDispatchRounds.Any(manifest => manifest.RoundId == row.RoundId && manifest.IsCurrent)).OrderBy(row => row.AttemptId).Select(row => row.AttemptId).Take(20).ToArrayAsync(token);
        }
        foreach (var id in pending) await runner.ProcessAsync(id, token);
    }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await ProcessPendingAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogWarning(error, "Stage checker worker will retry durable pending reads."); }
            try { await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); } catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
}
