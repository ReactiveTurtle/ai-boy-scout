using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using ModuleContracts.Sessions.Transport;

namespace SessionManagement.OpenCode;

// Native OpenCode adapter owned by SessionManagement, including authenticated discovery.
public sealed class NativeSessionBackend : ISessionBackend
{
    public async Task<JsonObject> CreateAsync(JsonObject payload, CancellationToken token)
    {
        using var connection = await ConnectAsync(token);
        if (payload["id"] is not null)
        {
            var specification = await connection.Client.GetFromJsonAsync<JsonObject>("openapi.json", token);
            if (specification?["paths"]?["/api/session"]?["post"]?["requestBody"]?["content"]?["application/json"]?["schema"]?["properties"]?["id"] is null)
                throw new InvalidOperationException("Текущий OpenCode не подтверждает caller-supplied session ID. Требуется поддерживаемая версия; создание под новым случайным ID запрещено.");
        }
        using var response = await connection.Client.PostAsJsonAsync("api/session", payload, token);
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonObject>(token))!["data"]!.DeepClone().AsObject();
    }

    public async Task<JsonObject?> ReadAsync(string nativeSessionId, CancellationToken token)
    {
        var result = await GetAsync("api/session/" + Uri.EscapeDataString(nativeSessionId), token);
        return result?["data"]!.DeepClone().AsObject();
    }

    public Task<JsonObject?> ReadMessagesAsync(string nativeSessionId, int limit, string? cursor, CancellationToken token) =>
        GetAsync("api/session/" + Uri.EscapeDataString(nativeSessionId) + "/message?limit=" + limit +
            (cursor is null ? "&order=asc" : "&cursor=" + Uri.EscapeDataString(cursor)), token);

    private static async Task<JsonObject?> GetAsync(string path, CancellationToken token)
    {
        using var connection = await ConnectAsync(token);
        using var response = await connection.Client.GetAsync(path, token);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonObject>(token);
    }

    private static async Task<OpenCodeSharedServiceConnection> ConnectAsync(CancellationToken token)
    {
        try { return await OpenCodeSharedServiceConnection.ConnectAsync(OpenCodeSharedServiceConnection.RegistrationPath, token); }
        catch (InvalidOperationException error) { throw new HttpRequestException("OpenCode shared service is unavailable.", error); }
    }
}
