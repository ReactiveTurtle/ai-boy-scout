using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Processes;
using System.Text.Json;

namespace TodoGraph.Api.Endpoints;

public sealed record ReplyToInboxPermissionRequest(string Reply);
public sealed record ReplyToInboxQuestionRequest(string[][] Answers);

public static class InboxEndpoints
{
    public static IEndpointRouteBuilder MapInboxEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPost("/api/inbox/questions/{requestId}/reply-with-images", async Task<IResult> (
            string requestId, HttpRequest request, OpenCodeInboxCoordinator inbox, IOpenCodeSessionClient openCode,
            IProcessRunRepository runs, ProcessRunCancellation changes, CancellationToken ct) =>
        {
            try
            {
                var (payload, images) = await InboxReplyImages.ReadAsync<ReplyToInboxQuestionRequest>(request, ct);
                var item = await inbox.FindPendingRequestAsync(requestId, "Question", ct);
                if (item is null) return RequestNoLongerPending();
                if (item.WorkOwnerId is not { } taskId) return Results.BadRequest(new { error = "Вложения доступны для вопросов рабочего контекста." });
                return await changes.ChangeAsync<IResult>(taskId, async () =>
                {
                    item = await inbox.FindPendingRequestAsync(requestId, "Question", ct);
                    if (item is null) return RequestNoLongerPending();
                    if (payload.Answers is null || payload.Answers.Any(answer => answer is null) || payload.Answers.Length != item.Question?.Questions.Length)
                        return Results.BadRequest(new { error = "Передайте ответы на все вопросы в исходном порядке." });
                    await InboxReplyImages.StoreAsync(item, images, runs, ct);
                    // Persist and durably enqueue files before the tool reply unblocks the agent.
                    await openCode.AddInboxReplyImagesAsync(item, images, ct);
                    await inbox.ReplyToQuestionAsync(item, payload.Answers, ct);
                    return Results.Ok();
                }, ct);
            }
            catch (Exception error) when (error is ArgumentException or JsonException) { return Results.BadRequest(new { error = error.Message }); }
            catch (InvalidOperationException error) { return Results.Conflict(new { error = error.Message }); }
            catch (HttpRequestException error) when (IsStaleRequest(error)) { return RequestNoLongerPending(); }
            catch (HttpRequestException) { return OpenCodeUnavailable(); }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return OpenCodeUnavailable(); }
        });
        endpoints.MapGet("/api/inbox", async Task<IResult> (
            OpenCodeInboxCoordinator inbox,
            CancellationToken cancellationToken) =>
        {
            try
            {
                return Results.Ok(await inbox.GetPendingAsync(cancellationToken));
            }
            catch (HttpRequestException)
            {
                return OpenCodeUnavailable();
            }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return OpenCodeUnavailable();
            }
        });

        endpoints.MapPost("/api/inbox/permissions/{requestId}/reply", async Task<IResult> (
            string requestId,
            ReplyToInboxPermissionRequest request,
            OpenCodeInboxCoordinator inbox,
            CancellationToken cancellationToken) =>
        {
            if (request.Reply is not ("once" or "always" or "reject"))
                return Results.BadRequest(new { error = "Выберите допустимый вариант ответа на запрос доступа." });
            try
            {
                var replied = await inbox.ReplyToPermissionAsync(requestId, request.Reply, cancellationToken);
                if (!replied) return RequestNoLongerPending();
                return Results.Ok();
            }
            catch (HttpRequestException exception) when (IsStaleRequest(exception))
            {
                return RequestNoLongerPending();
            }
            catch (HttpRequestException)
            {
                return OpenCodeUnavailable();
            }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return OpenCodeUnavailable();
            }
        });

        endpoints.MapPost("/api/inbox/questions/{requestId}/reply", async Task<IResult> (
            string requestId,
            ReplyToInboxQuestionRequest request,
            OpenCodeInboxCoordinator inbox,
            CancellationToken cancellationToken) =>
        {
            if (request.Answers is null || request.Answers.Any(answer => answer is null))
                return Results.BadRequest(new { error = "Передайте ответы на все вопросы в исходном порядке." });
            try
            {
                var replied = await inbox.ReplyToQuestionAsync(requestId, request.Answers, cancellationToken);
                if (!replied) return RequestNoLongerPending();
                return Results.Ok();
            }
            catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
            catch (HttpRequestException exception) when (IsStaleRequest(exception))
            {
                return RequestNoLongerPending();
            }
            catch (HttpRequestException)
            {
                return OpenCodeUnavailable();
            }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return OpenCodeUnavailable();
            }
        });

        endpoints.MapPost("/api/inbox/questions/{requestId}/reject", async Task<IResult> (
            string requestId,
            OpenCodeInboxCoordinator inbox,
            CancellationToken cancellationToken) =>
        {
            try
            {
                var rejected = await inbox.RejectQuestionAsync(requestId, cancellationToken);
                if (!rejected) return RequestNoLongerPending();
                return Results.Ok();
            }
            catch (HttpRequestException exception) when (IsStaleRequest(exception))
            {
                return RequestNoLongerPending();
            }
            catch (HttpRequestException)
            {
                return OpenCodeUnavailable();
            }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return OpenCodeUnavailable();
            }
        });

        return endpoints;
    }

    private static bool IsStaleRequest(HttpRequestException exception) =>
        exception.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.Conflict;

    private static IResult OpenCodeUnavailable() => Results.Problem(
        "OpenCode недоступен. Запросы Inbox не удалось обновить.",
        statusCode: StatusCodes.Status503ServiceUnavailable);

    private static IResult RequestNoLongerPending() => Results.Conflict(new
    {
        error = "Запрос уже обработан или больше не ожидает ответа. Обновите Inbox.",
    });
}
