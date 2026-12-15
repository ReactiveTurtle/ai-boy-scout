using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Api.OpenCode;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Api.Telegram;

public sealed class TelegramInboxNotifier(
    TodoGraphDbContext db, TelegramBotClient bot, TelegramTokenProtector tokens,
    TelegramGate gate, OpenCodeInboxCoordinator inbox, TelegramInboxReplies replies, TelegramResolutionSync resolutions)
{
    public async Task PollAsync(CancellationToken ct)
    {
        await gate.Mutex.WaitAsync(ct);
        try
        {
            var settings = await db.TelegramSettings.SingleOrDefaultAsync(ct);
            if (settings?.ProtectedBotToken is null) return;
            try
            {
                var token = tokens.Unprotect(settings);
                await replies.ResumePromptsAsync(token, settings, ct);
                var updates = await bot.GetUpdatesAsync(token, settings.UpdateOffset, ct);
                foreach (var update in updates.EnumerateArray())
                {
                    if (CanBind(settings, update, out var chat))
                    {
                        // Acknowledge first; a failed send leaves the binding code usable for retry.
                        await bot.SendAsync(token, chat.GetProperty("id").GetInt64(),
                            "TodoGraph подключён. Отвечайте на входящие кнопками или функцией «Ответить» на сообщение вопроса.", ct);
                        settings.ChatId = chat.GetProperty("id").GetInt64();
                        settings.ChatName = chat.TryGetProperty("username", out var username)
                            ? $"@{username.GetString()}" : chat.TryGetProperty("first_name", out var name) ? name.GetString() : "Личный чат";
                        settings.BindingCode = null;
                        settings.BindingExpiresAt = null;
                    }
                    await replies.HandleAsync(token, settings, update, ct);
                    settings.UpdateOffset = update.GetProperty("update_id").GetInt64() + 1;
                    await db.SaveChangesAsync(ct);
                }

                if (settings.ChatId is { } chatId)
                {
                    var pending = await inbox.GetPendingAsync(ct);
                    foreach (var item in pending)
                    {
                        var identity = JsonSerializer.Serialize(new { settings.BotUsername, chatId, item.ProjectDirectory, item.SessionId, item.Kind, item.Id });
                        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
                        var delivered = await db.TelegramDeliveries.AnyAsync(delivery => delivery.Id == id, ct);
                        if (TelegramInboxReplies.CanReply(item))
                        {
                            // Old notification-only receipts have no message mapping; upgrade each still-pending request once.
                            if (!await replies.NotifyAsync(token, settings, item, id, ct)) continue;
                        }
                        else
                        {
                            if (delivered) continue;
                            await bot.SendAsync(token, chatId, FormatMessage(item, settings.AppUrl), ct);
                        }
                        if (!delivered) db.TelegramDeliveries.Add(new TelegramDeliveryRecord { Id = id, SentAt = DateTimeOffset.UtcNow });
                        await db.SaveChangesAsync(ct);
                    }
                    await resolutions.SynchronizeAsync(token, settings, pending, ct);
                }
                if (settings.LastError is not null)
                {
                    settings.LastError = null;
                    await db.SaveChangesAsync(ct);
                }
            }
            catch (TelegramConnectionException exception)
            {
                settings.LastError = exception.Message;
                await db.SaveChangesAsync(ct);
            }
        }
        finally { gate.Mutex.Release(); }
    }

    private static bool CanBind(TelegramSettingsRecord settings, JsonElement update, out JsonElement chat)
    {
        chat = default;
        if (settings.ChatId is not null || settings.BindingCode is null || settings.BindingExpiresAt <= DateTimeOffset.UtcNow ||
            !update.TryGetProperty("message", out var message) || !message.TryGetProperty("text", out var text) ||
            !message.TryGetProperty("chat", out chat) || chat.GetProperty("type").GetString() != "private") return false;
        var parts = (text.GetString() ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 2 && (parts[0] == "/start" || parts[0] == $"/start@{settings.BotUsername}") && parts[1] == settings.BindingCode;
    }

    public static string FormatMessage(OpenCodeInboxItem item, string? appUrl)
    {
        var caption = string.Join(" — ", new[] { item.TaskNumber, item.TaskTitle ?? item.SessionTitle }.Where(value => !string.IsNullOrWhiteSpace(value)));
        var text = item.Kind switch
        {
            "Permission" => $"Запрос разрешения: {item.Permission?.Permission}\n{string.Join("\n", item.Permission?.Patterns ?? [])}",
            "ProcessState" => FormatProcessState(item),
            _ => string.Join("\n\n", item.Question?.Questions.Select(question => question.Question) ?? []),
        };
        var link = appUrl is null ? "Откройте раздел «Входящие» в TodoGraph."
            : item.ProjectId is { } projectId && item.ProjectTaskId is { } taskId
                ? $"{appUrl}/projects/{projectId}/tasks/{taskId}" : $"{appUrl}/inbox";
        var errorHeading = item.Kind == "ProcessState" && (item.ProcessStatus == "Blocked" || !string.IsNullOrWhiteSpace(item.ProcessError))
            ? "❌ Ошибка\n\n" : "";
        var body = $"{errorHeading}TodoGraph · Новое входящее\n{caption}\n\n{text}";
        if (body.Length > 3400)
        {
            var length = char.IsHighSurrogate(body[3399]) ? 3399 : 3400;
            body = body[..length] + "…";
        }
        return $"{body}\n\n{link}";
    }

    private static string FormatProcessState(OpenCodeInboxItem item)
    {
        var caption = item.ProcessStatus switch
        {
            "WaitingForUser" => "Для продолжения этапа нужны ваши данные",
            "Blocked" => "Процесс приостановлен из-за ошибки",
            "WaitingForGitLabReview" => "Процесс ожидает GitLab review",
            "Completed" => "Процесс завершён",
            "Stopping" => "Процесс останавливается",
            "Stopped" => "Процесс остановлен",
            _ => "Состояние процесса изменилось",
        };
        var details = item.ProcessStatus == "WaitingForUser" ? item.UserPrompt : item.ProcessError;
        return string.IsNullOrWhiteSpace(details) ? caption : $"{caption}:\n{details}";
    }
}
