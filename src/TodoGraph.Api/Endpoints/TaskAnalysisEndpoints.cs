using TodoGraph.Api.TaskAnalysis;
using TodoGraph.Api.OpenCode;
using TodoGraph.Domain.Processes;
using System.Text.Json;

namespace TodoGraph.Api.Endpoints;

public static class TaskAnalysisEndpoints
{
    public static IEndpointRouteBuilder MapTaskAnalysisEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/projects/{projectId:guid}/tasks/{taskId:guid}/analyses");
        group.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            return await next(context);
        });
        group.MapGet("/", async (Guid projectId, Guid taskId, long? before, TaskAnalysisQueue queue, CancellationToken token) =>
        {
            try
            {
                return await queue.ListAsync(projectId, taskId, before, token) is { } page ? Results.Ok(page) : Results.NotFound();
            }
            catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
        });
        group.MapPost("/", async (Guid projectId, Guid taskId, HttpRequest http, TaskAnalysisQueue queue, CancellationToken token) =>
        {
            try
            {
                (RequestTaskAnalysis request, IReadOnlyList<InboxImage> images) = http.HasFormContentType
                    ? await InboxReplyImages.ReadAsync<RequestTaskAnalysis>(http, token)
                    : (await http.ReadFromJsonAsync<RequestTaskAnalysis>(token) ?? throw new ArgumentException("Не передан запрос анализа."), []);
                return await queue.RequestAsync(projectId, taskId, request.RequestId, request.Comment, token, images) is { } analysis
                    ? Results.Accepted($"/api/projects/{projectId}/tasks/{taskId}/analyses/{analysis.Id}", TaskAnalysisView.From(analysis)) : Results.NotFound();
            }
            catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
            catch (JsonException) { return Results.BadRequest(new { error = "Не удалось прочитать запрос анализа." }); }
            catch (InvalidOperationException error) { return Results.Conflict(new { error = error.Message }); }
        });
        group.MapGet("/{analysisId:long}", async (Guid projectId, Guid taskId, long analysisId, TaskAnalysisQueue queue, CancellationToken token) =>
            await queue.GetAsync(projectId, taskId, analysisId, token) is { } detail ? Results.Ok(detail) : Results.NotFound());
        group.MapGet("/{analysisId:long}/navigation/{**resource}", async Task<IResult> (Guid projectId, Guid taskId, long analysisId, string resource,
            TodoGraph.Infrastructure.Persistence.TodoGraphDbContext db,
            [Microsoft.AspNetCore.Mvc.FromServices] TaskAnalysisNavigationMaterials materials, CancellationToken token) =>
        {
            var row = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.SingleOrDefaultAsync(db.TaskAnalyses,
                a => a.Id == analysisId && a.ProjectId == projectId && a.TaskId == taskId, token);
            if (row == null || row.Mode != TaskAnalysisNavigationMaterials.Mode) return Results.NotFound();
            try { return Results.Ok(await materials.ReadAsync(row, TaskAnalysisNavigationMaterials.Root(row) + resource, token)); }
            catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
            catch (Exception error) when (error is InvalidDataException or IOException or System.Text.Json.JsonException)
            { return Results.Conflict(new { error = "Источник недоступен или изменён; чтение не засчитано. " + error.Message }); }
        });
        group.MapGet("/{analysisId:long}/notes", async Task<IResult> (Guid projectId, Guid taskId, long analysisId, long? after, long? afterCompletion, TaskAnalysisControl control, CancellationToken token) =>
        {
            try { return await control.NotesAsync(projectId, taskId, analysisId, after, token, afterCompletion) is { } notes ? Results.Ok(notes) : Results.NotFound(); }
            catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
        });
        group.MapPost("/{analysisId:long}/enable-parallel", async Task<IResult> (Guid projectId, Guid taskId, long analysisId,
            TaskAnalysisControlRequest request, [Microsoft.AspNetCore.Mvc.FromServices] TaskAnalysisRangeControl control, CancellationToken token) =>
        {
            try { return await control.EnableAsync(projectId, taskId, analysisId, request, token) is { } saved ? Results.Accepted(value: saved) : Results.NotFound(); }
            catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
            catch (Exception error) when (error is InvalidOperationException or InvalidDataException or UnauthorizedAccessException or HttpRequestException or Microsoft.Data.Sqlite.SqliteException)
            { return Results.Conflict(new { error = error.Message }); }
        });
        foreach (var action in new[] { "pause", "resume" })
            group.MapPost("/{analysisId:long}/" + action, async Task<IResult> (Guid projectId, Guid taskId, long analysisId, TaskAnalysisControlRequest request,
                TaskAnalysisControl control, CancellationToken token) =>
            {
                try { return await control.ApplyAsync(projectId, taskId, analysisId, action, request, token) is { } saved ? Results.Accepted(value: saved) : Results.NotFound(); }
                catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
                catch (InvalidOperationException error) { return Results.Conflict(new { error = error.Message }); }
                catch (Microsoft.Data.Sqlite.SqliteException error) when (error.SqliteErrorCode == 19)
                { return Results.Conflict(new { error = "Другой анализ уже занял задачу. Действие не применено." }); }
            });
        group.MapGet("/{analysisId:long}/notes/{passId:long}/original-answer", async Task<IResult> (Guid projectId, Guid taskId,
            long analysisId, long passId, TaskAnalysisControl control, CancellationToken token) =>
            await control.OriginalAsync(projectId, taskId, analysisId, passId, token) is { } answer ? Results.Ok(answer) : Results.NotFound());
        group.MapPost("/{analysisId:long}/continue", async (Guid projectId, Guid taskId, long analysisId, ContinueTaskAnalysis request,
            TaskAnalysisContinuation continuation, CancellationToken token) =>
        {
            try
            {
                return await continuation.RequestAsync(projectId, taskId, analysisId, request.RequestId, token) is { } analysis
                    ? Results.Accepted($"/api/projects/{projectId}/tasks/{taskId}/analyses/{analysis.Id}", TaskAnalysisView.From(analysis)) : Results.NotFound();
            }
            catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
            catch (Exception error) when (error is InvalidOperationException or IOException or InvalidDataException or JsonException)
            { return Results.Conflict(new { error = error.Message }); }
        });
        group.MapGet("/{analysisId:long}/images/{imageId:guid}", async (Guid projectId, Guid taskId, long analysisId, Guid imageId,
            HttpResponse response, TaskAnalysisQueue queue, CancellationToken token) =>
        {
            response.Headers["X-Content-Type-Options"] = "nosniff";
            var file = await queue.ReadImageAsync(projectId, taskId, analysisId, imageId, token);
            return file is null ? Results.NotFound() : Results.File(file.Content, file.ContentType);
        });
        return endpoints;
    }
}
