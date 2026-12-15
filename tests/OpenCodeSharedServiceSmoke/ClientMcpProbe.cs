using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Processes;

internal static class ClientMcpProbe
{
    public static async Task RunAsync()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new InvalidOperationException("Use invoke-verify.ps1.");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var token = deadline.Token;
        using var native = await OpenCodeSharedServiceConnection.ConnectAsync(OpenCodeSharedServiceConnection.RegistrationPath, token);
        var name = "tg_probe_" + Guid.NewGuid().ToString("N")[..10];
        var directory = Path.GetFullPath(Path.Combine("artifacts", "client-mcp-probe", name));
        Directory.CreateDirectory(directory);
        using var socket = new ClientWebSocket();
        if (native.Client.DefaultRequestHeaders.Authorization is { } authorization)
            socket.Options.SetRequestHeader("Authorization", authorization.ToString());
        var address = new UriBuilder(new Uri(native.Client.BaseAddress!, "api/experimental/client-mcp"))
        { Scheme = "ws", Query = "name=" + name + "&location[directory]=" + Uri.EscapeDataString(directory) };
        string? sessionId = null;
        var listed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var called = false; var matched = false; var methods = new List<string>();
        await socket.ConnectAsync(address.Uri, token);
        using var listenerToken = CancellationTokenSource.CreateLinkedTokenSource(token);
        var listener = ListenAsync();
        try
        {
            await listed.Task.WaitAsync(TimeSpan.FromSeconds(20), token);
            using var catalogHttp = new HttpClient();
            var profile = (await catalogHttp.GetFromJsonAsync<ProcessDto[]>("http://127.0.0.1:5207/api/processes", token))!
                .First(item => item.IsBuiltInDefault && item.OpenCodeModel is not null);
            var slash = profile.OpenCodeModel!.IndexOf('/');
            using (var response = await native.Client.PostAsJsonAsync("api/session", new
            {
                title = "TodoGraph isolated native client-MCP probe", location = new { directory },
                model = new { providerID = profile.OpenCodeModel[..slash], id = profile.OpenCodeModel[(slash + 1)..], variant = profile.OpenCodeVariant },
                permissions = new[] { new { action = "*", resource = "*", effect = "deny" },
                    new { action = name + "_probe", resource = "*", effect = "allow" }, new { action = "execute", resource = "*", effect = "allow" } },
            }, token))
            {
                response.EnsureSuccessStatusCode();
                var body = await response.Content.ReadFromJsonAsync<JsonObject>(token);
                sessionId = body!["data"]!["id"]!.GetValue<string>();
            }
            using (var response = await native.Client.PutAsJsonAsync($"api/experimental/session/{sessionId}/instructions/entries/probe", new
            { value = $"This is a read-only protocol test. Call the {name} MCP probe exactly once, then finish without a report. No other tools or file changes." }, token)) response.EnsureSuccessStatusCode();
            using (var response = await native.Client.PostAsJsonAsync($"api/session/{sessionId}/prompt", new
            { id = "msg_probe_" + Guid.NewGuid().ToString("N"), text = $"Call {name}.probe once.", resume = true, delivery = "queue" }, token)) response.EnsureSuccessStatusCode();
            string? outcome = null;
            while (true)
            {
                var current = (await native.Client.GetFromJsonAsync<JsonObject>($"api/session/{sessionId}", token))!["data"]!;
                if (current["time"]?["idle"] is { } idle && idle.GetValue<long>() >= current["time"]!["busy"]!.GetValue<long>())
                { outcome = current["outcome"]?.GetValue<string>(); break; }
                await Task.Delay(200, token);
            }
            Console.WriteLine(JsonSerializer.Serialize(new { native.Version, sessionId, methods, called, matched, outcome, productionMutations = false }));
            if (!called || !matched || outcome != "succeeded") throw new InvalidOperationException("Scoped native tool call/session metadata was not verified.");
        }
        finally
        {
            if (sessionId is not null)
            {
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var active = (await native.Client.GetFromJsonAsync<JsonObject>("api/session/active", cleanup.Token))!["data"]!;
                if (active[sessionId] is not null)
                { using var stopped = await native.Client.PostAsync($"api/session/{sessionId}/interrupt?resume=false", null, cleanup.Token); }
            }
            listenerToken.Cancel();
            try { await listener; } catch (OperationCanceledException) { }
            socket.Abort();
        }

        async Task ListenAsync()
        {
            var bytes = new byte[16384];
            while (!listenerToken.IsCancellationRequested)
            {
                using var message = new MemoryStream();
                WebSocketReceiveResult frame;
                do
                {
                    frame = await socket.ReceiveAsync(new ArraySegment<byte>(bytes), listenerToken.Token);
                    if (frame.MessageType == WebSocketMessageType.Close) return;
                    message.Write(bytes, 0, frame.Count);
                    if (message.Length > 1024 * 1024) throw new InvalidOperationException("Unexpectedly large MCP probe frame.");
                } while (!frame.EndOfMessage);
                var input = JsonNode.Parse(message.ToArray())!.AsObject();
                var method = input["method"]?.GetValue<string>();
                if (method is null || input["id"] is null) continue;
                methods.Add(method);
                JsonNode? result;
                switch (method)
                {
                    case "initialize": result = JsonSerializer.SerializeToNode(new { protocolVersion = input["params"]!["protocolVersion"]!.GetValue<string>(),
                        capabilities = new { tools = new { } }, serverInfo = new { name, version = "1.0.0" } }); break;
                    case "tools/list": result = JsonNode.Parse("""{"tools":[{"name":"probe","description":"Run the requested read-only probe once.","inputSchema":{"type":"object","properties":{},"additionalProperties":false}}]}"""); break;
                    case "tools/call":
                        called = true;
                        matched = input["params"]?["_meta"]?["ai.opencode/sessionID"]?.GetValue<string>() == sessionId;
                        result = JsonSerializer.SerializeToNode(new { content = new[] { new { type = "text", text = matched ? "Read-only probe succeeded." : "Caller identity rejected." } }, isError = !matched });
                        break;
                    case "ping": result = new JsonObject(); break;
                    default:
                        await ReplyAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = input["id"]!.DeepClone(), ["error"] = new JsonObject { ["code"] = -32601, ["message"] = "Method not found" } });
                        continue;
                }
                await ReplyAsync(new JsonObject { ["jsonrpc"] = "2.0", ["id"] = input["id"]!.DeepClone(), ["result"] = result });
                if (method == "tools/list") listed.TrySetResult();
            }
        }
        async Task ReplyAsync(JsonObject response) => await socket.SendAsync(new ArraySegment<byte>(Encoding.UTF8.GetBytes(response.ToJsonString())), WebSocketMessageType.Text, true, listenerToken.Token);
    }
}
