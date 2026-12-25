using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using ModuleContracts.Sessions.Transport;

namespace SessionManagement.OpenCode;

public sealed class ExternalSessionBackend : IExternalSessionBackend
{
    private readonly ISessionTransport? transport;
    public ExternalSessionBackend() { }
    public ExternalSessionBackend(ISessionTransport transport) { this.transport = transport; }
    private readonly NativeSessionBackend sessions = new();
    public async Task<IExternalQueuedInputPlan> PrepareQueuedInputAsync(string sessionId, CancellationToken token)
    {
        INativeSessionConnection connection = transport is null ? await Connect(token) : await transport.ConnectAsync(token);
        try { return await NativeQueuedInputPlan.Prepare(connection, sessionId, token); }
        catch { connection.Dispose(); throw; }
    }
    public async Task<ModuleContracts.Sessions.ExternalContractProfileInspection> InspectWorkTurnContractAsync(CancellationToken token)
    {
        using INativeSessionConnection connection = transport is null ? await Connect(token) : await transport.ConnectAsync(token);
        return await NativeContractInspection.ReadAsync(connection.Client, connection.Version, token);
    }
    public async Task<IExternalContinuationPlan> PrepareContinuationAsync(string sessionId, CancellationToken token)
    {
        INativeSessionConnection connection = transport is null ? await Connect(token) : await transport.ConnectAsync(token);
        try { return await NativeContinuationPlan.Prepare(connection, sessionId, token); }
        catch { connection.Dispose(); throw; }
    }
    public Task<JsonObject?> ReadAsync(string sessionId, CancellationToken token) => sessions.ReadAsync(sessionId, token);
    public async Task<JsonObject?> ReadPendingIdentityAsync(string sessionId, CancellationToken token)
    {
        using INativeSessionConnection connection = transport is null ? await Connect(token) : await transport.ConnectAsync(token);
        var specification = await NativePendingFacts.Get(connection.Client, "openapi.json", token);
        if (!NativePendingFacts.FullIdentityContract(specification)) throw new System.Text.Json.JsonException("NativeIdentityContractNotSupported");
        var envelope = await NativePendingFacts.Get(connection.Client, Path(sessionId), token);
        if (envelope is null) return null;
        if (envelope.Count != 1 || envelope["data"] is not JsonObject identity || !NativePendingFacts.ValidIdentity(identity))
            throw new System.Text.Json.JsonException("NativeIdentityCoverageUnknown");
        return identity.DeepClone().AsObject();
    }
    public async Task<ExternalSessionPendingSources> PendingFactsAsync(string sessionId, CancellationToken token)
    {
        using INativeSessionConnection connection = transport is null ? await Connect(token) : await transport.ConnectAsync(token);
        return await NativePendingFacts.ReadAsync(connection.Client, sessionId, token, connection.Version);
    }
    public async Task<ExternalSessionWorkTurnSources> WorkTurnFactsAsync(string sessionId, CancellationToken token)
    {
        using INativeSessionConnection connection = transport is null ? await Connect(token) : await transport.ConnectAsync(token);
        return await NativeWorkTurnFacts.ReadAsync(connection.Client, sessionId, token, connection.Version);
    }
    public async Task<JsonObject> MessagesAsync(string sessionId, string? cursor, CancellationToken token)
    {
        using var connection = await Connect(token);
        return await Get(connection.Client, Path(sessionId) + "/message?limit=30" +
            (cursor is null ? "&order=desc" : "&cursor=" + Uri.EscapeDataString(cursor)), token)
            ?? throw new KeyNotFoundException("Сессия удалена из OpenCode. Привязка сохранена; новая сессия не создавалась.");
    }
    public async Task<bool> AdmittedAsync(string sessionId, string messageId, string text, CancellationToken token)
    {
        using var connection = await Connect(token);
        var saved = await Get(connection.Client, Path(sessionId) + "/message/" + Uri.EscapeDataString(messageId), token);
        if (saved?["data"] is { } message)
        {
            Validate(message, messageId, text, false, sessionId); return true;
        }
        var inbox = await Get(connection.Client, Path(sessionId) + "/inbox", token) ?? throw new KeyNotFoundException("Сессия не найдена.");
        var pending = inbox["data"]!.AsArray().SingleOrDefault(item => item?["id"]?.GetValue<string>() == messageId);
        if (pending is null) return false;
        Validate(pending, messageId, text, true, sessionId); return true;
    }
    public async Task SendAsync(string sessionId, string messageId, string text, CancellationToken token)
    {
        using var connection = await Connect(token);
        // Verify the actual installed API, not only online docs, before any prompt side effect.
        var specification = await connection.Client.GetFromJsonAsync<JsonObject>("openapi.json", token);
        var properties = specification?["paths"]?["/api/session/{sessionID}/prompt"]?["post"]?["requestBody"]?["content"]?["application/json"]?["schema"]?["properties"];
        if (properties?["id"] is null || properties["resume"] is null || properties["delivery"] is null)
            throw new InvalidOperationException("OpenCode не подтверждает prompt с устойчивым ID. Обновите совместимый OpenCode; новая отправка без защиты от дубля запрещена.");
        using var response = await connection.Client.PostAsJsonAsync(Path(sessionId) + "/prompt", new { id = messageId, text, delivery = "queue", resume = true }, token);
        if (response.StatusCode == HttpStatusCode.Conflict && await AdmittedAsync(sessionId, messageId, text, token)) return;
        response.EnsureSuccessStatusCode();
        var admitted = (await response.Content.ReadFromJsonAsync<JsonObject>(token))?["data"] ?? throw new IOException("Нет квитанции OpenCode.");
        Validate(admitted, messageId, text, true, sessionId);
    }
    private static void Validate(JsonNode value, string id, string text, bool inbox, string sessionId)
    {
        var payload = inbox ? value["payload"] : value;
        if (value["id"]?.GetValue<string>() != id || value["type"]?.GetValue<string>() != "user" ||
            inbox && value["sessionID"]?.GetValue<string>() != sessionId || payload?["text"]?.GetValue<string>() != text ||
            new[] { "files", "agents", "skills" }.Any(key => payload?[key] is JsonArray { Count: > 0 }))
            throw new InvalidOperationException("Native ID относится к другому вводу. Повтор заблокирован; исходный запрос сохранён.");
    }
    private static string Path(string id) => "api/session/" + Uri.EscapeDataString(id);
    private static async Task<JsonObject?> Get(HttpClient client, string path, CancellationToken token)
    {
        using var response = await client.GetAsync(path, token);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode(); return await response.Content.ReadFromJsonAsync<JsonObject>(token);
    }
    private static async Task<OpenCodeSharedServiceConnection> Connect(CancellationToken token)
    {
        try { return await OpenCodeSharedServiceConnection.ConnectAsync(OpenCodeSharedServiceConnection.RegistrationPath, token); }
        catch (InvalidOperationException error) { throw new HttpRequestException("OpenCode недоступен. Восстановите штатный shared service и повторите проверку.", error); }
    }
}
