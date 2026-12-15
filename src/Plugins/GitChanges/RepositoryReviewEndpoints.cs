using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using System.Text.Json.Nodes;

namespace TodoGraph.GitChangesPlugin;

internal static class RepositoryReviewEndpoints
{
    internal static void Map(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/projects/{projectId:guid}/review");
        group.MapGet("/comments/files", (Guid projectId, string directory, [FromServices] RepositoryReviewService reviews, CancellationToken token) =>
            Invoke(async () => Json((await reviews.FilesAsync(projectId, directory, token)).ToArray())));
        group.MapGet("/comments/file", (Guid projectId, string directory, string path, long? before, [FromServices] RepositoryReviewService reviews, CancellationToken token) =>
            Invoke(async () => Json(await reviews.FileAsync(projectId, directory, path, before, token))));
        group.MapGet("/comments", (Guid projectId, string directory, long? before, [FromServices] RepositoryReviewService reviews, CancellationToken token) =>
            Invoke(async () => Json(await reviews.ReadAsync(projectId, directory, before, token))));
        group.MapPost("/comments", (Guid projectId, [FromBody] AddRepositoryComment request, [FromServices] RepositoryReviewService reviews, CancellationToken token) =>
            Invoke(async () => Json(await reviews.AddAsync(projectId, request, token))));
        group.MapGet("/comments/{id:guid}", (Guid projectId, Guid id, [FromServices] RepositoryReviewService reviews, CancellationToken token) =>
            Invoke(async () => await reviews.DetailAsync(projectId, id, token) is { } detail ? Json(detail) : Results.NotFound()));
        group.MapGet("/comments/{id:guid}/replies", (Guid projectId, Guid id, long? before, [FromServices] RepositoryReviewService reviews, CancellationToken token) =>
            Invoke(async () => Json(await reviews.RepliesAsync(projectId, id, before, token))));
        group.MapPost("/comments/{id:guid}/decision", (Guid projectId, Guid id, [FromBody] DecideRepositoryComment request, [FromServices] RepositoryReviewService reviews, CancellationToken token) =>
            Invoke(async () => Json(await reviews.DecideAsync(projectId, id, request, token))));
        group.MapPost("/jobs", (Guid projectId, [FromBody] StartRepositoryReview request, [FromServices] RepositoryReviewService reviews, CancellationToken token) =>
            Invoke(async () => Json(await reviews.StartAsync(projectId, request, token))));
        group.MapGet("/jobs/receipts/{requestId:guid}", (Guid projectId, Guid requestId, [FromServices] RepositoryReviewService reviews, CancellationToken token) =>
            Invoke(async () => await reviews.ReceiptAsync(projectId, requestId, token) is { } receipt ? Json(receipt) : Results.NotFound()));
    }
    private static IResult Json<T>(T value) => Results.Json(value, ReviewJson.Options);
    private static async Task<IResult> Invoke(Func<Task<IResult>> action)
    {
        try { return await action(); }
        catch (KeyNotFoundException) { return Results.NotFound(); }
        catch (ArgumentException error) { return Results.BadRequest(new JsonObject { ["error"] = error.Message }); }
        catch (InvalidOperationException error) { return Results.Conflict(new JsonObject { ["error"] = error.Message }); }
        catch (Exception error) when (error is DbUpdateException or SqliteException or IOException or UnauthorizedAccessException)
        { return Results.Problem("Хранилище Diff недоступно. Данные/исходные RequestId сохранены; проверьте включение Diff и состояние миграции, затем повторите исходный запрос с тем же RequestId.", statusCode: 503); }
    }
}
