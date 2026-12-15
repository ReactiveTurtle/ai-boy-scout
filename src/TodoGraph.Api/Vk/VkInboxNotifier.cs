using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Api.OpenCode;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Api.Vk;

public sealed class VkInboxNotifier(TodoGraphDbContext db, VkBotClient bot, VkTokenProtector tokens,
    VkGate gate, OpenCodeInboxCoordinator inbox, VkInboxReplies replies, VkResolutionSync resolutions)
{
    public async Task PollAsync(CancellationToken ct)
    {
        await gate.Mutex.WaitAsync(ct);
        try
        {
            var settings = await db.VkSettings.SingleOrDefaultAsync(ct);
            if (settings is null) return;
            try
            {
                var token = tokens.Unprotect(settings);
                await replies.ResumePromptsAsync(token, settings, ct);
                var server = await bot.GetLongPollServerAsync(token, settings.GroupId, ct);
                var result = await bot.PollAsync(server, settings.LongPollTs ?? server.GetProperty("ts").ToString(), ct);
                string? warning = null;
                if (result.TryGetProperty("failed", out var failed))
                {
                    switch (failed.GetInt32())
                    {
                        case 1: settings.LongPollTs = result.GetProperty("ts").ToString(); break;
                        case 2: break; // Next poll gets a fresh key, keeping the durable cursor.
                        case 3:
                            settings.LongPollTs = server.GetProperty("ts").ToString();
                            warning = "История событий VK устарела. Текущие входящие сохранены; если ответ не принят, отправьте его повторно.";
                            break;
                        default: throw new VkConnectionException("VK вернул неизвестную ошибку Long Poll. Проверьте настройки сообщества.");
                    }
                }
                else
                {
                    foreach (var update in result.GetProperty("updates").EnumerateArray())
                    {
                        if (!update.TryGetProperty("group_id", out var group) || group.GetInt64() != settings.GroupId ||
                            update.GetProperty("type").GetString() != "message_new") continue;
                        var message = update.GetProperty("object").GetProperty("message");
                        if (CanBind(settings, message, out var peer))
                        {
                            await bot.SendAsync(token, peer, "TodoGraph подключён. Отвечайте кнопками или функцией «Ответить» на сообщение вопроса.", new([]), settings.ConnectionId + ":bind", ct);
                            settings.PeerId = peer;
                            settings.BindingCode = null;
                            settings.BindingExpiresAt = null;
                            await db.SaveChangesAsync(ct);
                        }
                        await replies.HandleAsync(token, settings, message, ct);
                    }
                    settings.LongPollTs = result.GetProperty("ts").ToString();
                }
                await db.SaveChangesAsync(ct);
                if (settings.PeerId is { } recipient)
                {
                    var pending = await inbox.GetPendingAsync(ct);
                    foreach (var item in pending)
                    {
                        var identity = JsonSerializer.Serialize(new { settings.ConnectionId, recipient, item.ProjectDirectory, item.SessionId, item.Kind, item.Id });
                        var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)));
                        var delivered = await db.VkDeliveries.AnyAsync(record => record.Id == id, ct);
                        if (VkInboxReplies.CanReply(item))
                        {
                            if (!await replies.NotifyAsync(token, settings, item, id, ct)) continue;
                        }
                        else
                        {
                            if (delivered) continue;
                            await bot.SendAsync(token, recipient, FormatMessage(item, settings.AppUrl), new([]), id, ct);
                        }
                        if (!delivered) db.VkDeliveries.Add(new() { Id = id, SentAt = DateTimeOffset.UtcNow });
                        await db.SaveChangesAsync(ct);
                    }
                    await resolutions.SynchronizeAsync(token, settings, pending, ct);
                }
                settings.LastError = warning;
                await db.SaveChangesAsync(ct);
            }
            catch (VkConnectionException exception)
            {
                settings.LastError = exception.Message;
                await db.SaveChangesAsync(ct);
            }
        }
        finally { gate.Mutex.Release(); }
    }

    private static bool CanBind(VkSettingsRecord settings, JsonElement message, out long peer)
    {
        peer = message.GetProperty("peer_id").GetInt64();
        if (settings.PeerId is not null || settings.BindingCode is null || settings.BindingExpiresAt <= DateTimeOffset.UtcNow ||
            peer <= 0 || peer >= 2_000_000_000 || message.GetProperty("from_id").GetInt64() != peer ||
            message.TryGetProperty("out", out var outgoing) && outgoing.GetInt32() != 0 || !message.TryGetProperty("text", out var text)) return false;
        return text.GetString()?.Trim() == $"/start {settings.BindingCode}";
    }

    public static string FormatMessage(OpenCodeInboxItem item, string? appUrl)
    {
        var caption = string.Join(" — ", new[] { item.TaskNumber, item.TaskTitle ?? item.SessionTitle }.Where(value => !string.IsNullOrWhiteSpace(value)));
        var text = item.Kind == "ProcessState" ? item.ProcessStatus switch
        {
            "WaitingForUser" => $"Нужны ваши данные:\n{item.UserPrompt}",
            "Blocked" => $"Процесс приостановлен из-за ошибки:\n{item.ProcessError}",
            "WaitingForGitLabReview" => "Процесс ожидает GitLab review",
            "Completed" => "Процесс завершён", "Stopping" => "Процесс останавливается", "Stopped" => "Процесс остановлен",
            _ => $"Состояние процесса изменилось: {item.ProcessStatus}",
        } : string.Join("\n\n", item.Question?.Questions.Select(question => question.Question) ?? []);
        var body = $"TodoGraph · Новое входящее\n{caption}\n\n{text}";
        if (body.Length > 3400) body = body[..(char.IsHighSurrogate(body[3399]) ? 3399 : 3400)] + "…";
        var link = appUrl is null ? "Откройте раздел «Входящие» в TodoGraph." : item.ProjectId is { } project && item.ProjectTaskId is { } task
            ? $"{appUrl}/projects/{project}/tasks/{task}" : $"{appUrl}/inbox";
        return $"{body}\n\n{link}";
    }
}
