using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Api.StageAutomation;

namespace TodoGraph.Api.Endpoints;

public static class StageAutomationEndpoints
{
    public static IEndpointRouteBuilder MapStageAutomationEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/projects/{projectId:guid}");
        group.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            if (http.Connection.RemoteIpAddress is not { } remote || !IPAddress.IsLoopback(remote)) return Results.StatusCode(403);
            if (http.Request.Headers.TryGetValue("Origin", out var value) &&
                (!Uri.TryCreate(value.ToString(), UriKind.Absolute, out var origin) || origin.GetLeftPart(UriPartial.Authority) != $"{http.Request.Scheme}://{http.Request.Host}")) return Results.StatusCode(403);
            if (http.Request.Headers["Sec-Fetch-Site"] == "cross-site") return Results.StatusCode(403);
            http.Response.Headers.CacheControl = "no-store";
            try { return await next(context); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
            catch (JsonException) { return Results.BadRequest(new { error = "Неверная настройка скриптов." }); }
            catch (InvalidOperationException error) { return Results.Conflict(new { error = error.Message }); }
            catch (DbUpdateException) { return Results.Conflict(new { error = "Настройка изменилась одновременно. Перечитайте её перед сохранением." }); }
        });
        group.MapGet("/stage-automation", async (Guid projectId, StageAutomationStore store, CancellationToken token) =>
            await store.ReadAsync(projectId, token));
        group.MapPut("/stage-automation", async (Guid projectId, SaveStageAutomation request, StageAutomationStore store, CancellationToken token) =>
            await store.SaveAsync(projectId, request, token));
        group.MapGet("/tasks/{taskId:guid}/stage-automation", async (Guid projectId, Guid taskId, StageAutomationStore store, CancellationToken token) =>
            await store.HistoryAsync(projectId, taskId, token));
        group.MapGet("/workspaces/{taskId:guid}/stage-automation", async (Guid projectId, Guid taskId, StageAutomationStore store, CancellationToken token) =>
            await store.HistoryAsync(projectId, taskId, token));
        return endpoints;
    }
}
