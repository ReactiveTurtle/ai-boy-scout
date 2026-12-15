using ModuleContracts.GitWorkspaces;
using TodoGraph.Application.Projects;

namespace TodoGraph.Api.Endpoints;

public static class TaskGitCreationEndpoints
{
    public static IEndpointRouteBuilder MapTaskGitCreationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = TaskGitEndpoints.CreateLocalGroup(endpoints);
        group.MapPost("/creations", (Guid projectId, Guid taskId, CreateGitWorkspace request, IProjectRepository projects,
            IGitWorkspaceCreator creator, CancellationToken token) => Invoke(projectId, taskId, projects, async (root, consumer) =>
            {
                var receipt = await creator.CreateAsync(root, consumer, request, token);
                return receipt.State switch
                {
                    "Completed" => Results.Ok(receipt),
                    "Unconfirmed" => Results.Json(receipt, statusCode: 202),
                    _ => Results.Json(receipt, statusCode: 409),
                };
            }, token));
        group.MapGet("/creations/{requestId:guid}", (Guid projectId, Guid taskId, Guid requestId, IProjectRepository projects,
            IGitWorkspaceCreator creator, CancellationToken token) => Invoke(projectId, taskId, projects, async (root, consumer) =>
                await creator.ReadAsync(root, consumer, requestId, token) is { } receipt ? Results.Ok(receipt) : Results.NotFound(), token));
        group.MapGet("/creations", (Guid projectId, Guid taskId, long? after, IProjectRepository projects,
            IGitWorkspaceCreator creator, CancellationToken token) => Invoke(projectId, taskId, projects, async (root, consumer) =>
                Results.Ok(await creator.HistoryAsync(root, consumer, after ?? 0, token)), token));
        return endpoints;
    }

    private static async Task<IResult> Invoke(Guid projectId, Guid taskId, IProjectRepository projects,
        Func<string, string, Task<IResult>> action, CancellationToken token)
    {
        var project = await projects.GetByIdAsync(projectId, token);
        if (project?.Tasks.Any(task => task.Id == taskId) != true) return Results.NotFound();
        try { return await action(project.FullPath, "todograph:task:" + taskId.ToString("N")); }
        catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
        catch (GitCreationUnavailableException error) { return Results.Problem(error.Message, statusCode: 503); }
        catch (InvalidOperationException error) { return Results.Conflict(new { error = error.Message }); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { return Results.Problem("Создание/чтение квитанции не завершилось вовремя. Git мог выполниться; сохраняйте исходный RequestId, не создавайте повторно.", statusCode: 503); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { return Results.Problem("Создание/чтение квитанции недоступно. Git мог выполниться; сохраняйте исходный RequestId и проверьте состояние.", statusCode: 503); }
    }
}
