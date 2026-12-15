using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Unicode;
using Microsoft.EntityFrameworkCore;
using ModuleContracts.Sessions;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Api.TaskSupplements;

public sealed record TaskSupplementDecision(string Action, string Reason, string Assignment, Guid? TargetStageId = null);

public sealed class TaskSupplementCoordinator(IServiceScopeFactory scopes, TaskSupplementGate gate,
    ProcessRunCancellation operations, IChatSessions chats, ITaskSupplementAgent agent, IOpenCodeSessionClient openCode)
{
    // Keep full multilingual task data within its UTF-8 budget without ASCII-escaping every non-Latin character.
    // The standard encoder retains HTML-sensitive escaping; this JSON is not an HTML fragment.
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
    };
    private static bool Open(TaskSupplementRecord row) => row.Status is "Pending" or "Reviewing" or "Applying";

    public async Task CoordinateAsync(Guid taskId, CancellationToken hostToken)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(hostToken);
        budget.CancelAfter(TimeSpan.FromMinutes(3));
        var token = budget.Token;
        long? batchId = null;
        try
        {
            TaskSupplementRecord batch;
            ProcessDto profile;
            string directory;
            await using (var scope = scopes.CreateAsyncScope())
            using (await gate.EnterAsync(taskId, token))
            {
                var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
                if (await db.TaskSupplements.AnyAsync(item => item.TaskId == taskId && item.Status == "Failed" && item.BlocksExecution &&
                    db.ProcessRuns.Any(run => run.Id == item.TargetRunId && run.Status != ProcessRunStatus.Superseded), token)) return;
                batch = await db.TaskSupplements.Where(item => item.TaskId == taskId &&
                    (item.Status == "Pending" || item.Status == "Reviewing" || item.Status == "Applying"))
                    .OrderBy(item => item.Id).FirstOrDefaultAsync(token) ?? null!;
                if (batch is null) return;
                batchId = batch.Id;
                var project = await scope.ServiceProvider.GetRequiredService<IProjectRepository>().GetByIdAsync(batch.ProjectId, token);
                var task = await scope.ServiceProvider.GetRequiredService<IProjectRepository>().GetWorkContextAsync(batch.ProjectId, taskId, token);
                if (task is null || task.IsArchived) throw new InvalidOperationException("Задача больше не доступна для дополнения.");
                var run = await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(taskId, token)
                    ?? throw new InvalidOperationException("Процесс задачи отсутствует.");
                if (run.Status is ProcessRunStatus.Completed or ProcessRunStatus.Superseded or ProcessRunStatus.Stopping)
                    throw new InvalidOperationException("Процесс завершён или останавливается. Дополнение сохранено, но не передано исполнителю.");
                directory = run.WorkingDirectory ?? project!.FullPath;
                var stage = run.CurrentStageSnapshot ?? throw new InvalidOperationException("Текущий этап отсутствует.");
                profile = new(run.Snapshot.ProcessId, run.Snapshot.Name, false, stage.Model, stage.Variant, stage.BasePrompt, []);
                var through = await db.TaskSupplements.Where(item => item.TaskId == taskId).MaxAsync(item => item.Id, token);
                var revision = run.RecoveryStateRevision();
                if (batch.ContextJson is not null && (batch.StateRevision != revision || batch.ThroughId != through))
                {
                    Reset(batch); // Keep any durable execution hold until the replacement decision is committed.
                    await db.SaveChangesAsync(token);
                    return;
                }
                if (batch.ContextJson is null)
                {
                    var supplements = await db.TaskSupplements.AsNoTracking().Where(item => item.TaskId == taskId && item.Id <= through)
                        .OrderBy(item => item.Id).Select(item => new { item.Id, item.Text, item.Source, item.Status, item.Reason, item.Assignment }).ToArrayAsync(token);
                    var ids = run.LatestMarkdownArtifactIds();
                    var comments = await scope.ServiceProvider.GetRequiredService<IArtifactCommentRepository>().ListAsync(run.Id, token);
                    var observations = await db.TaskObservations.AsNoTracking().Where(item => item.TaskId == taskId && item.Status == "Published")
                        .OrderBy(item => item.Id).Select(item => new { source = "CoordinatorObservation", item.Id, item.RunId, item.Title, item.StageTitle, item.ObservedAt, item.CompletedAt, item.Reply }).ToArrayAsync(token);
                    batch.ContextJson = JsonSerializer.Serialize(new
                    {
                        task = new { task.Id, task.Title, task.Description, task.InitialDescription },
                        run.Id, run.Status, run.CurrentUserPrompt, run.PendingInteractionId, run.LastUserAction, run.Error,
                        stage, returnTargets = run.TaskSupplementReturnTargets(), run.TaskLog, documents = run.Artifacts.Where(item => ids.Contains(item.Id)), comments,
                        supplements, observations, batchId = batch.Id, through,
                    }, Json);
                    if (Encoding.UTF8.GetByteCount(batch.ContextJson) > 1024 * 1024)
                        throw new InvalidOperationException("Контекст дополнения превышает 1 МБ; он не обрезан. Нужен отдельный разбор.");
                    batch.StateRevision = revision; batch.TargetRunId = run.Id; batch.ThroughId = through; batch.TurnId = Guid.NewGuid();
                    batch.Status = "Reviewing"; batch.Error = null;
                    await db.SaveChangesAsync(token);
                }
            }

            if (batch.Status == "Reviewing")
            {
                if (batch.ChatId is null)
                {
                    var created = await chats.CreateAsync(new($"Координатор задачи · дополнение #{batch.Id}", directory, null), token);
                    await using var chatScope = scopes.CreateAsyncScope();
                    var chatDb = chatScope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
                    var chatRow = await chatDb.TaskSupplements.SingleAsync(item => item.Id == batch.Id, token);
                    chatRow.ChatId = batch.ChatId = created.ChatId;
                    await chatDb.SaveChangesAsync(token);
                }
                OpenCodeImageInput[] images;
                await using (var evidenceScope = scopes.CreateAsyncScope())
                {
                    var evidenceDb = evidenceScope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
                    images = await (from image in evidenceDb.AgentContextImages.AsNoTracking()
                        join item in evidenceDb.TaskSupplements.AsNoTracking() on image.TaskSupplementId equals item.Id
                        where item.TaskId == taskId && item.Id <= batch.ThroughId && (item.Status == "Pending" || item.Status == "Reviewing" || item.Status == "Applying")
                        orderby item.Id, image.Position
                        select new OpenCodeImageInput($"supplement-{item.Id}-{image.FileName}", image.ContentType, image.Content)).ToArrayAsync(token);
                }
                var answer = await agent.ReviewAsync(batch.ChatId.Value, batch.TurnId, profile, batch.ContextJson!, images, token);
                var decision = JsonSerializer.Deserialize<TaskSupplementDecision>(answer, Json) ?? throw new ArgumentException("Координатор вернул пустой ответ.");
                if (decision.Action is not ("steer" or "record" or "reroute") || string.IsNullOrWhiteSpace(decision.Reason) || decision.Reason.Length > 8000 ||
                    string.IsNullOrWhiteSpace(decision.Assignment) || decision.Assignment.Length > 16000)
                    throw new ArgumentException("Координатор вернул некорректное решение о дополнении.");
                if (decision.Action == "reroute")
                {
                    using var captured = JsonDocument.Parse(batch.ContextJson!);
                    if (decision.TargetStageId is not { } target || target == Guid.Empty ||
                        !captured.RootElement.TryGetProperty("returnTargets", out var targets) ||
                        !targets.EnumerateArray().Any(item => item.GetProperty("stageId").GetGuid() == target))
                        throw new ArgumentException("Координатор выбрал недопустимый этап возврата.");
                }
                else if (decision.TargetStageId is not null) throw new ArgumentException("Цель этапа допустима только для решения reroute.");
                await using var saved = scopes.CreateAsyncScope();
                using var lease = await gate.EnterAsync(taskId, token);
                var db = saved.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
                var row = await db.TaskSupplements.SingleAsync(item => item.Id == batch.Id, token);
                if (row.TurnId != batch.TurnId || row.Status != "Reviewing") return;
                row.Reason = decision.Reason.Trim(); row.Assignment = decision.Assignment.Trim(); row.DecisionAction = decision.Action;
                row.TargetStageId = decision.TargetStageId;
                row.Status = "Applying"; row.BlocksExecution = true;
                await db.SaveChangesAsync(token); // Durable fence before quiescing/interrupting the stage worker.
            }
            await operations.ChangeAsync(taskId, async () => { await ApplyAsync(batch.Id, taskId, token); return true; }, token);
        }
        catch (OperationCanceledException) when (hostToken.IsCancellationRequested) { throw; } // Replay the same saved turn after host restart.
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or TimeoutException or InvalidOperationException or ArgumentException or JsonException or UnauthorizedAccessException or DbUpdateException)
        {
            if (batchId is not { } id) return;
            await using var failed = scopes.CreateAsyncScope();
            using var lease = await gate.EnterAsync(taskId, hostToken);
            var db = failed.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var row = await db.TaskSupplements.SingleAsync(item => item.Id == id, hostToken);
            if (!Open(row)) return;
            row.Status = "Failed";
            row.Error = error is OperationCanceledException ? "Истекло ожидание координатора или подтверждения остановки. Дополнение сохранено." : error.Message;
            // A failed interruption remains fenced; retry or a manual Stop is required, never an automatic new work turn.
            await db.SaveChangesAsync(hostToken);
        }
    }

    private async Task ApplyAsync(long batchId, Guid taskId, CancellationToken token)
    {
        using var held = operations.HoldForSupplement(taskId, out var active);
        await Task.WhenAll(active.Select(item => item.Finished)).WaitAsync(TimeSpan.FromSeconds(15), token);
        bool steer;
        bool reroute;
        bool nativeWait = false;
        string? session;
        string directory;
        await using (var scope = scopes.CreateAsyncScope())
        using (await gate.EnterAsync(taskId, token))
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var row = await db.TaskSupplements.SingleAsync(item => item.Id == batchId, token);
            if (row.Status != "Applying") return;
            var run = await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(taskId, token)
                ?? throw new InvalidOperationException("Процесс задачи отсутствует.");
            if (!await CurrentAsync(db, row, run, token)) { Reset(row); await db.SaveChangesAsync(token); return; }
            var project = await scope.ServiceProvider.GetRequiredService<IProjectRepository>().GetByIdAsync(row.ProjectId, token)
                ?? throw new InvalidOperationException("Проект отсутствует.");
            if (await scope.ServiceProvider.GetRequiredService<IProjectRepository>().GetWorkContextAsync(row.ProjectId, taskId, token) is not { IsArchived: false })
                throw new InvalidOperationException("Контекст работы недоступен или архивирован.");
            directory = run.DirectoryForExecution(run.CurrentStageExecutionId!.Value, project.FullPath);
            session = run.CurrentStageExecution?.OpenCodeChat?.SessionId;
            steer = row.DecisionAction == "steer" && run.Status == ProcessRunStatus.Running;
            reroute = row.DecisionAction == "reroute";
            if (reroute && !run.TaskSupplementReturnTargets().Any(item => item.StageId == row.TargetStageId))
                throw new InvalidOperationException("Возврат больше не доступен в текущем состоянии задачи.");
        }
        if ((steer || reroute) && session is not null)
        {
            var pending = await openCode.ListPendingInboxItemsAsync([directory], token);
            if (pending.Any(item => item.SessionId == session)) { steer = false; reroute = false; nativeWait = true; } // Preserve human questions and permissions.
            else
            {
                await openCode.AbortSessionAsync(session, directory, token);
                using var stopped = CancellationTokenSource.CreateLinkedTokenSource(token);
                stopped.CancelAfter(TimeSpan.FromSeconds(15));
                while (await openCode.IsSessionWaitingAsync(session, directory, stopped.Token))
                    await Task.Delay(100, stopped.Token); // A signal acknowledgement alone is not a completed stop.
            }
        }

        await using var result = scopes.CreateAsyncScope();
        using var finalLease = await gate.EnterAsync(taskId, token);
        var context = result.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        await using var transaction = await context.Database.BeginTransactionAsync(token);
        var batch = await context.TaskSupplements.SingleAsync(item => item.Id == batchId, token);
        var runs = result.ServiceProvider.GetRequiredService<IProcessRunRepository>();
        var current = await runs.GetForProjectTaskAsync(taskId, token) ?? throw new InvalidOperationException("Процесс задачи отсутствует.");
        if (batch.Status != "Applying") return;
        if (!await CurrentAsync(context, batch, current, token))
        {
            Reset(batch); await context.SaveChangesAsync(token); await transaction.CommitAsync(token); return;
        }
        var messages = await context.TaskSupplements.Where(item => item.TaskId == taskId && item.Id <= batch.ThroughId &&
            (item.DialogueModel == null && batch.DialogueModel == null || item.Id == batch.Id) &&
            (item.Status == "Pending" || item.Status == "Reviewing" || item.Status == "Applying")).OrderBy(item => item.Id).ToArrayAsync(token);
        var text = string.Join("\n\n", messages.Select(item => $"{(item.Source == "TaskChat" ? "Сообщение пользователя" : item.Source == "Agent" ? "Сообщение агента" : "Обращение с неподтверждённым источником")} #{item.Id}:\n{item.Text}")) +
            $"\n\nРешение координатора: {batch.Reason}\nЗадание исполнителю: {batch.Assignment}\n" +
            "Это дополнение задачи, НЕ ответ на ожидающий вопрос, НЕ approval и НЕ разрешение дополнительных побочных действий. Сохранить выполненную работу и реальные согласования.";
        if (nativeWait)
        {
            batch.Reason += "\nПередача/возврат не выполнены: в исходном чате остаётся вопрос или permission. Дополнение сохранено для продолжения после штатного ответа.";
            text += "\n" + batch.Reason;
        }
        if (reroute) current.ReturnForTaskSupplement(batch.Id, batch.TargetStageId!.Value, text);
        else current.RecordTaskSupplement(batch.Id, text, steer);
        if (batch.DialogueModel is not null && (steer || reroute)) batch.DialogueStageExecutionId = current.CurrentStageExecutionId;
        await runs.SaveAsync(taskId, current, token);
        foreach (var message in messages)
        {
            message.Status = steer || reroute ? "Applied" : "Recorded";
            message.Reason = batch.Reason; message.Assignment = batch.Assignment; message.ChatId = batch.ChatId;
            message.BlocksExecution = false; message.Error = null;
        }
        await context.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
    }

    public Task ApplyPreparedAsync(long batchId, Guid ownerId, CancellationToken token) =>
        operations.ChangeAsync(ownerId, async () => { await ApplyAsync(batchId, ownerId, token); return true; }, token);

    private static async Task<bool> CurrentAsync(TodoGraphDbContext db, TaskSupplementRecord row, ProcessRun run, CancellationToken token) =>
        row.StateRevision == run.RecoveryStateRevision() && row.ThroughId == await db.TaskSupplements.Where(item => item.TaskId == row.TaskId).MaxAsync(item => item.Id, token);

    private static void Reset(TaskSupplementRecord row)
    {
        if (row.DialogueModel is not null)
        {
            row.Status = "Failed"; row.BlocksExecution = false;
            row.Error = "Контекст изменился или появились новые сообщения. Прежнее действие не применено; отправьте актуальное поручение.";
            return;
        }
        row.Status = "Pending"; row.ContextJson = null; row.ChatId = null; row.DecisionAction = null;
        row.TargetStageId = null;
        row.StateRevision = null; row.Error = null;
    }
}
