using Microsoft.EntityFrameworkCore;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Processes;
using System.Text.Json;

namespace TodoGraph.Api.Endpoints;

public sealed record ProcessInboxDetails(ProcessRunDto Run, IReadOnlyList<ArtifactCommentDto> Comments);

public static class ProcessInboxEndpoints
{
    public static IEndpointRouteBuilder MapProcessInboxEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/inbox/processes/{requestId}/reply-with-images", async Task<IResult> (
            string requestId, HttpRequest request, OpenCodeInboxCoordinator inbox, ProcessRunCancellation changes,
            ProcessRunHandler handler, IProcessRunRepository runs, CancellationToken ct) =>
        {
            try
            {
                var (payload, images) = await InboxReplyImages.ReadAsync<SubmitProcessUserResponseRequest>(request, ct);
                return await WithWaitAsync(requestId, inbox, changes, async item =>
                {
                    var run = await handler.GetAsync(item.ProjectId!.Value, item.WorkOwnerId!.Value, ct);
                    if (run is null) return Stale();
                    if (run.CurrentInboxForm?.Actions.Count > 0) return Results.BadRequest(new { error = "Используйте поля и кнопки формы этого этапа." });
                    if (string.IsNullOrWhiteSpace(payload.Response)) return Results.BadRequest(new { error = "Введите ответ, чтобы продолжить этап." });
                    await InboxReplyImages.StoreAsync(item, images, runs, ct);
                    var updated = await handler.SubmitUserResponseAsync(item.ProjectId!.Value, item.WorkOwnerId!.Value, payload.Response, ct);
                    return WaitResult(updated);
                }, ct);
            }
            catch (Exception error) when (error is ArgumentException or JsonException) { return Results.BadRequest(new { error = error.Message }); }
        });
        endpoints.MapPost("/api/inbox/processes/{requestId}/continue-with-images", async Task<IResult> (
            string requestId, HttpRequest request, OpenCodeInboxCoordinator inbox, ProcessRunCancellation changes,
            ProcessRunHandler handler, IProcessRunRepository runs, CancellationToken ct) =>
        {
            try
            {
                var (payload, images) = await InboxReplyImages.ReadAsync<ContinueStageRequest>(request, ct);
                return await WithWaitAsync(requestId, inbox, changes, async item =>
                {
                    var run = await handler.GetAsync(item.ProjectId!.Value, item.WorkOwnerId!.Value, ct);
                    if (run is null || run.Id != payload.ExpectedRunId || run.CurrentStageExecutionId != payload.ExecutionId || run.PendingInteractionId != payload.InteractionId)
                        return Stale();
                    // Validate the action on a fresh aggregate before saving any attachments.
                    var domain = (await runs.GetForWorkContextAsync(item.WorkOwnerId!.Value, ct))!;
                    domain.SubmitStageAction(payload.ExecutionId, payload.InteractionId, payload.ActionId, payload.Values, payload.ArtifactIds);
                    await InboxReplyImages.StoreAsync(item, images, runs, ct);
                    var updated = await handler.ContinueAsync(item.ProjectId!.Value, item.WorkOwnerId!.Value,
                        payload.ExpectedRunId, payload.ExecutionId, payload.InteractionId, payload.ActionId, payload.Values, payload.ArtifactIds, ct);
                    return WaitResult(updated);
                }, ct);
            }
            catch (Exception error) when (error is ArgumentException or JsonException) { return Results.BadRequest(new { error = error.Message }); }
        });
        endpoints.MapGet("/api/inbox/processes/{requestId}", (
            string requestId, OpenCodeInboxCoordinator inbox, ProcessRunCancellation changes,
            ProcessRunHandler handler, IArtifactCommentRepository comments, CancellationToken ct) =>
            WithWaitAsync(requestId, inbox, changes, async item =>
            {
                var run = await handler.GetAsync(item.ProjectId!.Value, item.WorkOwnerId!.Value, ct);
                return run is null ? Stale() : Results.Ok(new ProcessInboxDetails(run, await comments.ListAsync(run.Id, ct)));
            }, ct));

        endpoints.MapPost("/api/inbox/processes/{requestId}/reply", (
            string requestId, SubmitProcessUserResponseRequest request, OpenCodeInboxCoordinator inbox,
            ProcessRunCancellation changes, ProcessRunHandler handler, CancellationToken ct) =>
            WithWaitAsync(requestId, inbox, changes, async item =>
            {
                var run = await handler.GetAsync(item.ProjectId!.Value, item.WorkOwnerId!.Value, ct);
                if (run?.CurrentInboxForm?.Actions.Count > 0)
                    return Results.BadRequest(new { error = "Используйте поля и кнопки формы этого этапа." });
                if (string.IsNullOrWhiteSpace(request.Response)) return Results.BadRequest(new { error = "Введите ответ, чтобы продолжить этап." });
                var updated = await handler.SubmitUserResponseAsync(item.ProjectId!.Value, item.WorkOwnerId!.Value, request.Response, ct);
                return WaitResult(updated);
            }, ct));

        endpoints.MapPost("/api/inbox/processes/{requestId}/reformulate", (
            string requestId, OpenCodeInboxCoordinator inbox, ProcessRunCancellation changes,
            ProcessRunHandler handler, CancellationToken ct) => WithWaitAsync(requestId, inbox, changes, async item =>
            {
                var updated = await handler.RequestUserPromptReformulationAsync(item.ProjectId!.Value, item.WorkOwnerId!.Value, ct);
                return WaitResult(updated);
            }, ct));

        endpoints.MapPost("/api/inbox/processes/{requestId}/continue", (
            string requestId, ContinueStageRequest request, OpenCodeInboxCoordinator inbox,
            ProcessRunCancellation changes, ProcessRunHandler handler, CancellationToken ct) =>
            WithWaitAsync(requestId, inbox, changes, async item =>
            {
                var updated = await handler.ContinueAsync(item.ProjectId!.Value, item.WorkOwnerId!.Value,
                    request.ExpectedRunId, request.ExecutionId, request.InteractionId, request.ActionId, request.Values, request.ArtifactIds, ct);
                return WaitResult(updated);
            }, ct));
        return endpoints;
    }

    private static async Task<IResult> WithWaitAsync(string requestId, OpenCodeInboxCoordinator inbox,
        ProcessRunCancellation changes, Func<OpenCodeInboxItem, Task<IResult>> action, CancellationToken ct)
    {
        try
        {
            var item = await inbox.FindProcessWaitAsync(requestId, ct);
            if (item?.WorkOwnerId is not { } taskId) return Stale();
            return await changes.ChangeAsync(taskId, async () =>
            {
                var current = await inbox.FindProcessWaitAsync(requestId, ct);
                return current is null ? Stale() : await action(current);
            }, ct);
        }
        catch (ArgumentException exception) { return Results.BadRequest(new { error = exception.Message }); }
        catch (InvalidOperationException exception) { return Results.Conflict(new { error = exception.Message }); }
        catch (Exception exception) when (exception is DbUpdateConcurrencyException or ProcessRunStoppedException) { return Stale(); }
    }

    private static IResult WaitResult(ProcessRunDto? updated) => updated is null ? Stale()
        : Results.Ok(OpenCodeInboxCoordinator.ProjectWaitRequest(OpenCodeChatLinks.Project(updated)));

    private static IResult Stale() => Results.Conflict(new { error = "Запрос уже обработан или изменился. Обновите запрос перед ответом." });
}
