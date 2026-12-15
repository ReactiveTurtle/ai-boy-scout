using Microsoft.EntityFrameworkCore;
using TodoGraph.Api.Applications;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;

namespace TodoGraph.Api.Endpoints;

public static class ApplicationPanelEndpoints
{
    // Uses the existing application group's loopback/origin/error guards. Partial hosts without
    // the optional panel capability retain their old launch contract rather than inventing it.
    public static void MapApplicationPanel(this RouteGroupBuilder group)
    {
        group = group.MapGroup("");
        group.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            if (http.Request.Headers.TryGetValue("Origin", out var value) && (!Uri.TryCreate(value.ToString(), UriKind.Absolute, out var origin) ||
                origin.GetLeftPart(UriPartial.Authority) != $"{http.Request.Scheme}://{http.Request.Host}") || http.Request.Headers["Sec-Fetch-Site"] == "cross-site")
                return Results.StatusCode(403);
            http.Response.Headers.CacheControl = "no-store";
            return await next(context);
        });
        group.MapGet("/application-panel", async Task<IResult> (Guid projectId, IProjectRepository projects, IServiceProvider services, CancellationToken token) =>
        {
            if (services.GetService<ApplicationPanelStore>() is not { } store) return Results.NotFound();
            var project = await projects.GetByIdAsync(projectId, token);
            return project is null ? Results.NotFound() : Results.Ok(await store.ReadAsync(project, token));
        });
        group.MapPut("/application-panel", async Task<IResult> (Guid projectId, SaveApplicationPanel request, IProjectRepository projects, IServiceProvider services, CancellationToken token) =>
        {
            if (services.GetService<ApplicationPanelStore>() is not { } store) return Results.NotFound();
            var project = await projects.GetByIdAsync(projectId, token);
            if (project is null) return Results.NotFound();
            try { return Results.Ok(await store.SaveAsync(project, request, token)); }
            catch (DbUpdateException) { return Results.Conflict(new { error = "Панель изменена другим редактором. Перечитайте её; ваш черновик не потерян." }); }
        });
        group.MapPost("/tasks/{taskId:guid}/application/launch-preset", async Task<IResult> (Guid projectId, Guid taskId, StartApplicationPreset request,
            IProjectRepository projects, IProcessRunRepository runs, IServiceProvider services, CancellationToken token) =>
        {
            if (services.GetService<ApplicationPanelStore>() is not { } store) return Results.NotFound();
            var project = await projects.GetByIdAsync(projectId, token);
            var task = project?.Tasks.SingleOrDefault(item => item.Id == taskId);
            if (task is null) return Results.NotFound();
            var run = await runs.GetForProjectTaskAsync(taskId, token);
            return Results.Ok(await store.StartAsync(project!, task, ApplicationEndpoints.TaskDirectory(project!, task, run), request, token));
        });
        group.MapPost("/tasks/{taskId:guid}/application/check-readiness", async Task<IResult> (Guid projectId, Guid taskId, CheckApplicationReadiness request,
            IProjectRepository projects, IProcessRunRepository runs, IServiceProvider services, CancellationToken token) =>
        {
            if (services.GetService<ApplicationPanelStore>() is not { } panels || services.GetService<ApplicationReadinessService>() is not { } readiness) return Results.NotFound();
            var project = await projects.GetByIdAsync(projectId, token); var task = project?.Tasks.SingleOrDefault(item => item.Id == taskId);
            if (task is null) return Results.NotFound();
            var run = await runs.GetForProjectTaskAsync(taskId, token);
            return Results.Ok(await readiness.CheckAsync(project!, task, ApplicationEndpoints.TaskDirectory(project!, task, run), panels, request, token));
        });
    }
}
