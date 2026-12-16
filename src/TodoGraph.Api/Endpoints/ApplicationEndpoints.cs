using System.ComponentModel;
using System.Net;
using TodoGraph.Api.Applications;
using TodoGraph.Application.Projects;
using TodoGraph.Application.Processes;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;

namespace TodoGraph.Api.Endpoints;

public static class ApplicationEndpoints
{
    public static IEndpointRouteBuilder MapApplicationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/projects/{projectId:guid}");
        group.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            if (http.Connection.RemoteIpAddress is not { } remote || !IPAddress.IsLoopback(remote) ||
                http.Request.Headers.TryGetValue("Origin", out var value) &&
                (!Uri.TryCreate(value.ToString(), UriKind.Absolute, out var origin) || !origin.IsLoopback))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            try { return await next(context); }
            catch (ArgumentException exception) { return Results.BadRequest(new { error = exception.Message }); }
            catch (InvalidOperationException exception) { return Results.Conflict(new { error = exception.Message }); }
            catch (HttpRequestException) { return Results.Problem("OpenCode недоступен. Сохранённый вариант запуска не изменён.", statusCode: 503); }
            catch (OperationCanceledException) when (!http.RequestAborted.IsCancellationRequested)
            { return Results.Problem("Подготовка скриптов заняла слишком много времени. Сохранённый вариант не изменён.", statusCode: 504); }
            catch (Exception exception) when (exception is IOException or Win32Exception or UnauthorizedAccessException)
            {
                return Results.Problem(detail: exception.Message, statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        });

