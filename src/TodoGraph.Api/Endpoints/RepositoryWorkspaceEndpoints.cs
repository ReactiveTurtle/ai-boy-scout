using TodoGraph.Api.Worktrees;
using Microsoft.EntityFrameworkCore;

namespace TodoGraph.Api.Endpoints;

public static class RepositoryWorkspaceEndpoints
{
    public static IEndpointRouteBuilder MapRepositoryWorkspaceEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = GitEndpointAccess.CreateGroup(endpoints, "/api/projects/{projectId:guid}/git/workspace");
        group.MapGet("", (Guid projectId, string directory, RepositoryWorkspaceService service, CancellationToken token) =>
            Invoke(async () => await service.ReadAsync(projectId, directory, token)));
        group.MapPost("/description", (Guid projectId, SaveWorkspaceDescription request, RepositoryWorkspaceService service, CancellationToken token) =>
            Invoke(async () => await service.DescribeAsync(projectId, request, token)));
        group.MapPost("/process", (Guid projectId, StartWorkspaceProcess request, RepositoryWorkspaceService service, CancellationToken token) =>
            Invoke(async () => await service.StartAsync(projectId, request, token)));
        return endpoints;
    }
    private static async Task<IResult> Invoke(Func<Task<object>> action)
    {
        try { return Results.Ok(await action()); }
        catch (KeyNotFoundException) { return Results.NotFound(); }
        catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
        catch (InvalidOperationException error) { return Results.Conflict(new { error = error.Message }); }
        catch (DbUpdateConcurrencyException) { return Results.Conflict(new { error = "Контекст изменился в другом окне. Перечитайте данные." }); }
    }
}
