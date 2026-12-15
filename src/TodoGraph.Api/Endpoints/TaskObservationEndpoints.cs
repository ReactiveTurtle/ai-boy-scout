using TodoGraph.Api.TaskSupplements;

namespace TodoGraph.Api.Endpoints;

public static class TaskObservationEndpoints
{
    public static IEndpointRouteBuilder MapTaskObservationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/projects/{projectId:guid}/tasks/{taskId:guid}/observations");
        group.MapGet("", (Guid projectId, Guid taskId, long? before, TaskObservationService service, CancellationToken token) =>
            Execute(async () => Results.Ok(await service.ReadAsync(projectId, taskId, before, token))));
        group.MapPost("/{id:long}/retry", (Guid projectId, Guid taskId, long id, TaskObservationService service, CancellationToken token) =>
            Execute(async () => { await service.RetryAsync(projectId, taskId, id, token); return Results.Accepted(value: new { queued = true }); }));
        return endpoints;
    }

    private static async Task<IResult> Execute(Func<Task<IResult>> action)
    {
        try { return await action(); }
        catch (KeyNotFoundException) { return Results.NotFound(); }
        catch (InvalidOperationException error) { return Results.Conflict(new { error = error.Message }); }
    }
}
