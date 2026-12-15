using System.Net;
using ModuleContracts.Inbox;
using TodoGraph.Api.OpenCode;

namespace TodoGraph.Api.Endpoints;

public static class ManualRouteEndpoints
{
    public sealed record ChooseRoute(Guid ExpectedRunId, Guid ExecutionId, Guid InteractionId, string TransitionId, string? ActionId,
        IReadOnlyDictionary<string, string> Values, IReadOnlyList<Guid> ArtifactIds);
    public static void MapManualRouteEndpoints(this IEndpointRouteBuilder endpoints)
    {
        MapRoute(endpoints, "/api/projects/{projectId:guid}/tasks/{taskId:guid}");
        MapRoute(endpoints, "/api/projects/{projectId:guid}/workspaces/{taskId:guid}");
    }
    private static void MapRoute(IEndpointRouteBuilder endpoints, string root) =>
        endpoints.MapPost(root + "/process-run/route-choice", async Task<IResult> (
            Guid projectId, Guid taskId, ChooseRoute request, HttpContext context, IServiceProvider services, CancellationToken token) =>
        {
            var http = context.Request;
            if (context.Connection.RemoteIpAddress is not { } remote || !IPAddress.IsLoopback(remote) ||
                http.Headers.TryGetValue("Origin", out var origin) && (!Uri.TryCreate(origin.ToString(), UriKind.Absolute, out var uri) ||
                    !uri.IsLoopback || !string.Equals(uri.GetLeftPart(UriPartial.Authority), $"{http.Scheme}://{http.Host}", StringComparison.OrdinalIgnoreCase)))
                return Results.StatusCode(403);
            if (services.GetService<IInboxChoiceRequests>() is not { } client) return Results.Problem("AInbox не подключён. Результат сохранён; выбор пока недоступен.", statusCode: 503);
            try
            {
                var bridge = ActivatorUtilities.CreateInstance<AInboxRouteBridge>(services, client);
                return await bridge.SubmitAsync(projectId, taskId, request.ExpectedRunId, request.ExecutionId, request.InteractionId,
                    request.TransitionId, request.ActionId, request.Values, request.ArtifactIds, token) is { } result ? Results.Ok(result) : Results.NotFound();
            }
            catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
            catch (InvalidOperationException error) { return Results.Conflict(new { error = error.Message }); }
            catch (Exception error) when (error is HttpRequestException or IOException || error is OperationCanceledException && !token.IsCancellationRequested)
            { return Results.Problem("Выбор пока не подтверждён. Работа этапа сохранена. Обновите задачу; проверьте доступность AInbox и диагностику скриптов после этапа.", statusCode: 503); }
        });
}
