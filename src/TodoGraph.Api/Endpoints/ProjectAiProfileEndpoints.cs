using System.Net;
using ModuleContracts.Plugins;
using TodoGraph.Api.Projects;

namespace TodoGraph.Api.Endpoints;

public static class ProjectAiProfileEndpoints
{
    public static void MapProjectAiProfileEndpoints(this IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapGroup("/api/projects/{projectId:guid}/ai");
        group.AddEndpointFilter(async (context, next) =>
        {
            var http = context.HttpContext;
            http.Response.Headers.CacheControl = "no-store";
            if (http.Connection.RemoteIpAddress is not { } remote || !IPAddress.IsLoopback(remote) ||
                http.Request.Headers.TryGetValue("Origin", out var raw) && (!Uri.TryCreate(raw, UriKind.Absolute, out var origin) || !origin.IsLoopback ||
                    !origin.Authority.Equals(http.Request.Host.Value, StringComparison.OrdinalIgnoreCase))) return Results.StatusCode(403);
            try { return await next(context); }
            catch (KeyNotFoundException) { return Results.NotFound(); }
            catch (ArgumentException error) { return Results.BadRequest(new { error = error.Message }); }
            catch (InvalidOperationException error) { return Results.Conflict(new { error = error.Message }); }
            catch (HttpRequestException) { return Results.Problem("Каталог моделей недоступен. Выбор не потерян; повторите сохранение после восстановления OpenCode.", statusCode: 503); }
            catch (OperationCanceledException) when (!http.RequestAborted.IsCancellationRequested) { return Results.Problem("Каталог моделей не ответил. Повторите сохранение.", statusCode: 503); }
        });
        group.MapGet("/defaults", async (Guid projectId, IProjectAiDefaults profiles, CancellationToken token) => await profiles.ReadAsync(projectId, token));
        group.MapPut("/defaults", async (Guid projectId, WriteAiProfile request, ProjectAiProfiles profiles, CancellationToken token) => await profiles.WriteDefaultsAsync(projectId, request, token));
    }
}
