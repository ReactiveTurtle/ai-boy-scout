using TodoGraph.Application.Processes;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Projects;
using System.Text.Json;
using TodoGraph.Domain.Processes;

namespace TodoGraph.Api.Endpoints;
public sealed record ContinueStageRequest(Guid ExpectedRunId, Guid ExecutionId, Guid InteractionId, string ActionId,
    IReadOnlyDictionary<string, string> Values, IReadOnlyList<Guid> ArtifactIds);

public sealed record StartProcessRunRequest(Guid ProcessId);
public sealed record SubmitProcessUserResponseRequest(string Response, Guid? ExpectedRunId = null, Guid? ExecutionId = null, Guid? InteractionId = null);
public sealed record RefreshProcessRunRequest(Guid ExpectedRunId, ProcessRefreshMode Mode);
public sealed record ContinueProcessRefreshRequest(Guid ExpectedRunId, long ExpectedRefreshId);
public sealed record RestartProcessRefreshRequest(Guid ExpectedRunId, long ExpectedRefreshId);
public sealed record ResumeProcessRunRequest(Guid ExpectedRunId, int ExpectedStopLogSequence);
public sealed record RequestStageResultRequest(Guid ExpectedRunId, Guid ExecutionId, int? ExpectedResumeLogSequence);
public sealed record ChangeStageModelRequest(Guid ExpectedRunId, Guid ExecutionId, int? ExpectedResumeLogSequence, string Model, string? Variant);
public sealed record SwitchProcessRunRequest(Guid ExpectedRunId, Guid ProcessId);
public sealed record AddArtifactCommentRequest(string Text, MarkdownCommentAnchor? Anchor);
public sealed record AdoptDocumentRequest(ArtifactDocumentType? DocumentType);
public sealed record SubmitArtifactReviewRequest(Guid StageExecutionId, IReadOnlyList<Guid> CommentIds);

