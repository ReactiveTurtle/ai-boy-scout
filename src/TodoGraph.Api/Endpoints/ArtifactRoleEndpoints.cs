using Microsoft.EntityFrameworkCore;
using TodoGraph.Domain.Processes;
using TodoGraph.Infrastructure.Persistence;

namespace TodoGraph.Api.Endpoints;

public static class ArtifactRoleEndpoints
{
    public sealed record Request(ArtifactRole? Role, ArtifactRole? ExpectedRole);

    public static void MapArtifactRoleEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapPut("/api/projects/{projectId:guid}/tasks/{taskId:guid}/images/{imageId:guid}/role", async Task<IResult> (
            Guid projectId, Guid taskId, Guid imageId, Request request, TodoGraphDbContext db, CancellationToken token) =>
        {
            if (!Valid(request)) return Results.BadRequest(new { error = "Неизвестная роль артефакта." });
            var images = db.Projects.Where(project => project.Id == projectId).SelectMany(project => project.Tasks)
                .Where(task => task.Id == taskId).SelectMany(task => task.Images).Where(image => image.Id == imageId);
            if (!await images.AnyAsync(token)) return Results.NotFound();
            var updated = await images.Where(image => image.Role == request.ExpectedRole)
                .ExecuteUpdateAsync(set => set.SetProperty(image => image.Role, request.Role), token);
            return Outcome(updated, request.Role);
        });
        MapRunRoles(endpoints, "/api/projects/{projectId:guid}/tasks/{taskId:guid}");
        MapRunRoles(endpoints, "/api/projects/{projectId:guid}/workspaces/{taskId:guid}");
    }
    private static void MapRunRoles(IEndpointRouteBuilder endpoints, string root)
    {
        endpoints.MapPut(root + "/process-runs/{runId:guid}/artifacts/{artifactId:guid}/role", async Task<IResult> (
            Guid projectId, Guid taskId, Guid runId, Guid artifactId, Request request, TodoGraphDbContext db, CancellationToken token) =>
        {
            if (!Valid(request)) return Results.BadRequest(new { error = "Неизвестная роль артефакта." });
            if (!await WorkContextQueries.OwnsAsync(db, projectId, taskId, token))
                return Results.NotFound();
            var rows = db.ProcessArtifacts.Where(artifact => artifact.Id == artifactId && artifact.ProcessRunId == runId &&
                db.ProcessRuns.Any(run => run.Id == runId && (run.ProjectTaskId == taskId || run.WorkspaceId == taskId) && run.Status != ProcessRunStatus.Superseded));
            if (!await rows.AnyAsync(token)) return Results.NotFound();
            var updated = await rows.Where(artifact => artifact.Role == request.ExpectedRole)
                .ExecuteUpdateAsync(set => set.SetProperty(artifact => artifact.Role, request.Role), token);
            return Outcome(updated, request.Role);
        });
    }

    private static bool Valid(Request request) => (request.Role is null || Enum.IsDefined(request.Role.Value)) &&
        (request.ExpectedRole is null || Enum.IsDefined(request.ExpectedRole.Value));
    private static IResult Outcome(int updated, ArtifactRole? role) => updated == 1 ? Results.Ok(new { role }) :
        Results.Conflict(new { error = "Назначение уже изменилось. Обновите задачу и повторите выбор." });
}
