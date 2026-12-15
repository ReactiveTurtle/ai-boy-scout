using ModuleContracts.GitWorkspaces;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;

namespace TodoGraph.Api.Endpoints;

public static class TaskGitEndpoints
{
    public static IEndpointRouteBuilder MapTaskGitEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = CreateLocalGroup(endpoints);
        group.MapGet("", (Guid projectId, Guid taskId, IProjectRepository projects, IProcessRunRepository runs,
            IGitStatusReader reader, CancellationToken token) => Read(projectId, taskId, false, projects, runs, reader, token));
        group.MapPost("/fetch", (Guid projectId, Guid taskId, IProjectRepository projects, IProcessRunRepository runs,
            IGitStatusReader reader, CancellationToken token) => Read(projectId, taskId, true, projects, runs, reader, token));
        group.MapGet("/diff", (Guid projectId, Guid taskId, IProjectRepository projects, IProcessRunRepository runs,
            IGitStatusReader reader, IGitDiffReader diff, CancellationToken token) => Read(projectId, taskId, false, projects, runs, reader, token, diff));
        group.MapPost("/diff/refresh", (Guid projectId, Guid taskId, IProjectRepository projects, IProcessRunRepository runs,
            IGitStatusReader reader, IGitDiffReader diff, CancellationToken token) => Read(projectId, taskId, true, projects, runs, reader, token, diff));
        return endpoints;
    }

    internal static RouteGroupBuilder CreateLocalGroup(IEndpointRouteBuilder endpoints) =>
        GitEndpointAccess.CreateGroup(endpoints, "/api/projects/{projectId:guid}/tasks/{taskId:guid}/git");

    private static async Task<IResult> Read(Guid projectId, Guid taskId, bool fetch, IProjectRepository projects,
        IProcessRunRepository runs, IGitStatusReader reader, CancellationToken token, IGitDiffReader? diff = null)
    {
        var project = await projects.GetByIdAsync(projectId, token);
        var task = project?.Tasks.SingleOrDefault(item => item.Id == taskId);
        if (task is null) return Results.NotFound();
        var run = await runs.GetForProjectTaskAsync(task.Id, token);
        var directory = run?.WorkingDirectory ?? run?.WorktreePath ?? task.WorktreePath;
        if (diff is not null) return Results.Ok(await diff.ReadAsync(project!.FullPath, directory, task.ParentBranch, fetch, token));
        return Results.Ok(await reader.ReadAsync(project!.FullPath, directory, task.ParentBranch, fetch, token));
    }
}
