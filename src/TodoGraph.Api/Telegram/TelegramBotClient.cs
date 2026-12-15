using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace TodoGraph.Api.Telegram;

public sealed class TelegramConnectionException(string message) : Exception(message)
{
    public bool MessageUnavailable { get; init; }
    internal HttpStatusCode StatusCode { get; init; }
}

public sealed class TelegramBotClient(HttpClient http)
{
    public Task<JsonElement> GetMeAsync(string token, CancellationToken cancellationToken) =>
        CallAsync(token, "getMe", new { }, cancellationToken);

    public Task<JsonElement> GetUpdatesAsync(string token, long? offset, CancellationToken cancellationToken) =>
        CallAsync(token, "getUpdates", new { offset = offset ?? -1, timeout = 0, limit = 100, allowed_updates = new[] { "message", "callback_query" } }, cancellationToken);

    public Task<JsonElement> SendAsync(string token, long chatId, string text, CancellationToken cancellationToken, TelegramKeyboard? keyboard = null)
    {
        // Telegram rejects an explicitly null reply_markup. Messages without buttons must omit the parameter.
        var body = new Dictionary<string, object>
        {
            ["chat_id"] = chatId, ["text"] = text, ["link_preview_options"] = new { is_disabled = true },
        };
        if (keyboard is { Rows.Length: > 0 }) body["reply_markup"] = keyboard;
        return CallAsync(token, "sendMessage", body, cancellationToken);
    }

    public Task<JsonElement> EditKeyboardAsync(string token, long chatId, long messageId, TelegramKeyboard keyboard, CancellationToken ct) =>
        CallAsync(token, "editMessageReplyMarkup", new { chat_id = chatId, message_id = messageId, reply_markup = keyboard }, ct);

    public Task<JsonElement> EditMessageAsync(string token, long chatId, long messageId, string text, TelegramKeyboard keyboard, CancellationToken ct) =>
        CallAsync(token, "editMessageText", new { chat_id = chatId, message_id = messageId, text, reply_markup = keyboard, link_preview_options = new { is_disabled = true } }, ct);

    public Task<JsonElement> AnswerCallbackAsync(string token, string callbackId, string text, CancellationToken ct) =>
        CallAsync(token, "answerCallbackQuery", new { callback_query_id = callbackId, text }, ct);

    internal async Task SendImageAsync(string token, long chatId, string label, byte[] bytes, string mime, CancellationToken ct)
    {
        // WebP and PNG/JPEG that exceed Telegram's photo dimension limits can still be sent as documents.
        if (mime is "image/png" or "image/jpeg")
        {
            try { await UploadAsync("sendPhoto", "photo"); return; }
            catch (TelegramConnectionException error) when (error.StatusCode == HttpStatusCode.BadRequest) { }
        }
        await UploadAsync("sendDocument", "document");

        async Task UploadAsync(string method, string field)
        {
            using var form = new MultipartFormDataContent();
            form.Add(new StringContent(chatId.ToString(CultureInfo.InvariantCulture)), "chat_id");
            form.Add(new StringContent(label), "caption");
            var file = new ByteArrayContent(bytes);
            file.Headers.ContentType = new MediaTypeHeaderValue(mime);
            var extension = mime == "image/png" ? "png" : mime == "image/jpeg" ? "jpg" : "webp";
            form.Add(file, field, $"screenshot.{extension}");
            await SendRequestAsync(token, method, form, ct);
        }
    }

    private async Task<JsonElement> CallAsync(string token, string method, object body, CancellationToken cancellationToken)
    {
        using var content = JsonContent.Create(body);
        return await SendRequestAsync(token, method, content, cancellationToken);
    }

    private async Task<JsonElement> SendRequestAsync(string token, string method, HttpContent body, CancellationToken cancellationToken)
    {
        try
        {
            using var response = await http.PostAsync($"https://api.telegram.org/bot{token}/{method}", body, cancellationToken);
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            var root = document.RootElement;
            if (response.IsSuccessStatusCode && root.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True)
                return root.GetProperty("result").Clone();

            var errorDescription = root.TryGetProperty("description", out var description) ? description.GetString() ?? "" : "";
            // Re-applying an acknowledged keyboard after a crash is idempotent.
            if (method is "editMessageReplyMarkup" or "editMessageText" && response.StatusCode == System.Net.HttpStatusCode.BadRequest &&
                errorDescription.Contains("message is not modified", StringComparison.OrdinalIgnoreCase))
                return JsonSerializer.SerializeToElement(true);

            // Do not surface Telegram's raw response or request URI: they may contain the bot token.
            throw new TelegramConnectionException((int)response.StatusCode switch
            {
                401 or 404 => "Telegram отклонил токен бота. Проверьте токен от @BotFather.",
                403 => "Бот заблокирован получателем. Разблокируйте его в Telegram.",
                409 => "Этот бот уже используется другим получателем обновлений или webhook. Отключите его перед подключением к TodoGraph.",
                429 => "Telegram ограничил частоту запросов. Отправка будет повторена позже.",
                _ => $"Telegram не выполнил запрос {method} (HTTP {(int)response.StatusCode}). Проверьте подключение и настройки бота.",
            })
            {
                StatusCode = response.StatusCode,
                MessageUnavailable = method is "editMessageReplyMarkup" or "editMessageText" && response.StatusCode == System.Net.HttpStatusCode.BadRequest &&
                    (errorDescription.Contains("message to edit not found", StringComparison.OrdinalIgnoreCase) ||
                     errorDescription.Contains("message can't be edited", StringComparison.OrdinalIgnoreCase)),
            };
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException ||
            exception is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            throw new TelegramConnectionException("Не удалось связаться с Telegram. Проверьте подключение к сети и повторите попытку.");
        }
    }
}
