using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using ModuleContracts.Sessions;
using ModuleContracts.Sessions.Transport;

namespace SessionManagement;

/// <summary>Session-owned adapter for the existing client-MCP protocol. No provider access in plugins.</summary>
internal sealed class ReadOnlyChatToolBridge : IAsyncDisposable
{
    private readonly ClientWebSocket socket = new();
    private readonly CancellationTokenSource lifetime;
    private readonly TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly IRegisteredChatConnection native;
    private readonly IReadOnlyList<ReadOnlyChatTool> tools;
    private readonly Func<Task> guard;
    private Task listener = Task.CompletedTask;
    private bool initialized;
    private int calls;
    public string Name { get; }
    public void DemandConnected()
    {
        if (listener.IsCompleted) throw new ReadOnlyChatToolsUnavailableException("Инструменты исследования отключены. Восстановите службу с поддержкой client-MCP и проверьте исходную сессию; новый input не нужен.");
    }
    public static string NameFor(string nativeId, string inputId) => "tg_read_" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(nativeId + "\0" + inputId)))[..24].ToLowerInvariant();
    public ReadOnlyChatToolBridge(IRegisteredChatConnection native, ReadOnlyChatRunRequest request, Func<Task> guard, CancellationToken token)
    {
        this.native = native; this.guard = guard; tools = request.Tools.ToArray();
        Name = NameFor(native.NativeSessionId, request.InputId); lifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
    }
    public async Task ConnectAsync(string directory, CancellationToken token)
    {
        using var startup = CancellationTokenSource.CreateLinkedTokenSource(token); startup.CancelAfter(TimeSpan.FromSeconds(20));
        if (native.Client.DefaultRequestHeaders.Authorization is { } auth) socket.Options.SetRequestHeader("Authorization", auth.ToString());
        socket.Options.Proxy = null;
        var uri = new UriBuilder(new Uri(native.Client.BaseAddress!, "api/experimental/client-mcp"))
        { Scheme = native.Client.BaseAddress!.Scheme == "https" ? "wss" : "ws", Query = "name=" + Name + "&location[directory]=" + Uri.EscapeDataString(directory) };
        await socket.ConnectAsync(uri.Uri, startup.Token); listener = ListenAsync(); await ready.Task.WaitAsync(startup.Token);
    }
    private JsonObject Catalog() => new() { ["tools"] = new JsonArray(tools.Select(tool => (JsonNode)new JsonObject
    {
        ["name"] = tool.Name, ["description"] = tool.Description, ["inputSchema"] = tool.InputSchema.DeepClone(),
        ["annotations"] = new JsonObject { ["readOnlyHint"] = true, ["destructiveHint"] = false, ["openWorldHint"] = false }
    }).ToArray()) };
    private async Task<JsonObject> CallAsync(JsonNode? parameters)
    {
        try
        {
            if (parameters?["_meta"]?["ai.opencode/sessionID"]?.GetValue<string>() != native.NativeSessionId)
                throw new UnauthorizedAccessException("Инструмент адресован другой сессии или сессия не указана.");
            var tool = tools.SingleOrDefault(tool => tool.Name == parameters["name"]?.GetValue<string>())
                ?? throw new UnauthorizedAccessException("Инструмент не предоставлен этому исследованию.");
            if (Interlocked.Increment(ref calls) > 80) throw new InvalidOperationException("Лимит 80 чтений за подключение исчерпан. Сузьте вывод; не просите человека повторять доступные поиски.");
            var arguments = parameters["arguments"]?.AsObject() ?? throw new ArgumentException("Нужны аргументы.");
            await guard();
            var text = await tool.InvokeAsync(arguments, lifetime.Token);
            await guard();
            if (text.Length > 65536) throw new InvalidOperationException("Результат больше 64 КиБ; сузьте запрос. Неполный результат не выдан за полный.");
            return Result(text, false);
        }
        catch (Exception error) when (error is ArgumentException or UnauthorizedAccessException or InvalidOperationException or IOException or System.Text.Json.JsonException)
        { return Result(error.Message, true); }
        catch (OperationCanceledException) when (!lifetime.IsCancellationRequested)
        { return Result("Чтение превысило лимит времени. Сузьте запрос; неполный поиск не доказывает отсутствие кода.", true); }
    }
    private static JsonObject Result(string text, bool error) => new() { ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }), ["isError"] = error };
    private async Task ListenAsync()
    {
        var buffer = new byte[16384];
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                using var message = new MemoryStream(); WebSocketReceiveResult frame;
                do
                {
                    frame = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), lifetime.Token);
                    if (frame.MessageType == WebSocketMessageType.Close) return;
                    if (frame.MessageType != WebSocketMessageType.Text || message.Length + frame.Count > 65536) throw new InvalidDataException("Неверный read-only MCP frame.");
                    message.Write(buffer, 0, frame.Count);
                } while (!frame.EndOfMessage);
                var request = JsonNode.Parse(message.ToArray())!.AsObject();
                if (request["jsonrpc"]?.GetValue<string>() != "2.0") throw new InvalidDataException("Неверный MCP protocol.");
                if (request["id"] is null || request["method"] is null) continue;
                var method = request["method"]!.GetValue<string>();
                JsonNode? result = method switch
                {
                    "initialize" when !initialized => Initialize(request["params"]),
                    "tools/list" when initialized => Catalog(),
                    "tools/call" when ready.Task.IsCompletedSuccessfully => await CallAsync(request["params"]),
                    "ping" => new JsonObject(), _ => null
                };
                var response = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = request["id"]!.DeepClone() };
                if (result is null) response["error"] = new JsonObject { ["code"] = -32601, ["message"] = "Method not found" }; else response["result"] = result;
                await socket.SendAsync(Encoding.UTF8.GetBytes(response.ToJsonString()), WebSocketMessageType.Text, true, lifetime.Token);
                if (method == "tools/list" && result is not null) ready.TrySetResult();
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally { ready.TrySetException(new ReadOnlyChatGuardException("Инструменты исследования отключены. Проверьте исходную сессию; новый input не отправляется.")); socket.Abort(); }
    }
    private JsonObject Initialize(JsonNode? args)
    {
        if (args?["protocolVersion"]?.GetValue<string>() is not ("2024-11-05" or "2025-03-26" or "2025-06-18" or "2025-11-25")) throw new ArgumentException("Неподдерживаемый MCP protocol.");
        initialized = true;
        return new() { ["protocolVersion"] = args["protocolVersion"]!.DeepClone(), ["capabilities"] = new JsonObject { ["tools"] = new JsonObject() }, ["serverInfo"] = new JsonObject { ["name"] = Name, ["version"] = "1.0.0" } };
    }
    public async ValueTask DisposeAsync()
    {
        lifetime.Cancel(); socket.Abort();
        try { await listener; } catch (Exception error) when (error is OperationCanceledException or WebSocketException or IOException or System.Text.Json.JsonException or ArgumentException) { }
        socket.Dispose(); lifetime.Dispose();
    }
}
