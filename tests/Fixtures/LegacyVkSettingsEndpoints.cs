using TodoGraph.Api.Vk;

namespace TodoGraph.Api.Endpoints;

// Test-only adapter for historical inbox/transport scenarios. Not compiled into the host.

public sealed record ConnectVkRequest(long GroupId, string Token, string? AppUrl);

public static class VkSettingsEndpoints
{
    public static IEndpointRouteBuilder MapVkSettingsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/settings/vk", async (VkSettingsService service, HttpContext context, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await service.GetAsync(ct));
        });
        endpoints.MapPut("/api/settings/vk", async Task<IResult> (ConnectVkRequest request, VkSettingsService service, CancellationToken ct) =>
        {
            try { return Results.Ok(await service.ConnectAsync(request.GroupId, request.Token ?? "", request.AppUrl, ct)); }
            catch (ArgumentException exception) { return Results.BadRequest(new { error = exception.Message }); }
            catch (VkConnectionException exception) { return Results.Problem(exception.Message, statusCode: 502); }
        });
        endpoints.MapDelete("/api/settings/vk", async (VkSettingsService service, CancellationToken ct) =>
        {
            await service.DisconnectAsync(ct);
            return Results.NoContent();
        });
        endpoints.MapPost("/api/settings/vk/test", async Task<IResult> (VkSettingsService service, CancellationToken ct) =>
        {
            try { await service.TestAsync(ct); return Results.NoContent(); }
            catch (ArgumentException exception) { return Results.BadRequest(new { error = exception.Message }); }
            catch (VkConnectionException exception) { return Results.Problem(exception.Message, statusCode: 502); }
        });
        return endpoints;
    }
}