public static class ProcessRunEndpoints
{
    public static IEndpointRouteBuilder MapProcessRunEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapArtifactRoleEndpoints();
        MapRoutes(endpoints, "/api/projects/{projectId:guid}/tasks/{taskId:guid}");
        var workspace = GitEndpointAccess.CreateGroup(endpoints, "/api/projects/{projectId:guid}/workspaces/{taskId:guid}");
        workspace.AddEndpointFilter(async (context, next) =>
        {
            var projectId = Guid.Parse((string)context.HttpContext.Request.RouteValues["projectId"]!);
            var ownerId = Guid.Parse((string)context.HttpContext.Request.RouteValues["taskId"]!);
            return await context.HttpContext.RequestServices.GetRequiredService<IProjectRepository>().GetWorkContextAsync(projectId, ownerId, context.HttpContext.RequestAborted)
                is TodoGraph.Domain.Projects.RepositoryWorkspace ? await next(context) : Results.NotFound();
        });
        MapRoutes(workspace, "");
        return endpoints;
    }
    private static IEndpointRouteBuilder MapRoutes(IEndpointRouteBuilder endpoints, string root)
    {
        endpoints.MapGet(root + "/process-runs/{runId:guid}/stage-executions/{executionId:guid}/rule-plan", async (
            Guid projectId, Guid taskId, Guid runId, Guid executionId, ProcessRunHandler handler, HttpResponse response, CancellationToken token) =>
        {
            response.Headers.CacheControl = "no-store";
            return await handler.GetStageRuleCheckPlanAsync(projectId, taskId, runId, executionId, token) is { } plan ? Results.Ok(plan) : Results.NotFound();
        });
        endpoints.MapGet(root + "/process-runs/{runId:guid}/artifacts/{artifactId:guid}/image", async Task<IResult> (
            Guid projectId, Guid taskId, Guid runId, Guid artifactId, HttpResponse response,
            IProjectRepository projects, IProcessRunRepository runs, CancellationToken cancellationToken) =>
        {
            var project = await projects.GetByIdAsync(projectId, cancellationToken);
            if (project is null || await projects.GetWorkContextAsync(projectId, taskId, cancellationToken) is null) return Results.NotFound();
            var run = await runs.GetForProjectTaskAsync(taskId, cancellationToken);
            if (run?.Id != runId)
                run = (await runs.ListSupersededAsync(taskId, cancellationToken)).SingleOrDefault(item => item.Id == runId);
            var image = run?.Artifacts.SingleOrDefault(item => item.Id == artifactId && item.Kind == ProcessArtifactKind.Image);
            if (image is null) return Results.NotFound();
            response.Headers["X-Content-Type-Options"] = "nosniff";
            response.Headers.CacheControl = "no-store";
            return Results.File(new ArtifactImage(image.ContentType, image.Content).ReadValidated(), image.ContentType);
        });
        endpoints.MapGet(root + "/timeline", (
            Guid projectId, Guid taskId, string? cursor, int? pageSize, ITaskTimelineReader reader, CancellationToken cancellationToken) =>
            ExecuteAsync(() => reader.ReadPageAsync(projectId, taskId, cursor, pageSize ?? 10, cancellationToken)));
        endpoints.MapPost(root + "/process-run/continue", (
            Guid projectId, Guid taskId, ContinueStageRequest request, ProcessRunHandler handler,
            ProcessRunCancellation cancellation, CancellationToken cancellationToken) => ExecuteAsync(() => cancellation.ChangeAsync(taskId,
                () => handler.ContinueAsync(projectId, taskId, request.ExpectedRunId, request.ExecutionId, request.InteractionId,
                    request.ActionId, request.Values, request.ArtifactIds, cancellationToken), cancellationToken)));
        endpoints.MapPost(root + "/process-run", async Task<IResult> (
            Guid projectId,
            Guid taskId,
            StartProcessRunRequest request,
            ProcessRunHandler handler,
            IProjectRepository projects,
            CancellationToken cancellationToken) =>
        {
            try
            {
                if (await projects.GetWorkContextAsync(projectId, taskId, cancellationToken) is TodoGraph.Domain.Projects.RepositoryWorkspace)
                    return Results.Conflict(new { error = "Для worktree используйте /git/workspace/process с RequestId и адресом каталога." });
                var run = await handler.StartAsync(projectId, taskId, request.ProcessId, cancellationToken);
                return run is null
                    ? Results.NotFound()
                    : Results.Created($"/api/projects/{projectId}/tasks/{taskId}/process-run", OpenCodeChatLinks.Project(run));
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = exception.Message });
            }
            catch (InvalidOperationException exception)
            {
                return Results.Conflict(new { error = exception.Message });
            }
        });

        endpoints.MapGet(root + "/process-run", (
            Guid projectId,
            Guid taskId,
            ProcessRunHandler handler,
            Microsoft.Extensions.Options.IOptions<OpenCodeServerOptions> options,
            CancellationToken cancellationToken) =>
            ExecuteAsync(async () => WithLegacyRefreshChat(await handler.GetAsync(projectId, taskId, cancellationToken), projectId, options.Value.BaseUri)));

        endpoints.MapGet(root + "/process-run/agent-activity", async Task<IResult> (
            Guid projectId, Guid taskId, IProjectRepository projects, IProcessRunRepository runs,
            IOpenCodeSessionClient openCode, CancellationToken cancellationToken) =>
        {
            var project = await projects.GetByIdAsync(projectId, cancellationToken);
            if (project is null || await projects.GetWorkContextAsync(projectId, taskId, cancellationToken) is null) return Results.NotFound();
            var run = await runs.GetForProjectTaskAsync(taskId, cancellationToken);
            if (run is null) return Results.NotFound();
            var execution = run.CurrentStageExecution ?? run.StageExecutions.OrderBy(item => item.Sequence).LastOrDefault();
            if (execution?.OpenCodeChat is not { } chat)
                return Results.Ok(new ProcessRunAgentActivity(run.Id, execution?.Id, null));
            try
            {
                var activity = await openCode.GetSessionActivityAsync(chat.SessionId,
                    run.DirectoryForExecution(execution.Id, project.FullPath), cancellationToken);
                return Results.Ok(new ProcessRunAgentActivity(run.Id, execution.Id, activity));
            }
            catch (Exception exception) when (exception is HttpRequestException or JsonException ||
                exception is OperationCanceledException && !cancellationToken.IsCancellationRequested)
            {
                return Results.Problem("Активность OpenCode временно недоступна.", statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        });

        endpoints.MapPost(root + "/process-run/retry", async Task<IResult> (
            Guid projectId,
            Guid taskId,
            ProcessRunHandler handler,
            Guid? expectedRunId, Guid? executionId, IProjectRepository projects, ProcessRunCancellation changes,
            CancellationToken cancellationToken) =>
        {
            try
            {
                var run = await changes.ChangeAsync<ProcessRunDto?>(taskId, async () =>
                {
                    if (await projects.GetWorkContextAsync(projectId, taskId, cancellationToken) is TodoGraph.Domain.Projects.RepositoryWorkspace)
                    {
                        var current = await handler.GetAsync(projectId, taskId, cancellationToken);
                        if (expectedRunId is null || executionId is null || current?.Id != expectedRunId || current.CurrentStageExecutionId != executionId)
                            throw new InvalidOperationException("Заблокированный этап изменился. Повтор не применён к другому исполнению.");
                    }
                    return await handler.RetryBlockedStageAsync(projectId, taskId, cancellationToken);
                }, cancellationToken);
                return run is null ? Results.NotFound() : Results.Ok(OpenCodeChatLinks.Project(run));
            }
            catch (InvalidOperationException exception)
            {
                return Results.Conflict(new { error = exception.Message });
            }
        });

        endpoints.MapPost(root + "/process-run/request-result", async Task<IResult> (
            Guid projectId, Guid taskId, RequestStageResultRequest request, ProcessRunHandler handler,
            IProjectRepository projects, IProcessRunRepository runs, IOpenCodeSessionClient openCode,
            ProcessRunCancellation cancellation, CancellationToken cancellationToken) =>
        {
            try
            {
                return await ExecuteAsync(() => cancellation.ChangeAsync<ProcessRunDto?>(taskId, async () =>
                {
                    var project = await projects.GetByIdAsync(projectId, cancellationToken);
                    if (project is null || await projects.GetWorkContextAsync(projectId, taskId, cancellationToken) is null) return null;
                    var run = await runs.GetForProjectTaskAsync(taskId, cancellationToken);
                    if (run is null) return null;
                    if (run.Id != request.ExpectedRunId || run.CurrentStageExecutionId != request.ExecutionId ||
                        run.CurrentStageResumeLogSequence != request.ExpectedResumeLogSequence || !run.CanRequestStageResult)
                        throw new InvalidOperationException("Состояние этапа изменилось. Обновите задачу перед запросом итога.");
                    var sessionId = run.CurrentStageExecution!.OpenCodeChat!.SessionId;
                    var directory = run.DirectoryForExecution(request.ExecutionId, project.FullPath);
                    using var probe = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    probe.CancelAfter(TimeSpan.FromSeconds(5));
                    ProcessStageResult? available = null;
                    try
                    {
                        available = await openCode.TryReadCompletedStageResultAsync(sessionId, directory, request.ExecutionId,
                            request.ExpectedResumeLogSequence, probe.Token);
                        if (available is not null) ValidateWorkingDirectory(available);
                    }
                    catch (Exception exception) when (exception is JsonException or InvalidOperationException or ArgumentException)
                    {
                        // An erroneous old answer is why continuation is needed, not a reason to disable it.
                        // Activity/human waits are still checked below before recording a new turn.
                        available = null;
                    }
                    if (available is { } result)
                    {
                        var applied = await handler.ApplyAvailableStageResultAsync(projectId, taskId, request.ExpectedRunId,
                            request.ExecutionId, request.ExpectedResumeLogSequence, result, cancellationToken);
                        if (applied is null || applied.Status != ProcessRunStatus.Blocked) return applied;
                    }
                    if (await openCode.IsSessionWaitingAsync(sessionId, directory, probe.Token))
                        throw new InvalidOperationException("Чат снова выполняется или ждёт пользователя. Дождитесь текущего ответа.");
                    return await handler.RequestStageResultAsync(projectId, taskId, request.ExpectedRunId,
                        request.ExecutionId, request.ExpectedResumeLogSequence, cancellationToken);
                }, cancellationToken));
            }
            catch (Exception exception) when (exception is HttpRequestException ||
                exception is OperationCanceledException && !cancellationToken.IsCancellationRequested)
            {
                return Results.Problem("OpenCode недоступен. Не удалось проверить исходный чат; запрос итога не отправлен.", statusCode: StatusCodes.Status503ServiceUnavailable);
            }
            catch (JsonException)
            {
                return Results.Conflict(new { error = "Ответ в исходном чате имеет неверный формат. Повторный запрос итога не отправлен." });
            }
            catch (Exception exception) when (exception is ProcessRunStoppedException or Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException)
            {
                return Results.Conflict(new { error = "Состояние этапа изменилось во время проверки чата. Обновите задачу." });
            }
        });

        endpoints.MapPost(root + "/process-run/stage-model", async Task<IResult> (
            Guid projectId, Guid taskId, ChangeStageModelRequest request, ProcessRunHandler handler,
            IProjectRepository projects, IProcessRunRepository runs, IOpenCodeSessionClient openCode,
            ProcessRunCancellation cancellation, CancellationToken cancellationToken) =>
        {
            try
            {
                return await ExecuteAsync(() => cancellation.ChangeAsync<ProcessRunDto?>(taskId, async () =>
                {
                    var project = await projects.GetByIdAsync(projectId, cancellationToken);
                    if (project is null || await projects.GetWorkContextAsync(projectId, taskId, cancellationToken) is null) return null;
                    var run = await runs.GetForProjectTaskAsync(taskId, cancellationToken);
                    if (run is null) return null;
                    if (run.Id != request.ExpectedRunId || run.CurrentStageExecutionId != request.ExecutionId ||
                        run.CurrentStageResumeLogSequence != request.ExpectedResumeLogSequence || !run.CanChangeStageModel)
                        throw new InvalidOperationException("Состояние этапа изменилось. Обновите задачу перед сменой модели.");
                    using var probe = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    probe.CancelAfter(TimeSpan.FromSeconds(5));
                    var available = await openCode.ListAvailableModelsAsync(probe.Token);
                    var selected = available.SingleOrDefault(model => model.Id == request.Model)
                        ?? throw new ArgumentException("Выбранная модель отсутствует в текущем списке подключённых моделей OpenCode.");
                    if (request.Variant is not null && !selected.Variants.Contains(request.Variant, StringComparer.Ordinal))
                        throw new ArgumentException("Выбранный вариант недоступен для этой модели.");
                    var chat = run.CurrentStageExecution!.OpenCodeChat!;
                    var directory = run.DirectoryForExecution(request.ExecutionId, project.FullPath);
                    try
                    {
                        if (await openCode.TryReadCompletedStageResultAsync(chat.SessionId, directory, request.ExecutionId,
                                request.ExpectedResumeLogSequence, probe.Token) is { } result)
                        {
                            ValidateWorkingDirectory(result);
                            return await handler.ApplyAvailableStageResultAsync(projectId, taskId, request.ExpectedRunId,
                                request.ExecutionId, request.ExpectedResumeLogSequence, result, cancellationToken);
                        }
                    }
                    catch (OpenCodeStageModelUnavailableException) { /* The known failed request is replaced only after the user's explicit choice. */ }
                    if (await openCode.IsSessionWaitingAsync(chat.SessionId, directory, probe.Token))
                        throw new InvalidOperationException("Чат уже выполняется или ждёт пользователя. Дождитесь текущего ответа.");
                    return await handler.ChangeStageModelAsync(projectId, taskId, request.ExpectedRunId, request.ExecutionId,
                        request.ExpectedResumeLogSequence, request.Model, request.Variant, cancellationToken);
                }, cancellationToken));
            }
            catch (Exception exception) when (exception is HttpRequestException ||
                exception is OperationCanceledException && !cancellationToken.IsCancellationRequested)
            {
                return Results.Problem("OpenCode недоступен. Модель этапа не изменена; повторите попытку после восстановления связи.", statusCode: StatusCodes.Status503ServiceUnavailable);
            }
            catch (JsonException)
            {
                return Results.Conflict(new { error = "Не удалось проверить данные OpenCode. Модель этапа не изменена." });
            }
            catch (Exception exception) when (exception is ProcessRunStoppedException or Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException)
            {
                return Results.Conflict(new { error = "Состояние этапа изменилось во время проверки. Обновите задачу." });
            }
        });

        endpoints.MapPost(root + "/process-run/user-response", (
            Guid projectId,
            Guid taskId,
            SubmitProcessUserResponseRequest request,
            ProcessRunHandler handler,
            IProjectRepository projects, ProcessRunCancellation changes,
            CancellationToken cancellationToken) =>
            ExecuteAsync(() => changes.ChangeAsync<ProcessRunDto?>(taskId, async () =>
            {
                if (await projects.GetWorkContextAsync(projectId, taskId, cancellationToken) is TodoGraph.Domain.Projects.RepositoryWorkspace)
                {
                    var current = await handler.GetAsync(projectId, taskId, cancellationToken);
                    if (current is null || request.ExpectedRunId != current.Id || request.ExecutionId != current.CurrentStageExecutionId ||
                        request.InteractionId is null || request.InteractionId != current.PendingInteractionId)
                        throw new InvalidOperationException("Исходное ожидание изменилось. Ответ не применён к другому этапу.");
                }
                return await handler.SubmitUserResponseAsync(projectId, taskId, request.Response, cancellationToken);
            }, cancellationToken)));

        endpoints.MapPost(root + "/process-run/reformulate-request", (
            Guid projectId,
            Guid taskId,
            ProcessRunHandler handler,
            CancellationToken cancellationToken) =>
            ExecuteAsync(() => handler.RequestUserPromptReformulationAsync(projectId, taskId, cancellationToken)));

        endpoints.MapPost(root + "/process-run/stop", (
            Guid projectId,
            Guid taskId,
            ProcessRunStopper stopper,
            ProcessRunCancellation cancellation,
            Guid? expectedRunId, ProcessRunHandler handler, IProjectRepository projects,
            CancellationToken cancellationToken) =>
            ExecuteAsync(() => cancellation.ChangeAsync<ProcessRunDto?>(taskId, async () =>
            {
                if (await projects.GetWorkContextAsync(projectId, taskId, cancellationToken) is TodoGraph.Domain.Projects.RepositoryWorkspace &&
                    (expectedRunId is null || (await handler.GetAsync(projectId, taskId, cancellationToken))?.Id != expectedRunId))
                    throw new InvalidOperationException("Запуск изменился. Остановка не применена к другому процессу.");
                return await stopper.StopAsync(projectId, taskId, cancellationToken);
            }, cancellationToken)));

        endpoints.MapPost(root + "/process-run/resume", (
            Guid projectId, Guid taskId, ResumeProcessRunRequest request, ProcessRunHandler handler,
            ProcessRunCancellation cancellation, CancellationToken cancellationToken) =>
            ExecuteAsync(() => cancellation.ChangeAsync<ProcessRunDto?>(taskId, async () =>
            {
                var run = await handler.ResumeAsync(projectId, taskId, request.ExpectedRunId,
                    request.ExpectedStopLogSequence, cancellationToken);
                if (run is not null) cancellation.Resume(taskId);
                return run;
            }, cancellationToken)));

        endpoints.MapPost(root + "/process-run/refresh", (
            Guid projectId, Guid taskId, RefreshProcessRunRequest request,
            [Microsoft.AspNetCore.Mvc.FromServices] ProcessRunRefresher refresher, CancellationToken cancellationToken) =>
            ExecuteAsync(() => refresher.QueueAsync(projectId, taskId, request.ExpectedRunId, request.Mode, cancellationToken)));
        endpoints.MapPost(root + "/process-run/refresh/continue", (
            Guid projectId, Guid taskId, ContinueProcessRefreshRequest request,
            [Microsoft.AspNetCore.Mvc.FromServices] ProcessRunRefresher refresher, CancellationToken cancellationToken) =>
            ExecuteAsync(() => refresher.ContinueAsync(projectId, taskId, request.ExpectedRunId, request.ExpectedRefreshId, cancellationToken)));
        endpoints.MapPost(root + "/process-run/refresh/restart", (
            Guid projectId, Guid taskId, RestartProcessRefreshRequest request,
            [Microsoft.AspNetCore.Mvc.FromServices] ProcessRunRefresher refresher, CancellationToken cancellationToken) =>
            ExecuteAsync(() => refresher.RestartAsync(projectId, taskId, request.ExpectedRunId, request.ExpectedRefreshId, cancellationToken)));

        endpoints.MapGet(root + "/process-run/history", async Task<IResult> (
            Guid projectId, Guid taskId, ProcessRunHandler handler, CancellationToken cancellationToken) =>
        {
            var history = await handler.ListHistoryAsync(projectId, taskId, cancellationToken);
            return history is null ? Results.NotFound() : Results.Ok(history.Select(OpenCodeChatLinks.Project));
        });

        endpoints.MapPost(root + "/process-run/switch", (
            Guid projectId, Guid taskId, SwitchProcessRunRequest request,
            ProcessRunHandler handler, ProcessRunStopper stopper, ProcessRunCancellation cancellation,
            CancellationToken cancellationToken) => ExecuteAsync(() => cancellation.ChangeAsync<ProcessRunDto?>(taskId, async () =>
        {
            var snapshot = await handler.GetSwitchSnapshotAsync(projectId, taskId, request.ExpectedRunId, request.ProcessId, cancellationToken);
            if (snapshot is null) return null;
            var current = await handler.GetAsync(projectId, taskId, cancellationToken);
            if (current?.Status != TodoGraph.Domain.Processes.ProcessRunStatus.Completed)
                await stopper.StopAsync(projectId, taskId, cancellationToken);
            var run = await handler.SwitchAsync(projectId, taskId, request.ExpectedRunId, snapshot, cancellationToken);
            if (run is not null) cancellation.Resume(taskId);
            return run;
        }, cancellationToken)));

        endpoints.MapGet(root + "/process-runs/{runId:guid}/artifact-comments", (
            Guid projectId, Guid taskId, Guid runId, ArtifactReviewHandler handler, CancellationToken cancellationToken) =>
            ExecuteAsync(() => handler.ListAsync(projectId, taskId, runId, cancellationToken)));

        endpoints.MapPost(root + "/process-runs/{runId:guid}/artifacts/{artifactId:guid}/comments", (
            Guid projectId, Guid taskId, Guid runId, Guid artifactId, HttpRequest http,
            ArtifactReviewHandler handler, CancellationToken cancellationToken) =>
            ExecuteAsync(async () =>
            {
                (AddArtifactCommentRequest request, IReadOnlyList<InboxImage> images) payload;
                try
                {
                    payload = http.HasFormContentType ? await InboxReplyImages.ReadAsync<AddArtifactCommentRequest>(http, cancellationToken)
                        : (await http.ReadFromJsonAsync<AddArtifactCommentRequest>(cancellationToken) ?? throw new ArgumentException("Не передано замечание."), []);
                }
                catch (JsonException error) { throw new ArgumentException("Не удалось прочитать замечание.", error); }
                return await handler.AddAsync(projectId, taskId, runId, artifactId, payload.request.Text, payload.request.Anchor, cancellationToken, payload.images);
            }));

        endpoints.MapGet(root + "/process-runs/{runId:guid}/artifact-comments/{commentId:guid}/images/{imageId:guid}",
            async (Guid projectId, Guid taskId, Guid runId, Guid commentId, Guid imageId, HttpResponse response,
                ArtifactReviewHandler handler, CancellationToken token) =>
            {
                var file = await handler.GetImageAsync(projectId, taskId, runId, commentId, imageId, token);
                response.Headers["X-Content-Type-Options"] = "nosniff";
                response.Headers.CacheControl = "no-store";
                return file is null ? Results.NotFound() : Results.File(file.Content, file.ContentType);
            });

        endpoints.MapPost(root + "/process-runs/{runId:guid}/artifacts/{artifactId:guid}/document-purpose", (
            Guid projectId, Guid taskId, Guid runId, Guid artifactId, AdoptDocumentRequest request,
            ArtifactReviewHandler handler, ProcessRunCancellation cancellation, CancellationToken cancellationToken) =>
            ExecuteAsync(() => cancellation.ChangeAsync(taskId,
                () => handler.AdoptAsync(projectId, taskId, runId, artifactId, request.DocumentType, cancellationToken), cancellationToken)));

        endpoints.MapPost(root + "/process-runs/{runId:guid}/artifact-review", (
            Guid projectId, Guid taskId, Guid runId, SubmitArtifactReviewRequest request,
            ArtifactReviewHandler handler, ProcessRunCancellation cancellation, CancellationToken cancellationToken) =>
            ExecuteAsync(() => cancellation.ChangeAsync(taskId,
                () => handler.SubmitAsync(projectId, taskId, runId, request.StageExecutionId, request.CommentIds, cancellationToken), cancellationToken)));

        return endpoints;
    }

    private static void ValidateWorkingDirectory(ProcessStageResult result)
    {
        if (result.WorkingDirectory is { } directory && (!Path.IsPathFullyQualified(directory) || !Directory.Exists(directory)))
            throw new ArgumentException("The Stage returned a working directory that does not exist or is not absolute.");
    }

    private static ProcessRunDto? WithLegacyRefreshChat(ProcessRunDto? run, Guid projectId, Uri serverUri)
    {
        if (run is null || run.Refresh is not null) return run;
        // Earlier refreshes already recorded their actual session identity in the immutable task log.
        var text = run.TaskLog.LastOrDefault(entry => entry.Kind == "ProcessRefreshed")?.Text;
        if (text is null) return run;
        var match = System.Text.RegularExpressions.Regex.Match(text, @"Сессия оценки: ([A-Za-z0-9_-]+)\.");
        if (!match.Success) return run;
        var sessionId = match.Groups[1].Value;
        return run with { Refresh = new ProcessRefreshOperationDto(0, projectId, run.ProjectTaskId, run.Id, "Completed",
            sessionId, OpenCodeProcessRefreshClient.ChatUrl(serverUri, sessionId), null, null) };
    }

    private static async Task<IResult> ExecuteAsync<T>(Func<Task<T?>> operation) where T : class
    {
        try
        {
            var run = await operation();
            return run is null ? Results.NotFound() : Results.Ok(run is ProcessRunDto dto
                ? (object)OpenCodeInboxCoordinator.ProjectWaitRequest(OpenCodeChatLinks.Project(dto)) : run);
        }
        catch (ArgumentException exception)
        {
            return Results.BadRequest(new { error = exception.Message });
        }
        catch (InvalidOperationException exception)
        {
            return Results.Conflict(new { error = exception.Message });
        }
    }
}
