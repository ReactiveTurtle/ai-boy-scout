using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using ModuleContracts.Inbox;

internal sealed class RecoveryInboxFixture : IAsyncDisposable
{
    private readonly WebApplication app;
    internal readonly ConcurrentDictionary<string, (PublishChoiceRequest Draft, InboxChoiceRequest Item)> Items = new();
    internal bool LosePublish, LoseReply;
    private long sequence;
    internal RecoveryInboxFixture()
    {
        var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
        app = builder.Build();
        app.MapPost("/v1/requests", (PublishChoiceRequest request) =>
        {
            var saved = Items.GetOrAdd(request.ExternalId, _ => (request, new(Interlocked.Increment(ref sequence), request.ExternalId, "pending", null)));
            if (System.Text.Json.JsonSerializer.Serialize(saved.Draft) != System.Text.Json.JsonSerializer.Serialize(request))
                return Results.Conflict("Addressed draft changed; fixture forbids silent replacement.");
            if (LosePublish) { LosePublish = false; return Results.StatusCode(503); }
            return Results.Json(saved.Item);
        });
        app.MapPost("/v1/requests/{id:long}/reply", async (long id, HttpContext http) =>
        {
            using var input = await System.Text.Json.JsonDocument.ParseAsync(http.Request.Body);
            var saved = Items.Single(item => item.Value.Item.Id == id); var option = input.RootElement.GetProperty("optionId").GetString()!;
            if (!saved.Value.Draft.Options.Any(value => value.Id == option) || saved.Value.Item.Reply is { } old && old.OptionId != option) return Results.Conflict();
            var reply = saved.Value.Item with { Status = "answered", Reply = new(option, null, "fixture-ui") };
            Items[saved.Key] = (saved.Value.Draft, reply);
            if (LoseReply) { LoseReply = false; return Results.StatusCode(503); }
            return Results.Json(reply);
        });
        app.MapPost("/v1/requests/{id:long}/resolve", async (long id, HttpContext http) =>
        {
            using var input = await System.Text.Json.JsonDocument.ParseAsync(http.Request.Body);
            var saved = Items.Single(item => item.Value.Item.Id == id); var option = input.RootElement.GetProperty("optionId").GetString()!;
            if (saved.Value.Item.Reply?.OptionId != option) return Results.Conflict();
            var reply = saved.Value.Item with { Status = input.RootElement.GetProperty("outcome").GetString() == "rejected" ? "rejected" : "applied" };
            Items[saved.Key] = (saved.Value.Draft, reply); return Results.Json(reply);
        });
    }
    internal Task StartAsync(CancellationToken token) => app.StartAsync(token);
    internal HttpClient Client() => new() { BaseAddress = new(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(5) };
    internal void TelegramReply(long id, string option)
    {
        var saved = Items.Single(item => item.Value.Item.Id == id);
        Items[saved.Key] = (saved.Value.Draft, saved.Value.Item with { Status = "answered", Reply = new(option, null, "fixture-telegram") });
    }
    public async ValueTask DisposeAsync() { await app.StopAsync(); await app.DisposeAsync(); }
}
