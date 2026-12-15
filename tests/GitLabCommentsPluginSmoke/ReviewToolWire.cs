using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

internal sealed partial class ReviewWire
{
    private readonly SemaphoreSlim toolStartup = new(1);
    private WebApplication? toolHost;
    public Uri ToolAddress { get; private set; } = new("http://fixture.invalid/");
    public Func<Chat, CancellationToken, Task>? BeforeAnswer;
    public bool ToolsUnavailable;
    public readonly ConcurrentDictionary<string, ToolSocket> Tools = new();
    public async Task EnsureToolsAsync(CancellationToken token)
    {
        await toolStartup.WaitAsync(token);
        try
        {
            if (toolHost is not null) return;
            var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Critical);
            var app = builder.Build(); app.UseWebSockets();
            app.Map("/api/experimental/client-mcp", async (HttpContext context) =>
            {
                if (ToolsUnavailable) { context.Response.StatusCode = 503; return; }
                if (context.Request.Headers.Authorization != "Basic fixture-review-wire") { context.Response.StatusCode = 401; return; }
                var name = context.Request.Query["name"].ToString(); using var socket = await context.WebSockets.AcceptWebSocketAsync();
                var bridge = new ToolSocket(socket);
                try
                {
                    await bridge.RequestAsync("initialize", new JsonObject { ["protocolVersion"] = "2025-11-25" }, context.RequestAborted);
                    bridge.Catalog = (await bridge.RequestAsync("tools/list", new JsonObject(), context.RequestAborted))["tools"]!.AsArray();
                    Tools[name] = bridge;
                    await Task.Delay(Timeout.Infinite, context.RequestAborted);
                }
                catch (Exception error) when (error is OperationCanceledException or WebSocketException or IOException) { }
                finally { Tools.TryRemove(name, out _); }
            });
            await app.StartAsync(token); ToolAddress = new Uri(app.Urls.Single() + "/"); toolHost = app;
        }
        finally { toolStartup.Release(); }
    }
    public async Task<JsonObject> ToolAsync(Chat chat, JsonObject args, CancellationToken token, string? caller = null, string name = "repository")
    {
        var nativeId = chat.Info["id"]!.GetValue<string>(); var inputId = "msg_gitlab_review_" + Guid.Parse(JsonNode.Parse(chat.Context!)!["requestId"]!.GetValue<string>()).ToString("N");
        var server = "tg_read_" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(nativeId + "\0" + inputId)))[..24].ToLowerInvariant();
        for (var attempt = 0; attempt < 100 && !Tools.ContainsKey(server); attempt++) await Task.Delay(10, token);
        var bridge = Tools[server];
        return await bridge.RequestAsync("tools/call", new JsonObject { ["name"] = name, ["arguments"] = args.DeepClone(), ["_meta"] = new JsonObject { ["ai.opencode/sessionID"] = caller ?? nativeId } }, token);
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing && toolHost is not null) { toolHost.StopAsync().GetAwaiter().GetResult(); toolHost.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
        base.Dispose(disposing);
    }
    public sealed class ToolSocket(WebSocket socket)
    {
        private readonly SemaphoreSlim gate = new(1); private int id;
        public JsonArray? Catalog;
        public async Task<JsonObject> RequestAsync(string method, JsonObject parameters, CancellationToken token)
        {
            await gate.WaitAsync(token);
            try
            {
                var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = ++id, ["method"] = method, ["params"] = parameters };
                await socket.SendAsync(Encoding.UTF8.GetBytes(request.ToJsonString()), WebSocketMessageType.Text, true, token);
                using var message = new MemoryStream(); var buffer = new byte[16384]; WebSocketReceiveResult frame;
                do { frame = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), token); if (frame.MessageType == WebSocketMessageType.Close) throw new IOException("Bridge closed"); message.Write(buffer, 0, frame.Count); } while (!frame.EndOfMessage);
                var response = JsonNode.Parse(message.ToArray())!;
                if (response["id"]!.GetValue<int>() != id || response["error"] is not null) throw new Exception(response.ToJsonString());
                return response["result"]!.AsObject();
            }
            finally { gate.Release(); }
        }
    }
}
