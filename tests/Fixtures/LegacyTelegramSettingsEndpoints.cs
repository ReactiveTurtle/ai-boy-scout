using TodoGraph.Api.Telegram;

namespace TodoGraph.Api.Endpoints;

// Test-only adapter for historical inbox/transport scenarios. Not compiled into the host.

public sealed record ConnectTelegramRequest(string BotToken, string? AppUrl);

public static class TelegramSettingsEndpoints
{
    public static IEndpointRouteBuilder MapTelegramSettingsEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/settings/telegram", async (TelegramSettingsService service, HttpContext context, CancellationToken ct) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return Results.Ok(await service.GetAsync(ct));
        });
        endpoints.MapPut("/api/settings/telegram", async Task<IResult> (ConnectTelegramRequest request, TelegramSettingsService service, CancellationToken ct) =>
        {
            try { return Results.Ok(await service.ConnectAsync(request.BotToken ?? "", request.AppUrl, ct)); }
            catch (ArgumentException exception) { return Results.BadRequest(new { error = exception.Message }); }
            catch (TelegramConnectionException exception) { return Results.Problem(exception.Message, statusCode: 502); }
        });
        endpoints.MapDelete("/api/settings/telegram", async (TelegramSettingsService service, CancellationToken ct) =>
        {
            await service.DisconnectAsync(ct);
            return Results.NoContent();
        });
        endpoints.MapPost("/api/settings/telegram/test", async Task<IResult> (TelegramSettingsService service, CancellationToken ct) =>
        {
            try { await service.TestAsync(ct); return Results.NoContent(); }
            catch (ArgumentException exception) { return Results.BadRequest(new { error = exception.Message }); }
            catch (TelegramConnectionException exception) { return Results.Problem(exception.Message, statusCode: 502); }
        });
        return endpoints;
    }
}
