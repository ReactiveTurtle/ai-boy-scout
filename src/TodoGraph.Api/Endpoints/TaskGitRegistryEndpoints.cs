using ModuleContracts.GitWorkspaces;
using TodoGraph.Application.Projects;

namespace TodoGraph.Api.Endpoints;

public static class TaskGitRegistryEndpoints
{
    public static IEndpointRouteBuilder MapTaskGitRegistryEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = TaskGitEndpoints.CreateLocalGroup(endpoints);
        group.MapGet("/registry", (Guid projectId, Guid taskId, IProjectRepository projects, IGitWorkspaceRegistry registry,
            CancellationToken token) => Invoke(projectId, taskId, projects, (root, consumer) => registry.ReadAsync(root, consumer, token), token));
        group.MapPost("/registry/connect", (Guid projectId, Guid taskId, ConnectGitResource request, IProjectRepository projects,
            IGitWorkspaceRegistry registry, CancellationToken token) =>
            Invoke(projectId, taskId, projects, (root, consumer) => registry.ConnectAsync(root, consumer, request, token), token));
        group.MapGet("/registry/history", (Guid projectId, Guid taskId, long? after, IProjectRepository projects,
            IGitWorkspaceRegistry registry, CancellationToken token) =>
            Invoke(projectId, taskId, projects, (root, consumer) => registry.HistoryAsync(root, consumer, after ?? 0, token), token));
        return endpoints;
    }

    private static async Task<IResult> Invoke<T>(Guid projectId, Guid taskId, IProjectRepository projects,
        Func<string, string, Task<T>> action, CancellationToken token)
    {
        var project = await projects.GetByIdAsync(projectId, token);
        if (project?.Tasks.Any(task => task.Id == taskId) != true) return Results.NotFound();
        try
        {
            // Neither repository path nor consumer identity is selected by the HTTP body/model.
            // This records an association only; ProcessRun.WorkingDirectory and Git are NOT changed.
            return Results.Ok(await action(project.FullPath, "todograph:task:" + taskId.ToString("N")));
        }
        catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
        catch (GitRegistryUnavailableException error) { return Results.Problem(error.Message, statusCode: 503); }
        catch (InvalidOperationException error) { return Results.Conflict(new { error = error.Message }); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        { return Results.Problem("Чтение Git-реестра не завершилось за отведённое время. Git-объекты не изменялись; повторяйте connect с исходным RequestId.", statusCode: 503); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        { return Results.Problem("Git-реестр или его хранилище недоступны. Git-объекты не изменялись; повторяйте connect с исходным RequestId.", statusCode: 503); }
    }
}
