using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;

namespace TodoGraph.Api.Vk;

public sealed class VkConnectionException(string message) : Exception(message)
{
    public bool MessageUnavailable { get; init; }
}

public sealed record VkButton(string Text, string Data);
public sealed record VkKeyboard(VkButton[][] Rows);

public sealed class VkBotClient(HttpClient http)
{
    public Task<JsonElement> GetGroupAsync(string token, long groupId, CancellationToken ct) =>
        CallAsync(token, "groups.getById", new() { ["group_ids"] = Number(groupId) }, ct);

    public Task<JsonElement> GetLongPollServerAsync(string token, long groupId, CancellationToken ct) =>
        CallAsync(token, "groups.getLongPollServer", new() { ["group_id"] = Number(groupId) }, ct);

    public async Task<JsonElement> PollAsync(JsonElement server, string ts, CancellationToken ct)
    {
        // Only follow HTTPS VK endpoints; never send a Long Poll key to a supplied arbitrary host.
        if (!Uri.TryCreate(server.GetProperty("server").GetString(), UriKind.Absolute, out var uri) ||
            uri.Scheme != "https" || !(uri.Host.EndsWith(".vk.com", StringComparison.OrdinalIgnoreCase) ||
            uri.Host.EndsWith(".vk.ru", StringComparison.OrdinalIgnoreCase)) || !string.IsNullOrEmpty(uri.UserInfo))
            throw new VkConnectionException("VK вернул недопустимый адрес Long Poll.");
        var url = $"{uri.GetLeftPart(UriPartial.Path)}?act=a_check&key={Uri.EscapeDataString(server.GetProperty("key").GetString()!)}&ts={Uri.EscapeDataString(ts)}&wait=1";
        try
        {
            using var response = await http.GetAsync(url, ct);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return json.RootElement.Clone();
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException || exception is OperationCanceledException && !ct.IsCancellationRequested)
        { throw new VkConnectionException("Не удалось получить события VK. Проверка будет повторена."); }
    }

    public async Task<long> SendAsync(string token, long peerId, string text, VkKeyboard keyboard, string deliveryKey, CancellationToken ct)
    {
        // VK deduplicates retries with the same random_id. Derive it from a durable prompt identity.
        var hash = SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(deliveryKey));
        var randomId = BitConverter.ToInt32(hash, 0) & int.MaxValue;
        var result = await CallAsync(token, "messages.send", new()
        {
            ["peer_ids"] = Number(peerId), ["message"] = text, ["random_id"] = Number(Math.Max(1, randomId)),
            ["keyboard"] = KeyboardJson(keyboard), ["dont_parse_links"] = "1",
        }, ct);
        var sent = result.EnumerateArray().Single();
        if (sent.TryGetProperty("error", out _)) throw new VkConnectionException("VK не доставил сообщение. Разрешите сообщения сообщества и повторите проверку.");
        return sent.GetProperty("conversation_message_id").GetInt64();
    }

    public Task<JsonElement> EditAsync(string token, long peerId, long messageId, string text, VkKeyboard keyboard, CancellationToken ct) =>
        CallAsync(token, "messages.edit", new()
        {
            ["peer_id"] = Number(peerId), ["cmid"] = Number(messageId), ["message"] = text,
            ["keyboard"] = KeyboardJson(keyboard), ["dont_parse_links"] = "1",
        }, ct);

    private static string KeyboardJson(VkKeyboard keyboard) => keyboard.Rows.Length == 0
        ? "{\"buttons\":[]}"
        : JsonSerializer.Serialize(new
    {
        inline = true,
        buttons = keyboard.Rows.Select(row => row.Select(button => new
        {
            action = new { type = "text", label = button.Text, payload = JsonSerializer.Serialize(new { command = button.Data }) },
            color = "secondary",
        })),
    });

    private static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

    private async Task<JsonElement> CallAsync(string token, string method, Dictionary<string, string> values, CancellationToken ct)
    {
        values["access_token"] = token;
        values["v"] = "5.199";
        try
        {
            using var response = await http.PostAsync($"https://api.vk.com/method/{method}", new FormUrlEncodedContent(values), ct);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            if (response.IsSuccessStatusCode && json.RootElement.TryGetProperty("response", out var result)) return result.Clone();
            var code = json.RootElement.TryGetProperty("error", out var error) && error.TryGetProperty("error_code", out var value) ? value.GetInt32() : 0;
            // Raw errors and request URIs may contain credentials. Never expose them.
            var explanation = code switch
            {
                5 or 27 or 28 => "VK отклонил токен. Используйте ключ доступа нужного сообщества.",
                7 or 15 or 100 => "Проверьте ID сообщества, права токена на сообщения, включённые сообщения и Bots Long Poll с событием message_new.",
                6 or 9 or 29 => "VK ограничил частоту запросов. Отправка будет повторена позже.",
                901 => "Разрешите сообщения от сообщества в личном диалоге VK.",
                _ => $"VK не выполнил запрос {method}. Проверьте подключение и настройки сообщества.",
            };
            throw new VkConnectionException($"{explanation} [Метод: {method}; код VK: {code}; HTTP: {(int)response.StatusCode}.]")
            { MessageUnavailable = method == "messages.edit" && code is 909 or 920 };
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException || exception is OperationCanceledException && !ct.IsCancellationRequested)
        { throw new VkConnectionException($"Не удалось связаться с VK при вызове {method}. Проверьте подключение к сети."); }
    }
}
