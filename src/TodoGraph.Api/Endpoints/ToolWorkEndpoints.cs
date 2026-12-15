using TodoGraph.Api.ToolWork;

namespace TodoGraph.Api.Endpoints;

public static class ToolWorkEndpoints
{
    public static IEndpointRouteBuilder MapToolWorkEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/projects/{projectId:guid}/tasks/{taskId:guid}/tool-work");
        group.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            return await next(context);
        });
        group.MapGet("/", async (Guid projectId, Guid taskId, ToolWorkService service, CancellationToken token) =>
            await service.ReadAsync(projectId, taskId, token) is { } view ? Results.Ok(view) : Results.NotFound());
        group.MapPost("/start", async (Guid projectId, Guid taskId, StartToolWork request, ToolWorkService service, CancellationToken token) =>
        {
            try
            {
                return await service.StartAsync(projectId, taskId, request, token) is { } started
                    ? Results.Accepted($"/api/projects/{projectId}/tasks/{taskId}/tool-work", started) : Results.NotFound();
            }
            catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
            catch (InvalidOperationException error) { return Results.Conflict(new { error = error.Message }); }
        });
        return endpoints;
    }
}
