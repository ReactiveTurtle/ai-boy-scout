using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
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

public sealed class TaskObservationGate
{
    private readonly EntityGate gate = new();
    public Task<IDisposable> EnterAsync(Guid taskId, CancellationToken token) => gate.EnterAsync(taskId, token);
}

public sealed class TaskObservationCoordinator(IServiceScopeFactory scopes, TaskObservationGate workGate,
    TaskSupplementGate inputGate, IChatSessions chats, ITaskObservationAgent agent, ILogger<TaskObservationCoordinator> logger)
{
    private static readonly JsonSerializerOptions ContextJson = new(JsonSerializerDefaults.Web) { Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };
    private static readonly JsonSerializerOptions ReplyJson = new(JsonSerializerDefaults.Web) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    private sealed record ObservationReply(string Reply);

    public async Task ObserveAsync(Guid projectId, Guid taskId, CancellationToken hostToken)
    {
        using var work = await workGate.EnterAsync(taskId, hostToken); // Never holds the user's input gate during a model turn.
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(hostToken);
        budget.CancelAfter(TimeSpan.FromMinutes(3));
        var token = budget.Token;
        long? id = null;
        try
        {
            await CaptureAsync(projectId, taskId, token);
            TaskObservationRecord row;
            await using (var scope = scopes.CreateAsyncScope())
            using (await inputGate.EnterAsync(taskId, token))
            {
                var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
                row = await db.TaskObservations.Where(item => item.ProjectId == projectId && item.TaskId == taskId && (item.Status == "Pending" || item.Status == "Reviewing"))
                    .OrderBy(item => item.Id).FirstOrDefaultAsync(token) ?? null!;
                if (row is null) return;
                id = row.Id;
                if (!await CurrentAsync(scope.ServiceProvider, row, token))
                {
                    row.Status = "Superseded"; await db.SaveChangesAsync(token); return;
                }
                row.Status = "Reviewing";
                await db.SaveChangesAsync(token);
            }
            if (row.ChatId is null)
            {
                var created = await chats.CreateAsync(new($"Наблюдатель задачи · событие #{row.Id}", row.Directory, null), token);
                await using var saved = scopes.CreateAsyncScope();
                var db = saved.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
                var actual = await db.TaskObservations.SingleAsync(item => item.Id == row.Id, token);
                actual.ChatId = row.ChatId = created.ChatId;
                await db.SaveChangesAsync(token);
            }
            var profile = new ProcessDto(row.RunId, "Наблюдение задачи", false, row.Model, row.Variant, row.Prompt, []);
            var answer = await agent.ObserveAsync(row.ChatId.Value, row.TurnId, profile, row.ContextJson, token);
            var reply = JsonSerializer.Deserialize<ObservationReply>(answer, ReplyJson);
            if (string.IsNullOrWhiteSpace(reply?.Reply) || reply.Reply.Length > 8000)
                throw new ArgumentException("Наблюдатель вернул некорректный разбор. Действия не применялись.");
            await using var published = scopes.CreateAsyncScope();
            using var lease = await inputGate.EnterAsync(taskId, token);
            var output = published.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            await using var transaction = await output.Database.BeginTransactionAsync(token);
            var current = await output.TaskObservations.SingleAsync(item => item.Id == row.Id, token);
            if (current.Status != "Reviewing" || current.TurnId != row.TurnId) return;
            if (!await CurrentAsync(published.ServiceProvider, current, token)) current.Status = "Superseded";
            else { current.Status = "Published"; current.Reply = reply.Reply.Trim(); current.CompletedAt = DateTimeOffset.UtcNow; current.Error = null; }
            await output.SaveChangesAsync(token); // Observation only: NEVER saves or mutates a ProcessRun.
            await transaction.CommitAsync(token);
        }
        catch (OperationCanceledException) when (hostToken.IsCancellationRequested) { throw; } // Resume the same durable turn after restart.
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or TimeoutException or InvalidOperationException or ArgumentException or JsonException or UnauthorizedAccessException or DbUpdateException)
        {
            logger.LogWarning(error, "Task observation failed for {TaskId}, event {ObservationId}.", taskId, id);
            if (id is null) throw;
            await using var failed = scopes.CreateAsyncScope();
            var db = failed.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var row = await db.TaskObservations.SingleAsync(item => item.Id == id, hostToken);
            if (row.Status is "Pending" or "Reviewing") { row.Status = "Failed"; row.Error = "Не удалось завершить наблюдение. Состояние задачи не изменялось."; await db.SaveChangesAsync(hostToken); }
        }
    }

    private async Task CaptureAsync(Guid projectId, Guid taskId, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        using var lease = await inputGate.EnterAsync(taskId, token);
        var services = scope.ServiceProvider;
        var project = await services.GetRequiredService<IProjectRepository>().GetByIdAsync(projectId, token);
        var task = project?.Tasks.SingleOrDefault(item => item.Id == taskId && !item.IsArchived);
        if (task is null) return;
        var run = await services.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(taskId, token);
        if (run is null || run.Status is ProcessRunStatus.Superseded or ProcessRunStatus.Stopping) return;
        var db = services.GetRequiredService<TodoGraphDbContext>();
        var cursor = await db.TaskObservationCursors.SingleOrDefaultAsync(item => item.RunId == run.Id, token);
        var first = cursor is null;
        cursor ??= new() { RunId = run.Id, TaskId = taskId };
        var newLogs = run.TaskLog.Where(item => item.Sequence > cursor.LogSequence).ToArray();
        var waiting = run.Status is ProcessRunStatus.WaitingForUser or ProcessRunStatus.WaitingForGitLabReview or ProcessRunStatus.Blocked or ProcessRunStatus.Stopped or ProcessRunStatus.Completed;
        var changed = first ? waiting || run.Error is not null
            : newLogs.Any(item => Relevant(item.Kind)) || waiting && cursor.Status != run.Status.ToString()
                || run.CurrentUserPrompt is not null && cursor.Prompt != run.CurrentUserPrompt || run.Error is not null && cursor.Error != run.Error;
        cursor.LogSequence = run.TaskLog.Select(item => item.Sequence).DefaultIfEmpty().Max();
        cursor.Status = run.Status.ToString(); cursor.Prompt = run.CurrentUserPrompt; cursor.Error = run.Error;
        if (first) db.TaskObservationCursors.Add(cursor);
        if (changed)
        {
            var revision = run.RecoveryStateRevision();
            var eventKey = revision;
            if (!await db.TaskObservations.AnyAsync(item => item.RunId == run.Id && item.EventKey == eventKey, token))
            {
                var execution = run.CurrentStageExecution ?? run.StageExecutions.LastOrDefault();
                var reference = run.Snapshot.Blocks.SelectMany(item => item.Stages).FirstOrDefault(item => item.StageId == execution?.StageId);
                var stage = reference is null ? run.Snapshot.StageSnapshots.FirstOrDefault() : run.Snapshot.StageSnapshots.Single(item => item.Hash == reference.StageHash);
                var input = await db.TaskSupplements.AsNoTracking().Where(item => item.TaskId == taskId).OrderBy(item => item.Id)
                    .Select(item => new { item.Id, item.Text, item.Source, item.Reason, item.Assignment }).ToArrayAsync(token);
                var now = DateTimeOffset.UtcNow;
                var context = JsonSerializer.Serialize(new {
                    mode = "advisory-only", trigger = new { source = "HostProcess", observedAt = now, initialState = first, throughLogSequence = cursor.LogSequence, newLogs },
                    task = new { task.Id, task.Title, task.Description }, run.Id, run.Status, run.CurrentUserPrompt, run.Error, run.PendingInteractionId,
                    stage, run.TaskLog, documents = run.Artifacts.Where(item => run.LatestMarkdownArtifactIds().Contains(item.Id)), supplements = input,
                }, ContextJson);
                var tooLarge = Encoding.UTF8.GetByteCount(context) > 1024 * 1024;
                db.TaskObservations.Add(new() {
                    ProjectId = projectId, TaskId = taskId, RunId = run.Id, EventKey = eventKey, StateRevision = revision,
                    ThroughLogSequence = cursor.LogSequence, ThroughSupplementId = input.Select(item => item.Id).DefaultIfEmpty().Max(), ObservedAt = now, TurnId = Guid.NewGuid(),
                    Title = first ? "Состояние при включении наблюдения" : run.Status == ProcessRunStatus.Blocked ? "Ошибка этапа" : run.Status == ProcessRunStatus.WaitingForUser ? "Ожидание вашего решения" : "Новое событие процесса",
                    StageTitle = stage?.Title ?? "Этап процесса", Model = stage?.Model, Variant = stage?.Variant, Prompt = "Наблюдать за задачей и предлагать. Не выполнять действий и не менять процесс.",
                    Directory = run.WorkingDirectory ?? project!.FullPath, ContextJson = tooLarge ? "" : context,
                    Status = tooLarge ? "Failed" : "Pending", Error = tooLarge ? "Контекст наблюдения превышает 1 МБ; он не был обрезан или отправлен модели." : null,
                });
            }
        }
        await db.SaveChangesAsync(token); // Cursor + event/job are committed together.
    }

    private static bool Relevant(ProcessRunLogEntryKind kind) => kind is ProcessRunLogEntryKind.StageConclusion or ProcessRunLogEntryKind.StageAssessment
        or ProcessRunLogEntryKind.RepeatReason or ProcessRunLogEntryKind.ManualRouteRequested or ProcessRunLogEntryKind.ProcessStopped
        or ProcessRunLogEntryKind.StageAfterCompleted;

    internal static async Task<bool> CurrentAsync(IServiceProvider services, TaskObservationRecord row, CancellationToken token)
    {
        var project = await services.GetRequiredService<IProjectRepository>().GetByIdAsync(row.ProjectId, token);
        if (project?.Tasks.Any(item => item.Id == row.TaskId && !item.IsArchived) != true) return false;
        var run = await services.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(row.TaskId, token);
        if (run?.Id != row.RunId || run.RecoveryStateRevision() != row.StateRevision) return false;
        var db = services.GetRequiredService<TodoGraphDbContext>();
        var through = await db.TaskSupplements.Where(item => item.TaskId == row.TaskId).MaxAsync(item => (long?)item.Id, token) ?? 0;
        return through == row.ThroughSupplementId;
    }
}
