using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using ModuleContracts.Sessions;
using ModuleContracts.Sessions.Transport;
using TodoGraph.Api.OpenCode;
using TodoGraph.Api.ToolWork;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;
using System.Collections.Concurrent;

namespace TodoGraph.Api.Development;

public sealed record DevelopmentExecutorResult(string Outcome, string Summary, string Evidence);
internal sealed record WorkshopContinuation(int Number, bool Submitted, string Feedback, int Repeated, string? Fingerprint = null);
internal sealed record WorkshopProgress(string Outcome, string Summary, string Evidence, WorkshopContinuation Continuation);

/// <summary>Consumed by the existing ProcessRun worker; never advances a Stage or creates a second scheduler.</summary>
public sealed class DevelopmentAssignmentDriver(IServiceScopeFactory scopes, IExecutorChatSessions chats,
    ISessionTransport transport, IDevelopmentExecutorAgent agent, DevelopmentWorktreeGate directories,
    DevelopmentExecutionAccess access, ProcessRunCancellation operations)
{
    private static readonly string[] Pending = ["Queued", "CreatingChat", "Running", "Uncertain"];
    private readonly ConcurrentDictionary<long, ProcessRunCancellation.Operation> active = new();
    private readonly ConcurrentDictionary<long, byte> manualStops = new();
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };

    public static string MessageId(long id, Guid dispatchRequestId) => $"msg_development_assignment_{dispatchRequestId:N}_{id}_work";

    // Trusted host-only admission. The dialogue coordinator/tool is deliberately a separate integration.
    public Task<DevelopmentAssignmentView> QueueAsync(Guid projectId, Guid taskId, long id, Guid requestId, CancellationToken token) =>
        operations.ChangeAsync(taskId, async () =>
        {
            if (requestId == Guid.Empty) throw new ArgumentException("Нужен идентификатор постановки поручения в работу.");
            await using var scope = scopes.CreateAsyncScope();
            var services = scope.ServiceProvider;
            using var input = await services.GetRequiredService<TodoGraph.Api.TaskSupplements.TaskSupplementGate>().EnterAsync(taskId, token);
            var db = services.GetRequiredService<TodoGraphDbContext>();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            var project = await services.GetRequiredService<IProjectRepository>().GetByIdAsync(projectId, token);
            var task = await services.GetRequiredService<IProjectRepository>().GetWorkContextAsync(projectId, taskId, token);
            if (project is null || task is null || task.IsArchived) throw new KeyNotFoundException();
            var row = await db.DevelopmentAssignments.SingleOrDefaultAsync(item => item.ProjectId == projectId && item.TaskId == taskId && item.Id == id, token)
                ?? throw new KeyNotFoundException();
            if (row.DispatchRequestId == requestId) return DevelopmentAssignmentStore.View(row);
            if (row.State != "Recorded" || row.DispatchRequestId is not null)
                throw new InvalidOperationException("Поручение уже получило запрос исполнения; повтор не создаёт новую попытку.");
            var run = await services.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(taskId, token);
            var stage = run?.CurrentStageSnapshot;
            if (run?.Status is ProcessRunStatus.Stopped or ProcessRunStatus.Stopping || row.Kind == "Stage" &&
                (run is null || run.Status != ProcessRunStatus.Running || row.RunId != run.Id || row.ExecutionId != run.CurrentStageExecutionId || row.SourceRevision != run.RecoveryStateRevision()))
                throw new InvalidOperationException("Контекст поручения изменился или требует отдельного ответа/возобновления. Исполнение не запущено.");
            if (run is not null && await db.TaskSupplements.AnyAsync(item => item.TaskId == taskId && item.TargetRunId == run.Id && item.BlocksExecution, token))
                throw new InvalidOperationException("Новые вводные ещё передаются текущему исполнителю.");
            var source = await db.TaskSupplements.AsNoTracking().SingleAsync(item => item.Id == row.SourceSupplementId, token);
            if (source.DialogueModel is not null && !await DevelopmentDialogAvailability.EnabledAsync(services, projectId, token))
                throw new InvalidOperationException("Плагин чата отключён. Новое поручение не запущено.");
            if (source.Source != "TaskChat" || source.ProjectId != projectId || source.TaskId != taskId || source.RunId != run?.Id)
                throw new InvalidOperationException("Источником должен оставаться пользовательский чат текущего запуска.");
            if (source.DialogueModel is not null && (source.StateRevision != (run?.RecoveryStateRevision() ?? DevelopmentContext.Revision(task, null, false)) ||
                await db.TaskSupplements.Where(item => item.TaskId == taskId).MaxAsync(item => item.Id, token) != source.ThroughId))
                throw new InvalidOperationException("Появились новые вводные или изменился процесс. Прежнее поручение не запущено.");
            var model = row.Kind == "Stage" ? stage?.Model : source.DialogueModel ?? stage?.Model;
            var variant = row.Kind == "Stage" ? stage?.Variant : source.DialogueModel is not null ? source.DialogueVariant : stage?.Variant;
            if (string.IsNullOrWhiteSpace(model))
                throw new InvalidOperationException("Нет закреплённого профиля исполнения.");
            var directory = DevelopmentWorktreeGate.Address(DevelopmentContext.Directory(task, run, project.FullPath));
            if (!Directory.Exists(directory)) throw new InvalidOperationException("Рабочий каталог недоступен; другой каталог не подставлен.");
            row.ContextJson = JsonSerializer.Serialize(new
            {
                assignment = new { row.Id, row.Kind, row.Instruction },
                task = new { task.Id, task.Title, task.Description, task.InitialDescription },
                source = new { source.Id, source.Source, source.Text },
                stage = row.Kind == "Stage" && stage is not null ? new { stage.Title, stage.Instructions, stage.CompletionCriteria, stage.Workflow, run!.LastUserAction } : null
            }, Json);
            row.Contract = (stage?.BasePrompt ?? "Follow the selected project's instructions and actual permissions.") + "\n\n" + DevelopmentExecutorAgent.Contract;
            if (Encoding.UTF8.GetByteCount(row.ContextJson) + Encoding.UTF8.GetByteCount(row.Contract) > 96 * 1024)
                throw new InvalidOperationException("Вход поручения превышает 96 КиБ UTF-8; контекст не обрезан.");
            row.DispatchRequestId = requestId; row.ContextRunId = run?.Id; row.ContextRevision = DevelopmentContext.Revision(task, run, row.Kind == "Stage");
            row.Directory = directory; row.Model = model; row.Variant = variant; row.State = "Queued"; row.Revision++;
            await db.SaveChangesAsync(token);
            await transaction.CommitAsync(token);
            return DevelopmentAssignmentStore.View(row);
        }, token);

    public async Task<bool> HasWorkAsync(Guid taskId, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().DevelopmentAssignments.AsNoTracking()
            .AnyAsync(item => item.TaskId == taskId && Pending.Contains(item.State), token);
    }

    public async Task<IReadOnlyList<Guid>> ListTaskIdsAsync(Guid projectId, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().DevelopmentAssignments.AsNoTracking()
            .Where(item => item.ProjectId == projectId && Pending.Contains(item.State)).Select(item => item.TaskId).Distinct().ToArrayAsync(token);
    }

    public async Task<bool> HoldsStageAsync(Guid taskId, ProcessRun run, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().DevelopmentAssignments.AsNoTracking().AnyAsync(item =>
            item.TaskId == taskId && item.Kind == "Stage" && item.RunId == run.Id && item.ExecutionId == run.CurrentStageExecutionId &&
            item.State != "Recorded" && item.State != "Cancelled", token);
    }

    public async Task<bool> TryRunAsync(Guid projectId, Guid taskId, ProcessRunCancellation.Operation operation, CancellationToken token)
    {
        DevelopmentAssignmentRecord? selected;
        var hostStopping = CancellationToken.None;
        await using (var scope = scopes.CreateAsyncScope())
        {
            hostStopping = scope.ServiceProvider.GetService<IHostApplicationLifetime>()?.ApplicationStopping ?? CancellationToken.None;
            selected = await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().DevelopmentAssignments.AsNoTracking()
                .Where(item => item.ProjectId == projectId && item.TaskId == taskId && Pending.Contains(item.State))
                .OrderBy(item => item.State == "Queued" ? 1 : 0).ThenBy(item => item.Id).FirstOrDefaultAsync(token);
        }
        if (selected is null) return false;
        if (selected.State == "Uncertain") return true; // Durable fence, never an automatic new attempt.
        using var lease = directories.TryEnter(selected.Directory!);
        if (lease is null || !await access.CanUseAsync(selected.Directory!, selected.Id, null, null, token)) return true;
        // Selection happens before the mutex. A competing poll may have completed that exact row in between.
        await using (var scope = scopes.CreateAsyncScope())
        {
            var current = await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().DevelopmentAssignments.AsNoTracking()
                .SingleAsync(item => item.Id == selected.Id, token);
            if (!Pending.Contains(current.State) || current.State == "Uncertain" || current.DispatchRequestId != selected.DispatchRequestId ||
                !DevelopmentWorktreeGate.Same(current.Directory!, selected.Directory!)) return true;
            selected = current;
        }
        var rowId = selected.Id;
        var scopedWorkshop = TodoGraph.Api.Workshop.WorkshopAuthoring.Scoped(selected.ContextJson);
        var sessionDirectory = scopedWorkshop ? TodoGraph.Api.Workshop.WorkshopAuthoring.RuntimeDirectory(selected.ContextJson!) : selected.Directory!;
        var messageId = MessageId(rowId, selected.DispatchRequestId!.Value);
        if (!active.TryAdd(rowId, operation)) return true;
        Guid? chatId = selected.ExecutorChatId;
        var drained = false;
        var creationPossible = selected.ChatCreationStarted;
        IDisposable? deployment = null;
        try
        {
            if (scopedWorkshop)
            {
                // Acquire BEFORE native creation/submission. A queued full updater
                // must not own build/test while waiting for this active assignment.
                await using var admissionServices = scopes.CreateAsyncScope();
                using var admissionCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
                var admission = admissionServices.ServiceProvider.GetRequiredService<TodoGraph.Api.Workshop.IWorkshopDeploymentAdmission>()
                    .EnterAsync(rowId, selected.RequestId, admissionCancellation.Token);
                try
                {
                    const string waiting = "Ожидает допуска к работе: полное обновление TodoGraph имеет приоритет своей очереди. Поручение сохранено; можно остановить ожидание.";
                    if (!admission.IsCompleted && selected.State == "Queued" && selected.Error != waiting)
                        await UpdateAsync(rowId, row => { if (row.State == "Queued") row.Error = waiting; }, token);
                    deployment = await admission;
                }
                catch
                {
                    // A failed/cancelled status write must not orphan a concurrently
                    // acquired admission handle or leave a background FIFO ticket.
                    admissionCancellation.Cancel();
                    try { (await admission).Dispose(); }
                    catch (Exception cleanup) when (cleanup is not OutOfMemoryException) { }
                    throw;
                }
            }
            if (!await CurrentAsync(selected, token, !selected.SubmissionStarted))
            {
                if (chatId is { } previous) { await agent.InterruptAsync(previous, token); drained = true; }
                await StateAsync(rowId, "Cancelled", "Контекст изменился или процесс остановлен; новое исполнение не запущено.", null, token);
                return true;
            }
            if (selected.Kind == "Stage")
            {
                await using var scope = scopes.CreateAsyncScope();
                var run = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(taskId, token))!;
                if (scope.ServiceProvider.GetService<TodoGraph.Api.RuleReviews.RuleReviewService>() is { } rules &&
                    !await rules.BeforeStageAsync(projectId, taskId, run, token) ||
                    scope.ServiceProvider.GetService<TodoGraph.Api.StageAutomation.StageAutomationRunner>() is { } automation &&
                    !await automation.EnsureAsync(projectId, taskId, run, "Before", token))
                {
                    await StateAsync(rowId, "Blocked", "Host-проверка перед этапом не пройдена; исполнитель не запущен.", null, token);
                    return true;
                }
                if (!await CurrentAsync(selected, token)) throw new InvalidOperationException("Контекст изменился во время host-проверки этапа.");
            }
            if (chatId is null)
            {
                if (selected.ChatCreationStarted) throw new InvalidOperationException("Исход прежнего создания сессии неизвестен; новый чат автоматически не создаётся.");
                creationPossible = true;
                await UpdateAsync(rowId, row => { row.ChatCreationStarted = true; row.State = "CreatingChat"; }, token);
                await using var createServices = scopes.CreateAsyncScope();
                var chat = scopedWorkshop
                    ? await createServices.ServiceProvider.GetRequiredService<IChatSessions>().CreateAsync(new($"Мастерская TodoGraph #{rowId}", sessionDirectory, null), token)
                    : await chats.CreateExecutorAsync($"Исполнитель поручения TodoGraph #{rowId}", sessionDirectory, token);
                chatId = chat.ChatId;
                using var persist = new CancellationTokenSource(TimeSpan.FromSeconds(10));
                await UpdateAsync(rowId, row => row.ExecutorChatId = chat.ChatId, persist.Token);
                selected.ExecutorChatId = chat.ChatId;
                if (!DevelopmentWorktreeGate.Same(chat.Directory, sessionDirectory))
                    throw new InvalidOperationException("SessionManagement вернул другой каталог исполнителя.");
            }
            using (var native = await transport.ConnectChatAsync(chatId.Value, token))
                operation.TrackSession(native.NativeSessionId, sessionDirectory);
            await using (var scope = scopes.CreateAsyncScope())
            {
                var chat = await scope.ServiceProvider.GetRequiredService<IChatSessions>().GetAsync(chatId.Value, token);
                if (chat is null || !DevelopmentWorktreeGate.Same(chat.Directory, sessionDirectory))
                    throw new InvalidOperationException("Зарегистрированная сессия недоступна или перемещена в другой каталог.");
            }
            if (!await CurrentAsync(selected, token, !selected.SubmissionStarted)) throw new InvalidOperationException("Контекст изменился перед отправкой поручения.");
            await using var authoringServices = scopes.CreateAsyncScope();
            await using var authoring = scopedWorkshop ? await authoringServices.ServiceProvider.GetRequiredService<TodoGraph.Api.Workshop.IWorkshopAuthoring>().OpenAsync(selected, token) : null;

            var profile = new ProcessDto(selected.ContextRunId ?? selected.RequestId, "Development assignment", false, selected.Model, selected.Variant, null, []);
            await using var evidenceScope = scopes.CreateAsyncScope();
            var images = await evidenceScope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().AgentContextImages.AsNoTracking()
                .Where(item => item.TaskSupplementId == selected.SourceSupplementId).OrderBy(item => item.Position)
                .Select(item => new OpenCodeImageInput(item.FileName, item.ContentType, item.Content)).ToArrayAsync(token);
            var continuation = scopedWorkshop && selected.ResultJson is not null
                ? JsonNode.Parse(selected.ResultJson)?["continuation"]?.Deserialize<WorkshopContinuation>(Json) : null;
            DevelopmentExecutorResult result;
            while (true)
            {
                if (authoring?.Completion.IsCompleted == true) throw new InvalidOperationException("Инструменты мастерской отключены; новое исполнение не запускается.");
                var currentMessage = continuation is null ? messageId : messageId + "_" + continuation.Number;
                var submitted = continuation?.Submitted ?? selected.SubmissionStarted;
                string answer;
                if (submitted)
                {
                    if (scopedWorkshop && selected.State == "Queued")
                        await UpdateAsync(rowId, row => { row.State = "Running"; row.Error = null; }, token);
                    while (true)
                    {
                        if (authoring?.Completion.IsCompleted == true) throw new InvalidOperationException("Инструменты мастерской отключены; новое исполнение не запускается.");
                        var observed = await agent.ObserveAsync(chatId.Value, currentMessage, sessionDirectory, token);
                        if (observed.Answer is { } ready) { answer = ready; break; }
                        if (!observed.Active) throw new InvalidOperationException("После прежней отправки нет готового результата и активной работы. Поручение не отправлено повторно.");
                        await Task.Delay(500, token);
                    }
                }
                else
                {
                    if (!await CurrentAsync(selected, token)) throw new InvalidOperationException("Контекст изменился перед продолжением; новый prompt не отправлен.");
                    var context = selected.ContextJson!;
                    if (continuation is not null)
                    {
                        continuation = continuation with { Submitted = true };
                        var progress = JsonNode.Parse(selected.ResultJson!)!; progress["continuation"] = JsonSerializer.SerializeToNode(continuation, Json);
                        selected.ResultJson = progress.ToJsonString();
                        var next = JsonNode.Parse(context)!;
                        next["workshopContinuation"] = new JsonObject { ["step"] = continuation.Number, ["hostInstruction"] = continuation.Feedback };
                        context = next.ToJsonString();
                    }
                    // Durable submission fence BEFORE every native input. Restart observes
                    // this exact ID, never creates a second user message or assignment.
                    await UpdateAsync(rowId, row => { row.SubmissionStarted = true; row.State = "Running"; row.Error = null; row.ResultJson = selected.ResultJson; }, token);
                    drained = false;
                    var work = agent.RunWithImagesAsync(chatId.Value, currentMessage, profile, selected.Contract!, context, images, token);
                    if (authoring is not null && (await Task.WhenAny(work, authoring.Completion) != work || authoring.Completion.IsCompleted))
                        throw new InvalidOperationException("Инструменты мастерской отключены до завершения работы.");
                    answer = await work;
                }
                // Final text is not proof that tools drained. Keep the assignment/mutex.
                await agent.InterruptAsync(chatId.Value, token); drained = true;
                if (Encoding.UTF8.GetByteCount(answer) > 64 * 1024) throw new InvalidOperationException("Ответ исполнителя превышает 64 КиБ; он не обрезан.");
                result = JsonSerializer.Deserialize<DevelopmentExecutorResult>(answer, Json) ?? throw new InvalidOperationException("Нет результата исполнителя.");
                if (!(result.Outcome is "Completed" or "Blocked" || scopedWorkshop && result.Outcome == "Continue") || string.IsNullOrWhiteSpace(result.Summary) || result.Summary.Length > 8000 ||
                    result.Evidence is null || result.Evidence.Length > 16000) throw new InvalidOperationException("Исполнитель вернул некорректный результат поручения.");
                var verification = authoring is null ? null : await authoring.WaitForVerificationAsync(token);
                if (authoring?.Completion.IsCompleted == true) throw new InvalidOperationException("Связь с инструментами мастерской потеряна; результат host-проверки сохранён, новый prompt не отправлен.");
                if (verification is { CanContinue: false })
                {
                    result = new("Blocked", verification.Summary, verification.Instructions);
                    break;
                }
                var feedback = verification?.Instructions ?? (scopedWorkshop && result.Outcome == "Completed" && authoring is not null ? await authoring.CompletionFeedbackAsync(token) : null);
                if (result.Outcome != "Continue" && feedback is null) break;
                feedback ??= "Продолжи исходное поручение без нового согласия на промежуточный шаг. Предыдущий промежуточный отчёт агента — контекст, не новое поручение и не разрешение. Не повторяй подтверждённые действия; продолжай необходимые изменения и проверки в прежних границах.";
                var fingerprint = authoring is null ? null : await authoring.ProgressFingerprintAsync(token);
                var repeated = continuation is not null && (fingerprint is not null ? continuation.Fingerprint == fingerprint : continuation.Feedback == feedback) ? continuation.Repeated + 1 : 0;
                if (repeated >= 3)
                {
                    result = new("Blocked", "Агент повторяет промежуточный результат без необходимого продвижения. Исходники и проверки сохранены; готовность не подтверждена.", feedback);
                    break;
                }
                continuation = new((continuation?.Number ?? 0) + 1, false, feedback, repeated, fingerprint);
                selected.ResultJson = JsonSerializer.Serialize(new WorkshopProgress("Continue", result.Summary, result.Evidence, continuation), Json);
                await operations.ChangeAsync(taskId, async () =>
                {
                    token.ThrowIfCancellationRequested();
                    if (!await CurrentAsync(selected, token)) throw new InvalidOperationException("Контекст изменился; автоматического продолжения нет.");
                    await UpdateAsync(rowId, row => { row.State = "Running"; row.ResultJson = selected.ResultJson; }, token);
                    return true;
                }, token);
            }
            // Serialize with Stop/other host changes, not with a model-generated approval or transition.
            await operations.ChangeAsync(taskId, async () =>
            {
                token.ThrowIfCancellationRequested();
                var current = await CurrentAsync(selected, token);
                await StateAsync(rowId, current ? result.Outcome : "Cancelled",
                    current ? null : "Результат сохранён как исторический: контекст поручения изменился.", JsonSerializer.Serialize(result, Json), token);
                return true;
            }, token);
        }
        catch (OperationCanceledException) when (scopedWorkshop && hostStopping.IsCancellationRequested &&
            chatId is null && !creationPossible && !selected.SubmissionStarted && !manualStops.ContainsKey(rowId))
        {
            // No native create/input was attempted. A deployment shutdown preserves
            // this exact queued dispatch for the next host, not an interrupted job
            // that needs another user message. Explicit Stop still wins below.
            using var persist = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await StateAsync(rowId, "Queued", "Ожидает допуска к работе: host обновляется. Исходное поручение сохранено; native-сессия и prompt ещё не создавались.", null, persist.Token);
        }
        catch (TodoGraph.Api.Workshop.WorkshopAccessNotReadyException error)
        {
            // The original dispatch fence/identity stay intact. In particular SubmissionStarted
            // is never cleared: recovery may observe an old input, but cannot submit it again.
            using var persist = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            if (selected.State != "Queued" || selected.Error != error.Message)
                await StateAsync(rowId, "Queued", error.Message, null, persist.Token);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            string? cleanupError = null;
            if (chatId is null && !creationPossible && !selected.SubmissionStarted) drained = true;
            if (chatId is { } owned && !drained)
            {
                try { using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(20)); await agent.InterruptAsync(owned, cleanup.Token); drained = true; }
                catch (Exception cleanup) { cleanupError = cleanup.Message; }
            }
            using var persist = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            if (scopedWorkshop && drained && !token.IsCancellationRequested)
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    if (await TodoGraph.Api.Workshop.WorkshopAccess.WasRejectedAsync(scope.ServiceProvider, selected, persist.Token))
                    {
                        await operations.ChangeAsync(taskId, async () =>
                        {
                            // Stop/context changes win; do not relabel an unrelated cancellation.
                            var latest = await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().DevelopmentAssignments.AsNoTracking()
                                .SingleAsync(item => item.Id == rowId, persist.Token);
                            if (latest.State is "Running" or "CreatingChat" or "Queued" && latest.ExecutorChatId == selected.ExecutorChatId &&
                                latest.RequestId == selected.RequestId && await CurrentAsync(selected, persist.Token))
                                await StateAsync(rowId, "AccessRejected", null, null, persist.Token);
                            else await StateAsync(rowId, "Cancelled", "Контекст поручения изменился; автоматического продолжения нет.", null, persist.Token);
                            return true;
                        }, persist.Token);
                        return true;
                    }
                }
                catch (Exception receiptError) when (receiptError is HttpRequestException or IOException or OperationCanceledException)
                { /* An unconfirmed source cannot turn an unrelated failure into a human rejection. */ }
            }
            await StateAsync(rowId, drained ? (token.IsCancellationRequested ? "Interrupted" : "Blocked") : "Uncertain",
                error.Message + (cleanupError is null ? "" : " Не подтверждена остановка: " + cleanupError), null, persist.Token);
        }
        finally
        {
            // authoring Dispose (MCP revoke + verification drain), native cleanup
            // and the durable terminal/unknown fence precede deployment release.
            deployment?.Dispose(); active.TryRemove(rowId, out _);
        }
        return true;
    }

    private async Task<bool> CurrentAsync(DevelopmentAssignmentRecord row, CancellationToken token, bool beforeSubmission = false)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var project = await services.GetRequiredService<IProjectRepository>().GetByIdAsync(row.ProjectId, token);
        var task = await services.GetRequiredService<IProjectRepository>().GetWorkContextAsync(row.ProjectId, row.TaskId, token);
        var run = await services.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(row.TaskId, token);
        var source = await services.GetRequiredService<TodoGraphDbContext>().TaskSupplements.AsNoTracking()
            .SingleAsync(item => item.Id == row.SourceSupplementId, token);
        if (source.Source is "PluginAction" or "WorkshopChat")
        {
            try { await services.GetRequiredService<PluginApprovedAssignmentAdmission>().ValidateAsync(row, source, beforeSubmission, token); }
            catch (Exception error) when (error is InvalidOperationException or KeyNotFoundException or UnauthorizedAccessException) { return false; }
        }
        var fromDialogue = source.DialogueModel is not null;
        if (fromDialogue && !await DevelopmentDialogAvailability.EnabledAsync(services, row.ProjectId, token)) return false;
        return task is not null && !task.IsArchived && project is not null && run?.Status is not (ProcessRunStatus.Stopped or ProcessRunStatus.Stopping) &&
            run?.Id == row.ContextRunId && (row.Kind != "Stage" || run is not null && run.Status == ProcessRunStatus.Running) &&
            DevelopmentContext.Revision(task, run, row.Kind == "Stage") == row.ContextRevision &&
            DevelopmentWorktreeGate.Same(DevelopmentContext.Directory(task, run, project.FullPath), row.Directory!);
    }

    public async Task<DevelopmentAssignmentView> ControlAsync(Guid projectId, Guid ownerId, long id, Guid requestId, string action, int expectedRevision, CancellationToken token)
    {
        if (requestId == Guid.Empty || action is not ("stop" or "reconcile")) throw new ArgumentException("Некорректное действие поручения.");
        await using var controlScope = scopes.CreateAsyncScope();
        using var control = await controlScope.ServiceProvider.GetRequiredService<TodoGraph.Api.TaskSupplements.TaskSupplementGate>().EnterAsync(ownerId, token);
        DevelopmentAssignmentRecord row;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var owner = await scope.ServiceProvider.GetRequiredService<IProjectRepository>().GetWorkContextAsync(projectId, ownerId, token);
            if (owner is null || owner.IsArchived) throw new KeyNotFoundException();
            row = await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().DevelopmentAssignments.AsNoTracking()
                .SingleOrDefaultAsync(item => item.Id == id && item.ProjectId == projectId && item.TaskId == ownerId, token) ?? throw new KeyNotFoundException();
        }
        if (row.ControlRequestId == requestId)
        {
            if (row.ControlAction != action) throw new InvalidOperationException("RequestId уже использован с другим действием.");
            return DevelopmentAssignmentStore.View(row);
        }
        if (row.Revision != expectedRevision) throw new InvalidOperationException("Поручение изменилось. Перечитайте состояние.");
        if (action == "stop" && active.TryGetValue(id, out var running))
        {
            manualStops[id] = 0;
            try { running.Cancel(); await running.Finished.WaitAsync(TimeSpan.FromSeconds(30), token); }
            finally { manualStops.TryRemove(id, out _); }
        }
        using var directoryLease = directories.TryEnter(row.Directory ?? throw new InvalidOperationException("У поручения нет закреплённого каталога."));
        if (directoryLease is null) throw new InvalidOperationException("Каталог занят исполнением. Дождитесь остановки и повторите исходный запрос.");
        if (action == "reconcile")
        {
            if (active.ContainsKey(id)) return DevelopmentAssignmentStore.View(row);
            if (row.ExecutorChatId is null || !row.SubmissionStarted || row.State != "Uncertain")
                throw new InvalidOperationException("Нет прежней отправки для наблюдения. Новый запуск этим действием не создаётся.");
            await UpdateAsync(id, item => { item.State = "Running"; item.Error = null; item.ControlRequestId = requestId; item.ControlAction = action; }, token);
        }
        else
        {
            if (row.State is "Completed" or "Cancelled" or "Interrupted") throw new InvalidOperationException("Поручение уже завершено.");
            if (row.ChatCreationStarted && row.ExecutorChatId is null)
                throw new InvalidOperationException("Исход создания исполнителя неизвестен. Без подтверждения его остановки блокировку каталога снимать нельзя.");
            if (row.ExecutorChatId is { } chat) await agent.InterruptAsync(chat, token);
            await UpdateAsync(id, item => { item.State = "Cancelled"; item.Error = "Остановлено явным действием пользователя. Повтор исполнения не выполнялся.";
                item.ControlRequestId = requestId; item.ControlAction = action; }, token);
        }
        await using var final = scopes.CreateAsyncScope();
        return DevelopmentAssignmentStore.View(await final.ServiceProvider.GetRequiredService<TodoGraphDbContext>().DevelopmentAssignments.AsNoTracking().SingleAsync(item => item.Id == id, token));
    }

    private Task StateAsync(long id, string state, string? error, string? result, CancellationToken token) =>
        UpdateAsync(id, row => { row.State = state; row.Error = error; if (result is not null) row.ResultJson = result; }, token);

    private async Task UpdateAsync(long id, Action<DevelopmentAssignmentRecord> change, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        var row = await db.DevelopmentAssignments.SingleAsync(item => item.Id == id, token);
        change(row); row.Revision++;
        await db.SaveChangesAsync(token);
    }
}
