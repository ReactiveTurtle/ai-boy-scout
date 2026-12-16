using Microsoft.AspNetCore.Mvc;
using TodoGraph.Api.Applications;

namespace TodoGraph.Api.Endpoints;

public static class ApplicationLaunchRecoveryEndpoints
{
    public static void MapApplicationLaunchRecovery(this RouteGroupBuilder group)
    {
        var routes = group.MapGroup("/worktree/application/recovery");
        routes.AddEndpointFilter(async (context, next) =>
        {
            var request = context.HttpContext.Request;
            if (request.Headers["Sec-Fetch-Site"] == "cross-site" || request.Headers.TryGetValue("Origin", out var origin) && origin != $"{request.Scheme}://{request.Host}")
                return Results.StatusCode(403);
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            try { return await next(context); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
        });
        routes.MapGet("", (Guid projectId, string directory, [FromServices] ApplicationLaunchRecovery recovery, CancellationToken token) => recovery.ReadAsync(projectId, directory, token));
        routes.MapPost("/{operationId:guid}/check", (Guid projectId, Guid operationId, CheckApplicationLaunchRecovery input, [FromServices] ApplicationLaunchRecovery recovery, CancellationToken token) =>
            recovery.CheckAsync(projectId, operationId, input, token));
        routes.MapPost("/{operationId:guid}/reply", (Guid projectId, Guid operationId, ReplyApplicationLaunchRecovery input, [FromServices] ApplicationLaunchRecovery recovery, CancellationToken token) =>
            recovery.ReplyAsync(projectId, operationId, input, token));
    }
}
