using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using ModuleContracts.Plugins;
using ModuleContracts.Sessions.Transport;
using TodoGraph.Api.OpenCode;
using TodoGraph.Api.TaskSupplements;
using TodoGraph.Api.Worktrees;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Api.Development;

public sealed class DevelopmentDialogGateway(TodoGraphDbContext db, IProjectRepository projects, IProcessRunRepository runs,
    IProcessRepository processes, RepositoryWorkspaceService workspaces, TaskSupplementGate inputGate,
    DevelopmentAssignmentDriver driver, IOpenCodeSessionClient native, IServiceProvider services) : IDevelopmentDialog
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    { Converters = { new JsonStringEnumConverter() } };
    public static JsonObject Object(object value) => JsonSerializer.SerializeToNode(value, Json)!.AsObject();

    private async Task DemandEnabled(Guid projectId, CancellationToken token)
    { if (!await DevelopmentDialogAvailability.EnabledAsync(services, projectId, token)) throw new InvalidOperationException("Чат разработки отключён или пакет не загружен. История не удалена."); }

    private async Task<IProcessWorkContext?> Resolve(Guid projectId, Guid? ownerId, string? directory, CancellationToken token)
    {
        if (ownerId is { } id)
            return await projects.GetWorkContextAsync(projectId, id, token) ?? throw new KeyNotFoundException();
        var project = await projects.GetByIdAsync(projectId, token) ?? throw new KeyNotFoundException();
        if (directory is null) throw new ArgumentException("Нужен контекст задачи или адрес worktree.");
        var scope = RepositoryWorkspaceService.Scope(project.FullPath, directory);
        return await db.RepositoryWorkspaces.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == projectId && item.Scope == scope, token);
    }

    public async Task<JsonObject> ReadAsync(Guid projectId, Guid? ownerId, string? directory, long? before, Guid? requestId, CancellationToken token)
    {
        await DemandEnabled(projectId, token);
        if (before is <= 0) throw new ArgumentException("Некорректный cursor.");
        var owner = await Resolve(projectId, ownerId, directory, token);
        var run = owner is null ? null : await runs.GetForWorkContextAsync(owner.Id, token);
        var project = await projects.GetByIdAsync(projectId, token) ?? throw new KeyNotFoundException();
        var currentDirectory = owner is null ? RepositoryWorkspaceService.Address(directory!) : DevelopmentContext.Directory(owner, run, project.FullPath);
        var rows = owner is null ? [] : await db.TaskSupplements.AsNoTracking().Include(item => item.Images)
            .Where(item => item.ProjectId == projectId && item.TaskId == owner.Id && (!before.HasValue || item.Id < before))
            .OrderByDescending(item => item.Id).Take(21).ToArrayAsync(token);
        var page = rows.Take(20).ToArray();
        var assignments = owner is null ? [] : await db.DevelopmentAssignments.AsNoTracking()
            .Where(item => item.ProjectId == projectId && item.TaskId == owner.Id)
            .OrderBy(item => item.Id).ToArrayAsync(token);
        var knownRuns = new List<ProcessRun>(); if (run is not null) knownRuns.Add(run);
        if (owner is not null && page.Any(item => item.DialogueStageExecutionId.HasValue && item.TargetRunId != run?.Id))
            knownRuns.AddRange(await runs.ListSupersededAsync(owner.Id, token));
        var stage = run?.CurrentStageSnapshot;
        var fallback = stage?.Model;
        if (fallback is null)
            fallback = (await processes.ListAsync(token)).OrderByDescending(item => item.IsBuiltInDefault).FirstOrDefault(item => item.OpenCodeModel is not null)?.OpenCodeModel;
        var receipt = owner is null || requestId is null ? null : await db.TaskSupplements.AsNoTracking()
            .Where(item => item.ProjectId == projectId && item.TaskId == owner.Id && item.RequestId == requestId)
            .Select(item => new { item.Id, item.RequestId }).SingleOrDefaultAsync(token);
        var completions = owner is null ? [] : await db.DevelopmentStageEvents.AsNoTracking()
            .Where(item => db.ProcessRuns.Any(known => known.Id == item.RunId && (known.ProjectTaskId == owner.Id || known.WorkspaceId == owner.Id)))
            .OrderBy(item => item.Id).ToArrayAsync(token);
        var observations = owner is null ? [] : await db.TaskObservations.AsNoTracking().Where(item => item.TaskId == owner.Id)
            .OrderBy(item => item.Id).Select(item => new { source = "CoordinatorObservation", item.Id, item.Title, item.Reply, item.Error, item.Status, item.ObservedAt }).ToArrayAsync(token);
        var processing = owner is null ? null : await db.TaskSupplements.AsNoTracking()
            .Where(item => item.ProjectId == projectId && item.TaskId == owner.Id && item.DialogueModel != null && (item.Status == "Reviewing" || item.Status == "Applying"))
            .OrderBy(item => item.Id).Select(item => new { item.Id, item.Status, model = item.DialogueModel, variant = item.DialogueVariant }).FirstOrDefaultAsync(token);
        var humanRequests = new List<object>(); string? requestsError = null;
        if (assignments.Any(item => item.ExecutorChatId.HasValue && item.State == "Running") || run?.CurrentStageExecution?.OpenCodeChat is not null && run.Status == ProcessRunStatus.Running)
        {
            try
            {
                var pending = await native.ListPendingInboxItemsAsync([currentDirectory], token);
                if (run?.CurrentStageExecution?.OpenCodeChat is { } stageChat && pending.Any(item => item.SessionId == stageChat.SessionId))
                    humanRequests.Add(new { title = "Исполнитель этапа ожидает вопрос или permission", assignmentId = (long?)null });
                foreach (var assignment in assignments.Where(item => item.ExecutorChatId.HasValue && item.State == "Running"))
                {
                    using var connection = await services.GetRequiredService<ISessionTransport>().ConnectChatAsync(assignment.ExecutorChatId!.Value, token);
                    if (pending.Any(item => item.SessionId == connection.NativeSessionId)) humanRequests.Add(new { title = "Исполнитель поручения ожидает ваш ответ или permission", assignmentId = (long?)assignment.Id });
                }
            }
            catch (Exception error) when (error is HttpRequestException or InvalidOperationException or KeyNotFoundException or UnauthorizedAccessException)
            { requestsError = "Не удалось проверить вопросы и permissions исполнителей. История сохранена; проверьте Входящие."; }
        }
        return Object(new
        {
            ownerId = owner?.Id, directory = currentDirectory, runId = run?.Id,
            coordinator = owner is null ? null : await services.GetRequiredService<ModuleContracts.Sessions.Transport.ICoordinatorChatSessions>().ReadAsync("development-chat", projectId, owner.Id, currentDirectory, token),
            archived = owner?.IsArchived ?? false, canSend = owner?.IsArchived != true,
            model = fallback, variant = stage?.Variant,
            current = run is null ? null : new { status = run.Status.ToString(), stageTitle = stage?.Title, run.CurrentUserPrompt, run.Error,
                requiresHuman = run.Status is not (ProcessRunStatus.Running or ProcessRunStatus.Completed or ProcessRunStatus.Superseded),
                executionId = run.CurrentStageExecutionId },
            messages = page.Select(item => new
            {
                item.Id, item.RequestId, item.Text, item.Source, item.CreatedAt, item.Status, reply = item.Reason, item.Error,
                model = item.DialogueModel, variant = item.DialogueVariant,
                images = item.Images.OrderBy(image => image.Position).Select(image => new { image.Id, image.FileName,
                    url = $"/api/projects/{projectId}/tasks/{item.TaskId}/supplements/{item.Id}/images/{image.Id}" }),
                stageResult = item.DialogueStageExecutionId is { } execution ? knownRuns.SelectMany(known => known.TaskLog)
                    .LastOrDefault(log => log.StageExecutionId == execution && log.Kind == ProcessRunLogEntryKind.StageConclusion)?.Text : null
            }),
            nextCursor = rows.Length > 20 ? (long?)rows[19].Id : null,
            assignments = assignments.Select(item => new { assignment = DevelopmentAssignmentStore.View(item), item.SourceSupplementId }),
            notifications = Notifications(run, completions), observations, humanRequests, requestsError, receipt, processing
        });
    }

    private sealed record Notification(string Id, string Kind, string Title, string Text, DateTimeOffset? OccurredAt);
    private static Notification[] Notifications(ProcessRun? run, IReadOnlyList<DevelopmentStageEventRecord> completions)
    {
        var events = completions.Select(item => new Notification($"completion:{item.Id}", "Completed", "Завершено выполнение этапа", item.StageTitle, item.OccurredAt)).ToList();
        if (run is null) return events.ToArray();
        foreach (var execution in run.StageExecutions.OrderBy(item => item.Sequence))
        {
            var reference = run.Snapshot.Blocks.SelectMany(item => item.Stages).FirstOrDefault(item => item.StageId == execution.StageId);
            var title = run.Snapshot.StageSnapshots.FirstOrDefault(item => item.Hash == reference?.StageHash)?.Title ?? "Этап процесса";
            if (execution.Timing?.StartedAt is { } at) events.Add(new($"{run.Id}:start:{execution.Id}", "Started", "Начат этап", title, at));
        }
        if (run.Error is not null) events.Add(new($"{run.Id}:error:{run.CurrentStageExecutionId}:{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(run.Error)))}",
            "Error", "Ошибка этапа", run.Error, null));
        if (run.Status is ProcessRunStatus.WaitingForUser or ProcessRunStatus.WaitingForGitLabReview)
            events.Add(new($"{run.Id}:wait:{run.PendingInteractionId}:{run.CurrentStageExecutionId}:{run.Status}", "Waiting", "Нужен ваш ответ",
                run.CurrentUserPrompt ?? "Откройте действия этапа. Сообщение в чате не заменяет согласование или permission.", null));
        if (run.Status is ProcessRunStatus.Completed or ProcessRunStatus.Stopped)
            events.Add(new($"{run.Id}:state:{run.Status}", "State", run.Status == ProcessRunStatus.Completed ? "Процесс завершён" : "Процесс остановлен", "История чата и поручений сохранена.", null));
        return events.OrderBy(item => item.OccurredAt ?? DateTimeOffset.MaxValue).ThenBy(item => item.Id, StringComparer.Ordinal).ToArray();
    }

    public async Task<JsonObject> SendAsync(Guid projectId, HttpRequest http, CancellationToken token)
    {
        await DemandEnabled(projectId, token);
        DevelopmentDialogInput request; IReadOnlyList<InboxImage> images = [];
        if (http.HasFormContentType) (request, images) = await InboxReplyImages.ReadAsync<DevelopmentDialogInput>(http, token);
        else request = await http.ReadFromJsonAsync<DevelopmentDialogInput>(token) ?? throw new ArgumentException("Нет сообщения.");
        if (request.RequestId == Guid.Empty || string.IsNullOrWhiteSpace(request.Text) || request.Text.Length > 8000 || string.IsNullOrWhiteSpace(request.Model))
            throw new ArgumentException("Нужны RequestId, модель и сообщение от 1 до 8000 символов.");
        var models = await native.ListAvailableModelsAsync(token);
        var model = models.SingleOrDefault(item => item.Id == request.Model) ?? throw new ArgumentException("Выбранная модель недоступна. Другая не подставлена.");
        if (!string.IsNullOrEmpty(request.Variant) && !model.Variants.Contains(request.Variant)) throw new ArgumentException("Режим модели недоступен.");
        var owner = await Resolve(projectId, request.OwnerId, request.Directory, token);
        if (owner is null)
        {
            var opened = await workspaces.OpenDialogueAsync(projectId, request.RequestId, request.Directory!, token);
            owner = await projects.GetWorkContextAsync(projectId, opened.WorkspaceId, token) ?? throw new KeyNotFoundException();
        }
        if (owner.IsArchived) throw new InvalidOperationException("Чат в архиве доступен только для чтения.");
        using var lease = await inputGate.EnterAsync(owner.Id, token);
        var files = images.Select((file, index) => new AgentContextImageRecord { Position = index, FileName = file.Name,
            ContentType = file.Image.ContentType, Content = file.Image.ReadValidated() }).ToArray();
        var row = await db.TaskSupplements.Include(item => item.Images).SingleOrDefaultAsync(item => item.ProjectId == projectId && item.TaskId == owner.Id && item.RequestId == request.RequestId, token);
        if (row is not null)
        {
            if (row.Text != request.Text.Trim() || row.RunId != request.ExpectedRunId || row.DialogueModel != request.Model || row.DialogueVariant != request.Variant ||
                row.Source != "TaskChat" || row.Images.Count != files.Length || row.Images.OrderBy(item => item.Position).Zip(files).Any(pair => pair.First.FileName != pair.Second.FileName ||
                    pair.First.ContentType != pair.Second.ContentType || !pair.First.Content.AsSpan().SequenceEqual(pair.Second.Content)))
                throw new InvalidOperationException("RequestId уже использован с другим сообщением, профилем или вложениями.");
        }
        else
        {
            var run = await runs.GetForWorkContextAsync(owner.Id, token);
            if (run?.Id != request.ExpectedRunId) throw new InvalidOperationException("Процесс изменился. Черновик не отправлен в другой запуск.");
            var coordinatorSessions = services.GetRequiredService<ICoordinatorChatSessions>();
            var project = await projects.GetByIdAsync(projectId, token) ?? throw new KeyNotFoundException();
            var coordinatorDirectory = DevelopmentContext.Directory(owner, run, project.FullPath);
            var bound = await coordinatorSessions.ReadAsync("development-chat", projectId, owner.Id, coordinatorDirectory, token);
            if (bound?.State is "Deferred" or "Cancelled") bound = null;
            if (bound is not null)
            {
                try { await coordinatorSessions.DemandAsync("development-chat", projectId, owner.Id, coordinatorDirectory, bound.ChatId, token); }
                catch (UnauthorizedAccessException)
                {
                    await coordinatorSessions.RequestRepairAsync("development-chat", projectId, owner.Id, coordinatorDirectory, token);
                    throw new InvalidOperationException("Права чата изменены. Сообщение не отправлено; разрешите адресное восстановление роли координатора в форме подключения.");
                }
            }
            row = new() { ProjectId = projectId, TaskId = owner.Id, RunId = run?.Id, RequestId = request.RequestId, Text = request.Text.Trim(),
                Source = "TaskChat", DialogueModel = request.Model, DialogueVariant = request.Variant, CreatedAt = DateTimeOffset.UtcNow, TurnId = Guid.NewGuid(),
                ChatId = bound?.ChatId, DialogueChatCreationStarted = bound is not null };
            row.Images.AddRange(files); db.TaskSupplements.Add(row); await db.SaveChangesAsync(token);
        }
        return Object(new { row.RequestId, messageId = row.Id, ownerId = owner.Id, state = row.Status });
    }

    public async Task<JsonObject> ControlAsync(Guid projectId, DevelopmentDialogControl request, CancellationToken token)
    {
        await DemandEnabled(projectId, token);
        return Object(await driver.ControlAsync(projectId, request.OwnerId, request.AssignmentId, request.RequestId, request.Action, request.ExpectedRevision, token));
    }

    public async Task<JsonObject> ConnectCoordinatorAsync(Guid projectId, DevelopmentCoordinatorInput request, CancellationToken token)
    {
        await DemandEnabled(projectId, token);
        if (!request.AcceptCoordinatorRole || request.RequestId == Guid.Empty) throw new ArgumentException("Подтвердите переход выбранной сессии в ограниченную роль координатора.");
        var owner = await Resolve(projectId, request.OwnerId, request.Directory, token);
        var project = await projects.GetByIdAsync(projectId, token) ?? throw new KeyNotFoundException();
        var run = owner is null ? null : await runs.GetForWorkContextAsync(owner.Id, token);
        var directory = owner is null ? RepositoryWorkspaceService.Address(request.Directory!) : DevelopmentContext.Directory(owner, run, project.FullPath);
        // Validate native scope before creating a worktree context. No fake messages/tasks.
        if (owner is null)
        {
            await services.GetRequiredService<ModuleContracts.Sessions.IExternalChatSessions>().PreviewAsync("development-chat", projectId, directory, request.SessionId, token);
            var opened = await workspaces.OpenDialogueAsync(projectId, request.RequestId, directory, token);
            owner = await projects.GetWorkContextAsync(projectId, opened.WorkspaceId, token) ?? throw new KeyNotFoundException();
        }
        using var lease = await inputGate.EnterAsync(owner.Id, token);
        await DemandRebindIdle(owner, token);
        return Object(await services.GetRequiredService<ICoordinatorChatSessions>().AttachAsync("development-chat", projectId, owner.Id, directory, request.RequestId, request.SessionId, new("todograph", DevelopmentDialogCoordinator.Contract), token));
    }

    public async Task<JsonObject> CheckCoordinatorAsync(Guid projectId, DevelopmentCoordinatorDecision request, CancellationToken token)
    {
        await DemandEnabled(projectId, token);
        var owner = await Resolve(projectId, request.OwnerId, request.Directory, token) ?? throw new KeyNotFoundException("Рабочий контекст подключения не найден.");
        using var lease = await inputGate.EnterAsync(owner.Id, token);
        await DemandRebindIdle(owner, token);
        var run = await runs.GetForWorkContextAsync(owner.Id, token); var project = await projects.GetByIdAsync(projectId, token) ?? throw new KeyNotFoundException();
        var directory = DevelopmentContext.Directory(owner, run, project.FullPath);
        var chats = services.GetRequiredService<ICoordinatorChatSessions>();
        if (request.Option == "repair") return Object(await chats.RequestRepairAsync("development-chat", projectId, owner.Id, directory, token));
        return Object(request.Option == "check"
            ? await chats.CheckAsync("development-chat", projectId, owner.Id, directory, request.RequestId, token)
            : await chats.DecideAsync("development-chat", projectId, owner.Id, directory, request.RequestId, request.DecisionId ?? throw new ArgumentException("Нужен адрес обращения AInbox."), request.Option, token));
    }

    public async Task<JsonObject> CoordinatorHistoryAsync(Guid projectId, Guid? ownerId, string? directory, string? cursor, CancellationToken token)
    {
        await DemandEnabled(projectId, token);
        var owner = await Resolve(projectId, ownerId, directory, token) ?? throw new KeyNotFoundException("Рабочий контекст не найден.");
        var run = await runs.GetForWorkContextAsync(owner.Id, token); var project = await projects.GetByIdAsync(projectId, token) ?? throw new KeyNotFoundException();
        return await services.GetRequiredService<ICoordinatorChatSessions>().MessagesAsync("development-chat", projectId, owner.Id, DevelopmentContext.Directory(owner, run, project.FullPath), cursor, token);
    }
    private async Task DemandRebindIdle(IProcessWorkContext owner, CancellationToken token)
    {
        if (owner.IsArchived || await db.TaskSupplements.AnyAsync(item => item.TaskId == owner.Id && item.DialogueModel != null && (item.Status == "Pending" || item.Status == "Reviewing" || item.Status == "Applying"), token) ||
            await db.DevelopmentAssignments.AnyAsync(item => item.TaskId == owner.Id && item.State != "Completed" && item.State != "Blocked" && item.State != "Cancelled" && item.State != "Interrupted", token))
            throw new InvalidOperationException("Сначала завершите текущий разбор/поручения; подключение не переносит незавершённую работу и недоступно в архиве.");
    }
}
