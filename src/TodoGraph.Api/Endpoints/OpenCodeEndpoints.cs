using TodoGraph.Api.OpenCode;
using ModuleContracts.Sessions.Transport;

namespace TodoGraph.Api.Endpoints;

public static class OpenCodeEndpoints
{
    public static IEndpointRouteBuilder MapOpenCodeEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/opencode/chats/{chatId:guid}", async Task<IResult> (Guid chatId,
            [Microsoft.AspNetCore.Mvc.FromServices] ISessionTransport transport, CancellationToken token) =>
        {
            try
            {
                using var connection = await transport.ConnectChatAsync(chatId, token);
                return Results.Redirect(OpenCodeProcessRefreshClient.ChatUrl(connection.Client.BaseAddress!, connection.NativeSessionId));
            }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (Exception error) when (error is InvalidOperationException or HttpRequestException ||
                error is OperationCanceledException && !token.IsCancellationRequested)
            { return Results.Problem("Зарегистрированный чат сейчас недоступен.", statusCode: 503); }
        });
        endpoints.MapGet("/api/opencode/chat/{sessionId}", async Task<IResult> (string sessionId, [Microsoft.AspNetCore.Mvc.FromServices] ISessionTransport transport, CancellationToken token) =>
        {
            if (!sessionId.StartsWith("ses", StringComparison.Ordinal) || sessionId.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-')))
                return Results.BadRequest();
            try
            {
                using var connection = await transport.ConnectAsync(token);
                return Results.Redirect(OpenCodeProcessRefreshClient.ChatUrl(connection.Client.BaseAddress!, sessionId));
            }
            catch (Exception error) when (error is InvalidOperationException or HttpRequestException ||
                error is OperationCanceledException && !token.IsCancellationRequested)
            {
                return Results.Problem("OpenCode v2 shared service is unavailable. Start OpenCode and try again.", statusCode: 503);
            }
        });
        endpoints.MapGet("/api/opencode/models", async Task<IResult> (
            IOpenCodeSessionClient openCode,
            CancellationToken cancellationToken) =>
        {
            try
            {
                return Results.Ok(await openCode.ListAvailableModelsAsync(cancellationToken));
            }
            catch (HttpRequestException)
            {
                return Results.Problem("The OpenCode model catalog is unavailable.", statusCode: StatusCodes.Status503ServiceUnavailable);
            }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return Results.Problem("The OpenCode model catalog request timed out.", statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        });

        return endpoints;
    }
}
