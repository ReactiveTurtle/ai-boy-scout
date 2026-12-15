using TodoGraph.Api.TaskSupplements;
using TodoGraph.Api.OpenCode;
using System.Text.Json;

namespace TodoGraph.Api.Endpoints;

public static class TaskSupplementEndpoints
{
    public static IEndpointRouteBuilder MapTaskSupplementEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/projects/{projectId:guid}/tasks/{taskId:guid}/supplements");
        group.MapGet("", (Guid projectId, Guid taskId, long? before, TaskSupplementService service, CancellationToken token) =>
            Execute(() => service.ReadAsync(projectId, taskId, before, token)));
        group.MapPost("", (Guid projectId, Guid taskId, HttpRequest request, TaskSupplementService service, CancellationToken token) =>
            Execute(async () =>
            {
                if (request.HasFormContentType)
                {
                    var (payload, images) = await InboxReplyImages.ReadAsync<SubmitTaskSupplement>(request, token);
                    return await service.SubmitAsync(projectId, taskId, payload, token, images);
                }
                var payloadOnly = await request.ReadFromJsonAsync<SubmitTaskSupplement>(token) ?? throw new ArgumentException("Не передано дополнение.");
                return await service.SubmitAsync(projectId, taskId, payloadOnly, token);
            }, true));
        group.MapGet("/{id:long}/images/{imageId:guid}", async (Guid projectId, Guid taskId, long id, Guid imageId,
            HttpResponse response, TaskSupplementService service, CancellationToken token) =>
        {
            var file = await service.ReadImageAsync(projectId, taskId, id, imageId, token);
            response.Headers["X-Content-Type-Options"] = "nosniff";
            response.Headers.CacheControl = "no-store";
            return file is null ? Results.NotFound() : Results.File(file.Content, file.ContentType);
        });
        group.MapPost("/{id:long}/retry", (Guid projectId, Guid taskId, long id, TaskSupplementService service, CancellationToken token) =>
            Execute(async () => { await service.RetryAsync(projectId, taskId, id, token); return new { queued = true }; }, true));
        return endpoints;
    }

    private static async Task<IResult> Execute<T>(Func<Task<T>> action, bool accepted = false)
    {
        try { var value = await action(); return accepted ? Results.Accepted(value: value) : Results.Ok(value); }
        catch (KeyNotFoundException) { return Results.NotFound(); }
        catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
        catch (JsonException) { return Results.BadRequest(new { error = "Не удалось прочитать дополнение." }); }
        catch (InvalidOperationException error) { return Results.Conflict(new { error = error.Message }); }
    }
}