        group.MapApplicationPanel();
        group.MapApplicationLaunchSelection();
        group.MapApplicationLaunchRecovery();
        group.MapGet("/worktree/application/indicators", async Task<IResult> (Guid projectId, string directory,
            [Microsoft.AspNetCore.Mvc.FromServices] WorktreeApplicationLaunch application,
            [Microsoft.AspNetCore.Mvc.FromServices] WorktreeLaunchIndicators indicators, CancellationToken token) =>
        {
            try { return Results.Ok(await indicators.ReadAsync(application, projectId, directory, token)); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
        });
        group.MapGet("/worktree/application", async Task<IResult> (Guid projectId, string directory, [Microsoft.AspNetCore.Mvc.FromServices] WorktreeApplicationLaunch application, CancellationToken token) =>
            await Worktree(() => application.ReadAsync(projectId, directory, token)));
        group.MapPost("/worktree/application/start", async Task<IResult> (Guid projectId, StartWorktreeApplication request, [Microsoft.AspNetCore.Mvc.FromServices] WorktreeApplicationLaunch application, CancellationToken token) =>
            await Worktree(() => application.StartAsync(projectId, request, token)));
        group.MapPost("/worktree/application/stop", async Task<IResult> (Guid projectId, StopWorktreeApplication request, [Microsoft.AspNetCore.Mvc.FromServices] WorktreeApplicationLaunch application, CancellationToken token) =>
            await Worktree(() => application.StopAsync(projectId, request, token)));
        group.MapPost("/worktree/application/components/start", async Task<IResult> (Guid projectId, StartWorktreeComponent request, [Microsoft.AspNetCore.Mvc.FromServices] WorktreeApplicationLaunch application, CancellationToken token) =>
            await Worktree(() => application.StartComponentAsync(projectId, request, token)));
        group.MapPost("/worktree/application/components/stop", async Task<IResult> (Guid projectId, StopWorktreeComponent request, [Microsoft.AspNetCore.Mvc.FromServices] WorktreeApplicationLaunch application, CancellationToken token) =>
            await Worktree(() => application.StopComponentAsync(projectId, request, token)));
        group.MapGet("/worktree/application/components/operations/{operationId:guid}", async Task<IResult> (Guid projectId, Guid operationId, string directory, [Microsoft.AspNetCore.Mvc.FromServices] WorktreeApplicationLaunch application, CancellationToken token) =>
        {
            try { return Results.Ok(await application.ReadComponentOperationAsync(projectId, directory, operationId, token)); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
        });
        group.MapPost("/worktree/application/components/actions/run", async Task<IResult> (Guid projectId, RunWorktreeComponentAction input, [Microsoft.AspNetCore.Mvc.FromServices] WorktreeApplicationLaunch application, CancellationToken token) =>
        {
            try { return Results.Ok(await application.RunComponentActionAsync(projectId, input, token)); } catch (KeyNotFoundException) { return Results.NotFound(); }
        });
        group.MapGet("/worktree/application/components/actions/{operationId:guid}", async Task<IResult> (Guid projectId, Guid operationId, string directory, [Microsoft.AspNetCore.Mvc.FromServices] WorktreeApplicationLaunch application, CancellationToken token) =>
        {
            try { return Results.Ok(await application.ReadComponentActionAsync(projectId, directory, operationId, token)); } catch (KeyNotFoundException) { return Results.NotFound(); }
        });
        group.MapPost("/worktree/application/components/actions/cancel", async Task<IResult> (Guid projectId, CancelWorktreeComponentAction input, [Microsoft.AspNetCore.Mvc.FromServices] WorktreeApplicationLaunch application, CancellationToken token) =>
        {
            try { return Results.Ok(await application.CancelComponentActionAsync(projectId, input, token)); } catch (KeyNotFoundException) { return Results.NotFound(); }
        });
        group.MapGet("/application", async Task<IResult> (Guid projectId, IProjectRepository projects,
            IProcessRunRepository runs, TaskApplicationRuntime runtime, ProjectApplicationHandles handles, CancellationToken token) =>
        {
            var project = await projects.GetByIdAsync(projectId, token);
            if (project is null) return Results.NotFound();
            var tasks = new List<ProjectApplicationTaskAccess>();
            foreach (var task in project.Tasks)
            {
                var run = await runs.GetForProjectTaskAsync(task.Id, token);
                var taskUrl = $"/api/projects/{project.Id}/tasks/{task.Id}/application";
                tasks.Add(new(task.Id, task.Title ?? task.TaskNumber ?? "Задача " + task.Id.ToString()[..8],
                    TaskDirectory(project, task, run), task.IsArchived, taskUrl, taskUrl + "/start", taskUrl + "/stop"));
            }
            var profileUrl = $"/api/projects/{project.Id}/application-profile";
            return Results.Ok(new ProjectApplicationInfo(project.Id, project.Name, runtime.GetProfile(project),
                profileUrl, TaskApplicationAgentAccess.Instructions, tasks.ToArray(), handles.Get(project)));
        });

        group.MapGet("/application-profile", async Task<IResult> (Guid projectId, IProjectRepository projects,
            TaskApplicationRuntime runtime, CancellationToken token) =>
        {
            var project = await projects.GetByIdAsync(projectId, token);
            return project is null ? Results.NotFound() : Results.Ok(runtime.GetProfile(project));
        });

        group.MapGet("/application-handles", async Task<IResult> (Guid projectId, IProjectRepository projects,
            ProjectApplicationHandles handles, CancellationToken token) =>
        {
            var project = await projects.GetByIdAsync(projectId, token);
            if (project is null) return Results.NotFound();
            return Results.Ok(handles.Get(project) is { } handle ? new[] { handle } : []);
        });
        group.MapPut("/application-handles/launch", async Task<IResult> (Guid projectId, CreateApplicationHandleRequest request,
            IProjectRepository projects, ProjectApplicationHandles handles, CancellationToken token) =>
        {
            var project = await projects.GetByIdAsync(projectId, token);
            return project is null ? Results.NotFound() : Results.Ok(handles.Create(project, request));
        });
        group.MapDelete("/application-handles/launch", async Task<IResult> (Guid projectId, string expectedVersion,
            IProjectRepository projects, ProjectApplicationHandles handles, CancellationToken token) =>
        {
            var project = await projects.GetByIdAsync(projectId, token);
            if (project is null) return Results.NotFound();
            handles.Delete(project, expectedVersion);
            return Results.NoContent();
        });
        group.MapPost("/application-handles/launch/invoke", (Guid projectId, InvokeApplicationHandleRequest request,
            IProjectRepository projects, IProcessRunRepository runs, TaskApplicationRuntime runtime, IServiceProvider services, CancellationToken token) =>
            Handle(projectId, request.TaskId, projects, runs, runtime, services, "start", token));

        group.MapGet("/tasks/{taskId:guid}/application", (Guid projectId, Guid taskId, IProjectRepository projects,
            IProcessRunRepository runs, TaskApplicationRuntime runtime, IServiceProvider services, CancellationToken token) => Handle(projectId, taskId, projects, runs, runtime, services, "status", token));
        group.MapPost("/tasks/{taskId:guid}/application/start", (Guid projectId, Guid taskId, StartTaskApplicationRequest? request,
            IProjectRepository projects, IProcessRunRepository runs, TaskApplicationRuntime runtime, IServiceProvider services, CancellationToken token) =>
            Handle(projectId, taskId, projects, runs, runtime, services, "start", token, request));
        group.MapPost("/tasks/{taskId:guid}/application/stop", (Guid projectId, Guid taskId, IProjectRepository projects,
            IProcessRunRepository runs, TaskApplicationRuntime runtime, IServiceProvider services, CancellationToken token) => Handle(projectId, taskId, projects, runs, runtime, services, "stop", token));
        group.MapPost("/tasks/{taskId:guid}/application/port-stop/preview", (Guid projectId, Guid taskId,
            IProjectRepository projects, IProcessRunRepository runs, TaskApplicationRuntime runtime, IServiceProvider services, CancellationToken token) =>
            HandlePortStop(projectId, taskId, projects, runs, runtime, services, null, token));
        group.MapPost("/tasks/{taskId:guid}/application/port-stop/confirm", (Guid projectId, Guid taskId,
            ConfirmApplicationPortStop request, IProjectRepository projects, IProcessRunRepository runs, TaskApplicationRuntime runtime, IServiceProvider services, CancellationToken token) =>
            HandlePortStop(projectId, taskId, projects, runs, runtime, services, request, token));
        return endpoints;
    }

    private static async Task<IResult> Worktree(Func<Task<WorktreeApplicationView>> action)
    {
        try { return Results.Ok(await action()); }
        catch (KeyNotFoundException) { return Results.NotFound(); }
    }

    private static async Task<IResult> Handle(Guid projectId, Guid taskId, IProjectRepository projects,
        IProcessRunRepository runs, TaskApplicationRuntime runtime, IServiceProvider services, string action, CancellationToken token, StartTaskApplicationRequest? request = null)
    {
        var project = await projects.GetByIdAsync(projectId, token);
        var task = project?.Tasks.SingleOrDefault(item => item.Id == taskId);
        if (task is null) return Results.NotFound();
        var run = await runs.GetForProjectTaskAsync(taskId, token);
        // Instruction-only stages hand off workingDirectory. Legacy runs can still have an explicit Worktree artifact/field.
        // A handoff back to the project's main checkout must never silently launch main as the task's instance.
        var directory = TaskDirectory(project!, task, run);
        var status = action switch
        {
            "start" => await runtime.StartApplicationAsync(project!, task, directory, request?.Components, token: token),
            "stop" => await runtime.StopApplicationAsync(project!, task, directory, token),
            _ => await runtime.GetApplicationAsync(project!, task, directory, token),
        };
        return Results.Ok(await WithPanelAsync(status, project!, services, token));
    }

    private static async Task<TaskApplicationStatus> WithPanelAsync(TaskApplicationStatus status, Project project, IServiceProvider services, CancellationToken token) =>
        services.GetService<ApplicationPanelStore>() is { } panel ? status with { Panel = await panel.ReadAsync(project, token) } : status;

    internal static string? TaskDirectory(Project project, ProjectTask task, ProcessRun? run)
    {
        var directory = run?.WorkingDirectory ?? run?.WorktreePath ?? task.WorktreePath;
        return directory is not null && Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory))
            .Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(project.FullPath)), StringComparison.OrdinalIgnoreCase) ? null : directory;
    }

    private static async Task<IResult> HandlePortStop(Guid projectId, Guid taskId, IProjectRepository projects,
        IProcessRunRepository runs, TaskApplicationRuntime runtime, IServiceProvider services, ConfirmApplicationPortStop? confirmation, CancellationToken token)
    {
        var project = await projects.GetByIdAsync(projectId, token);
        var task = project?.Tasks.SingleOrDefault(item => item.Id == taskId);
        if (task is null) return Results.NotFound();
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { project!.FullPath };
        string? directory = null;
        foreach (var item in project.Tasks)
        {
            var run = await runs.GetForProjectTaskAsync(item.Id, token);
            foreach (var path in new[] { item.WorktreePath, run?.WorkingDirectory, run?.WorktreePath })
                if (path is not null && Path.IsPathFullyQualified(path)) roots.Add(path);
            if (item.Id == taskId) directory = TaskDirectory(project, item, run);
        }
        return Results.Ok(confirmation is null ? (object)runtime.PreviewPortStop(project, task, roots)
            : await WithPanelAsync(runtime.ConfirmPortStop(project, task, directory, roots, confirmation), project, services, token));
    }
}
