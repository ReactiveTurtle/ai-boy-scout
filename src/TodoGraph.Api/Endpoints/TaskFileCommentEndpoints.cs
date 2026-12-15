using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Api.FileComments;
using TodoGraph.Api.OpenCode;

namespace TodoGraph.Api.Endpoints;

public static class TaskFileCommentEndpoints
{
    public static IEndpointRouteBuilder MapTaskFileCommentEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = TaskGitEndpoints.CreateLocalGroup(endpoints);
        group.MapPost("/comments", (Guid projectId, Guid taskId, SubmitTaskFileComment request, TaskFileCommentService service, CancellationToken token) =>
            Invoke(async () => Results.Ok(await service.AddAsync(projectId, taskId, request, token))));
        group.MapGet("/comments", (Guid projectId, Guid taskId, long? before, TaskFileCommentService service, CancellationToken token) =>
            Invoke(async () => Results.Ok(await service.ReadAsync(projectId, taskId, before, token))));
        group.MapGet("/comments/{id:guid}", (Guid projectId, Guid taskId, Guid id, TaskFileCommentService service, CancellationToken token) =>
            Invoke(async () => await service.ReadOneAsync(projectId, taskId, id, token) is { } item ? Results.Ok(item) : Results.NotFound()));
        group.MapPost("/comments/review-submissions", (Guid projectId, Guid taskId, SubmitTaskFileReview request,
            TaskFileReviewService service, ProcessRunCancellation changes, CancellationToken token) =>
            Invoke(() => changes.ChangeAsync<IResult>(taskId, async () => Results.Ok(await service.SubmitAsync(projectId, taskId, request, token)), token)));
        group.MapGet("/comments/review-submissions/{requestId:guid}", (Guid projectId, Guid taskId, Guid requestId, TaskFileReviewService service, CancellationToken token) =>
            Invoke(async () => await service.ReadAsync(projectId, taskId, requestId, token) is { } receipt ? Results.Ok(receipt) : Results.NotFound()));
        return endpoints;
    }

    private static async Task<IResult> Invoke(Func<Task<IResult>> action)
    {
        try { return await action(); }
        catch (KeyNotFoundException) { return Results.NotFound(); }
        catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
        catch (InvalidOperationException error) { return Results.Conflict(new { error = error.Message }); }
        catch (Exception error) when (error is DbUpdateException or SqliteException or IOException or UnauthorizedAccessException)
        { return Results.Problem("Хранилище комментариев недоступно. При повторе сохранения используйте тот же RequestId и исходные аргументы.", statusCode: 503); }
    }
}
