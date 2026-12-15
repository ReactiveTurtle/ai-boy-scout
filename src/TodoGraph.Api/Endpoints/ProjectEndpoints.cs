using Microsoft.AspNetCore.SignalR;
using System.Net;
using System.Text;
using System.Text.Json;
using TodoGraph.Application.Projects.Commands;
using TodoGraph.Api.Hubs;
using TodoGraph.Application.Projects;
using TodoGraph.Application.Projects.Queries;
using TodoGraph.Api.Projects;

namespace TodoGraph.Api.Endpoints;

public sealed record CreateProjectRequest(string Name, string FullPath);

public static class ProjectEndpoints
{
    public static IEndpointRouteBuilder MapProjectEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapProjectAiProfileEndpoints();
        endpoints.MapPost("/api/projects/folder-picker", async (
            HttpContext context,
            IProjectFolderPicker folderPicker,
            CancellationToken cancellationToken) =>
        {
            if (context.Connection.RemoteIpAddress is not { } remoteAddress || !IPAddress.IsLoopback(remoteAddress) ||
                !Uri.TryCreate(context.Request.Headers.Origin.ToString(), UriKind.Absolute, out var origin) || !origin.IsLoopback)
                return Results.StatusCode(StatusCodes.Status403Forbidden);

            try
            {
                var fullPath = await folderPicker.PickFolderAsync(cancellationToken);
                return fullPath is null ? Results.NoContent() : Results.Ok(new { fullPath });
            }
            catch (PlatformNotSupportedException)
            {
                return Results.Problem("The native folder picker is available only on Windows.", statusCode: StatusCodes.Status501NotImplemented);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return Results.StatusCode(499);
            }
            catch
            {
                return Results.Problem("The native folder picker could not be opened.", statusCode: StatusCodes.Status500InternalServerError);
            }
        });

        endpoints.MapGet("/api/projects", async (
            ListProjectsQueryHandler handler,
            CancellationToken cancellationToken) =>
            Results.Ok(await handler.Handle(new ListProjectsQuery(), cancellationToken)));

        endpoints.MapPost("/api/projects", async Task<IResult> (
            CreateProjectRequest request,
            CreateProjectCommandHandler handler,
            IHubContext<ProjectHub> hub,
            ILoggerFactory loggerFactory,
            CancellationToken cancellationToken) =>
        {
            ProjectDto project;
            try
            {
                project = await handler.Handle(new CreateProjectCommand(request.Name, request.FullPath), cancellationToken);
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = exception.Message });
            }

            try
            {
                await hub.Clients.All.SendAsync(ProjectHub.ProjectCreatedEvent, project, cancellationToken);
            }
            catch (Exception exception)
            {
                loggerFactory.CreateLogger("ProjectSignalR").LogWarning(
                    exception,
                    "Project {ProjectId} was created, but its SignalR notification could not be sent.",
                    project.Id);
            }

