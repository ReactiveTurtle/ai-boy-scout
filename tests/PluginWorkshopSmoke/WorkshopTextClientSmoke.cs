using System.Net;
using System.Text.Json.Nodes;
using Inbox;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using ModuleContracts.Inbox;

internal static class WorkshopTextClientSmoke
{
    public static async Task RunAsync()
    {
        var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
        await using var app = builder.Build(); var replies = 0;
        var source = new InboxTextRequest(71, "workshop-check-owned", "pending", null);
        app.Use(async (context, next) => { if (context.Request.Headers.Authorization != "Bearer owned-fixture" || context.Request.Headers.ContainsKey("Origin")) { context.Response.StatusCode = 403; return; } await next(); });
        app.MapGet("/v1/text-requests/{id:long}", (long id) => id == source.Id ? Results.Json(source) : Results.NotFound());
        app.MapPost("/v1/text-requests/{id:long}/reply", (long id, JsonObject body) =>
        {
            replies++;
            if (id != source.Id || body.Count != 1 || body["text"]?.GetValue<string>() != "Продолжить") return Results.Conflict();
            source = source with { Status = "answered", Reply = new("Продолжить", "consumerApi") }; return Results.Json(source);
        });
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30)); var token = deadline.Token; await app.StartAsync(token);
        var adapter = new AInboxTextRequests(() => { var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) }; http.DefaultRequestHeaders.Authorization = new("Bearer", "owned-fixture"); return http; });
        var pending = await adapter.GetAsync(71, token); Check(pending?.ExternalId == source.ExternalId && pending.Status == "pending", "GET reads the exact addressed request");
        Check(await adapter.GetAsync(99, token) is null, "404 does not fabricate a request");
        var reply = await adapter.ReplyAsync(71, "Продолжить", token); Check(reply.Status == "answered" && reply.Reply?.Channel == "consumerApi" && replies == 1, "POST sends text only, not caller-selected channel/outcome");
        Check((await adapter.GetAsync(71, token))?.Reply?.Text == "Продолжить", "Read-back sees the saved response");
        try { await adapter.ReplyAsync(71, "Отмена", token); throw new Exception("Conflict was ignored"); }
        catch (HttpRequestException error) when (error.StatusCode == HttpStatusCode.Conflict) { }
        Check(replies == 2, "Conflicting response never retries automatically");
        await app.StopAsync(token); Console.WriteLine("PASS AInbox text client: exact HTTP GET/reply, consumer-owned channel, not-found/conflict, no automatic retry or production request.");
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
