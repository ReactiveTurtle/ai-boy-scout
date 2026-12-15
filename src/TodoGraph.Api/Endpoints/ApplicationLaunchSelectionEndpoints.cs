using TodoGraph.Api.Applications;
using TodoGraph.Application.Projects;

namespace TodoGraph.Api.Endpoints;

public static class ApplicationLaunchSelectionEndpoints
{
    // Mapped inside the common loopback/origin/error-filtered application group.
    public static void MapApplicationLaunchSelection(this RouteGroupBuilder group)
    {
        group.MapGet("/application-launch-provider", async Task<IResult> (Guid projectId, IProjectRepository projects,
            TaskApplicationRuntime runtime, CancellationToken token) =>
            await projects.GetByIdAsync(projectId, token) is null ? Results.NotFound() : Results.Ok(await runtime.ReadLaunchSelectionAsync(projectId, token)));
        group.MapPut("/application-launch-provider", async Task<IResult> (Guid projectId, SaveApplicationLaunchSelection request,
            IProjectRepository projects, TaskApplicationRuntime runtime, CancellationToken token) =>
        {
            var project = await projects.GetByIdAsync(projectId, token);
            return project is null ? Results.NotFound() : Results.Ok(await runtime.SaveLaunchSelectionAsync(project, request, token));
        });
    }
}
