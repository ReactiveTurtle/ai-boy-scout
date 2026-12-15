using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using ModuleContracts.Sessions.Transport;
using TodoGraph.Api.Workshop;

// Owned WebSocket peer, not a second production session service/provider.
internal static class WorkshopMcpHostWaitSmoke
{
    public static async Task RunAsync(WorkshopFileTools tools, string key, Action release, CancellationToken token)
    {
        var builder = WebApplication.CreateSlimBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Warning);
        await using var app = builder.Build(); app.UseWebSockets();
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var close = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.MapGet("/api/experimental/client-mcp", async context =>
        {
            using var socket = await context.WebSockets.AcceptWebSocketAsync();
            try
            {
                int id = 0;
                async Task<JsonObject> Exchange(string method, JsonNode parameters)
                {
                    var request = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = ++id, ["method"] = method, ["params"] = parameters };
                    await socket.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(request.ToJsonString())), WebSocketMessageType.Text, true, token);
                    using var message = new MemoryStream(); var buffer = new byte[16384]; WebSocketReceiveResult frame;
                    do
                    {
                        frame = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), token).WaitAsync(TimeSpan.FromSeconds(2), token);
                        if (frame.MessageType != WebSocketMessageType.Text) throw new Exception("Unexpected controlled MCP frame");
                        message.Write(buffer, 0, frame.Count);
                    } while (!frame.EndOfMessage);
                    var response = JsonNode.Parse(message.ToArray())!.AsObject();
                    if (response["id"]!.GetValue<int>() != id || response["error"] is not null) throw new Exception("Unexpected controlled MCP reply: " + response);
                    return response["result"]!.AsObject();
                }
                await Exchange("initialize", new JsonObject { ["protocolVersion"] = "2025-11-25" });
                await Exchange("tools/list", new JsonObject());
                var result = await Exchange("tools/call", new JsonObject { ["name"] = "plugin_verify", ["arguments"] = new JsonObject { ["requestId"] = Guid.NewGuid().ToString(), ["key"] = key }, ["_meta"] = new JsonObject { ["ai.opencode/sessionID"] = "ses_host_wait_fixture" } });
                if (result["isError"]!.GetValue<bool>() || JsonNode.Parse(result["content"]![0]!["text"]!.GetValue<string>())!["state"]!.GetValue<string>() != "Pending") throw new Exception("Wire MCP did not return Pending");
                await Exchange("ping", new JsonObject());
                var waiting = tools.WaitForVerificationAsync(token);
                if (waiting.IsCompleted) throw new Exception("Wire fixture runner was not held independently of the MCP reply/ping");
                release(); if ((await waiting)?.CanContinue != true) throw new Exception("Wire fixture did not finish its host-owned work");
                done.TrySetResult(); await close.Task.WaitAsync(token);
            }
            catch (Exception error) { done.TrySetException(error); }
        });
        await app.StartAsync(token);
        using var native = new Connection(new Uri(app.Urls.Single()));
        try
        {
            await using var bridge = await WorkshopClientMcp.ConnectAsync(native, Guid.NewGuid(), Path.GetFullPath("."), tools, token);
            await done.Task.WaitAsync(token);
        }
        finally { close.TrySetResult(); await app.StopAsync(token); }
    }
    private sealed class Connection(Uri address) : IRegisteredChatConnection
    {
        public HttpClient Client { get; } = new() { BaseAddress = address };
        public Guid ChatId { get; } = Guid.NewGuid();
        public string NativeSessionId => "ses_host_wait_fixture";
        public string Version => "owned-wire-fixture";
        public int ProcessId => Environment.ProcessId;
        public void Dispose() => Client.Dispose();
    }
}