            return Results.Created($"/api/projects/{project.Id}", project);
        });

        endpoints.MapGet("/api/projects/{projectId:guid}/tasks", async Task<IResult> (
            Guid projectId,
            ListProjectTasksQueryHandler handler,
            CancellationToken cancellationToken) =>
        {
            var tasks = await handler.Handle(new ListProjectTasksQuery(projectId), cancellationToken);
            return tasks is null ? Results.NotFound() : Results.Ok(tasks);
        });

        endpoints.MapGet("/api/projects/{projectId:guid}/tasks/archived", async (
            Guid projectId,
            ListArchivedProjectTasksQueryHandler handler,
            CancellationToken cancellationToken) =>
        {
            var tasks = await handler.Handle(new ListArchivedProjectTasksQuery(projectId), cancellationToken);
            return tasks is null ? Results.NotFound() : Results.Ok(tasks);
        });

        endpoints.MapGet("/api/projects/{projectId:guid}/tasks/{taskId:guid}", async (
            Guid projectId,
            Guid taskId,
            GetProjectTaskQueryHandler handler,
            CancellationToken cancellationToken) =>
        {
            var task = await handler.Handle(projectId, taskId, cancellationToken);
            return task is null ? Results.NotFound() : Results.Ok(task);
        });

        endpoints.MapPost("/api/projects/{projectId:guid}/tasks/{taskId:guid}/archive", async (
            Guid projectId,
            Guid taskId,
            SetProjectTaskArchiveCommandHandler handler,
            CancellationToken cancellationToken) =>
        {
            var task = await handler.Handle(new SetProjectTaskArchiveCommand(projectId, taskId, true), cancellationToken);
            return task is null ? Results.NotFound() : Results.Ok(task);
        });

        endpoints.MapPost("/api/projects/{projectId:guid}/tasks/{taskId:guid}/restore", async (
            Guid projectId,
            Guid taskId,
            SetProjectTaskArchiveCommandHandler handler,
            CancellationToken cancellationToken) =>
        {
            var task = await handler.Handle(new SetProjectTaskArchiveCommand(projectId, taskId, false), cancellationToken);
            return task is null ? Results.NotFound() : Results.Ok(task);
        });

        endpoints.MapPut("/api/projects/{projectId:guid}/tasks/{taskId:guid}", async Task<IResult> (
            Guid projectId,
            Guid taskId,
            HttpRequest httpRequest,
            UpdateProjectTaskDescriptionCommandHandler handler,
            CancellationToken cancellationToken) =>
        {
            try
            {
                var request = await ReadTaskContextAsync(httpRequest, cancellationToken);
                var task = await handler.Handle(
                    new UpdateProjectTaskDescriptionCommand(projectId, taskId, request.Description) { AdditionalImages = request.Images },
                    cancellationToken);
                return task is null ? Results.NotFound() : Results.Ok(task);
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = exception.Message });
            }
            catch (JsonException)
            {
                return Results.BadRequest(new { error = "Не удалось прочитать описание задачи." });
            }
            catch (InvalidOperationException exception)
            {
                return Results.Conflict(new { error = exception.Message });
            }
        });

        endpoints.MapPost("/api/projects/{projectId:guid}/tasks", async Task<IResult> (
            Guid projectId,
            HttpRequest httpRequest,
            CreateProjectTaskCommandHandler handler,
            CancellationToken cancellationToken) =>
        {
            try
            {
                var request = await ReadTaskContextAsync(httpRequest, cancellationToken);
                var task = await handler.Handle(
                    new CreateProjectTaskCommand(projectId, request.Description, request.Images),
                    cancellationToken);
                return task is null
                    ? Results.NotFound()
                    : Results.Created($"/api/projects/{projectId}/tasks/{task.Id}", task);
            }
            catch (ArgumentException exception)
            {
                return Results.BadRequest(new { error = exception.Message });
            }
        });

        endpoints.MapGet("/api/projects/{projectId:guid}/tasks/{taskId:guid}/images/{imageId:guid}", async (
            Guid projectId,
            Guid taskId,
            Guid imageId,
            GetProjectTaskImageQueryHandler handler,
            CancellationToken cancellationToken) =>
        {
            var image = await handler.Handle(projectId, taskId, imageId, cancellationToken);
            return image is null ? Results.NotFound() : Results.File(image.Content, image.ContentType);
        });

        return endpoints;
    }

    private static async Task<(string Description, IReadOnlyList<CreateProjectTaskImage> Images)> ReadTaskContextAsync(
        HttpRequest request,
        CancellationToken cancellationToken)
    {
        if (!request.HasFormContentType)
        {
            var jsonRequest = await request.ReadFromJsonAsync<CreateProjectTaskRequest>(cancellationToken);
            return jsonRequest is null
                ? throw new ArgumentException("A task description is required.")
                : (jsonRequest.Description, Array.Empty<CreateProjectTaskImage>());
        }

        var form = await request.ReadFormAsync(cancellationToken);
        var description = form["description"].ToString();
        var images = new List<CreateProjectTaskImage>();
        long totalBytes = 0;
        foreach (var file in form.Files.Where(file => file.Name == "images"))
        {
            if (file.Length <= 0 || file.Length > 10 * 1024 * 1024)
                throw new ArgumentException("Каждое изображение должно быть размером от 1 байта до 10 МБ.");
            totalBytes += file.Length;
            if (totalBytes > 25 * 1024 * 1024)
                throw new ArgumentException("Общий размер изображений не должен превышать 25 МБ.");

            await using var buffer = new MemoryStream((int)file.Length);
            await file.CopyToAsync(buffer, cancellationToken);
            var content = buffer.ToArray();
            if (content.Length != file.Length)
                throw new ArgumentException("Не удалось полностью прочитать изображение.");

            var contentType = DetectImageContentType(content);
            var fileName = Path.GetFileName(file.FileName);
            if (string.IsNullOrWhiteSpace(fileName))
                fileName = contentType switch
                {
                    "image/png" => "image.png",
                    "image/jpeg" => "image.jpg",
                    _ => "image.webp",
                };
            images.Add(new CreateProjectTaskImage(fileName, contentType, content));
        }

        return (description, images);
    }

    private static string DetectImageContentType(byte[] content)
    {
        if (content.Length >= 8 && content.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
            return "image/png";
        if (content.Length >= 3 && content[0] == 0xff && content[1] == 0xd8 && content[2] == 0xff)
            return "image/jpeg";
        if (content.Length >= 12 && Encoding.ASCII.GetString(content, 0, 4) == "RIFF" &&
            Encoding.ASCII.GetString(content, 8, 4) == "WEBP")
            return "image/webp";
        throw new ArgumentException("Поддерживаются только PNG, JPEG и WebP изображения.");
    }
}

public sealed record CreateProjectTaskRequest(string Description);
