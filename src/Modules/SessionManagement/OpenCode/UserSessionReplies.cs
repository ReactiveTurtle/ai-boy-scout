using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using ModuleContracts.Inbox;
using ModuleContracts.Sessions.Transport;
using SessionManagement.Persistence;

namespace SessionManagement.OpenCode;

internal sealed class UserSessionReplies(SessionDbContext db, ISessionTransport transport) : IInboxSessionReplies
{
    public async Task<IReadOnlyDictionary<Guid, InboxSessionCompletion>> DescribeAsync(IReadOnlyList<Guid> notificationIds, CancellationToken token) =>
        (await db.Completions.AsNoTracking().Where(item => item.NotificationId != null && notificationIds.Contains(item.NotificationId.Value)).ToArrayAsync(token))
        .ToDictionary(item => item.NotificationId!.Value, item => new InboxSessionCompletion(item.Outcome,
            DateTimeOffset.FromUnixTimeMilliseconds(item.CompletedAt), item.Directory,
            item.Message.Length > 16000 ? item.Message : null, item.ReplyText,
            item.RepliedAt.HasValue ? "Sent" : item.ReplyMessageId is not null ? "Pending" : "Available"));

    public async Task<bool> ReplyAsync(Guid notificationId, string text, CancellationToken token)
    {
        var completion = await db.Completions.AsNoTracking().SingleOrDefaultAsync(item => item.NotificationId == notificationId, token);
        if (completion is null) return false;
        if (await db.Chats.AnyAsync(item => item.OpenCodeSessionId == completion.SessionId, token))
            throw new InvalidOperationException("Это управляемая сессия TodoGraph; используйте действия её процесса.");
        if (completion.ReplyText is not null && completion.ReplyText != text)
            throw new InvalidOperationException("Ответ уже сохранён для доставки. Повторите отправку того же текста, чтобы не создать второй ответ.");
        if (completion.RepliedAt.HasValue) return true;
        using var connection = await transport.ConnectAsync(token);
        var path = "api/session/" + Uri.EscapeDataString(completion.SessionId);
        using (var response = await connection.Client.GetAsync(path, token))
        {
            if (response.StatusCode == HttpStatusCode.NotFound) throw new KeyNotFoundException("Исходная сессия удалена. Новая сессия не создавалась.");
            response.EnsureSuccessStatusCode();
            var session = (await response.Content.ReadFromJsonAsync<JsonObject>(token))!["data"]!;
            if (session["parentID"] is not null || session["time"]?["archived"] is not null)
                throw new InvalidOperationException("Нельзя продолжить дочернюю или архивную сессию из этого уведомления.");
        }
        // Compare-and-set persists a single request identity before HTTP, including concurrent submissions.
        if (completion.ReplyMessageId is null)
        {
            var messageId = "msg_inbox_" + Guid.NewGuid().ToString("N");
            await db.Completions.Where(item => item.Id == completion.Id && item.ReplyMessageId == null)
                .ExecuteUpdateAsync(set => set.SetProperty(item => item.ReplyMessageId, messageId).SetProperty(item => item.ReplyText, text), token);
            completion = await db.Completions.AsNoTracking().SingleAsync(item => item.Id == completion.Id, token);
            if (completion.ReplyText != text) throw new InvalidOperationException("Другой ответ уже сохранён. Обновите Inbox.");
        }
        // Reconcile an uncertain prior HTTP result before resending its stable native message ID.
        if (!await AdmittedAsync(connection.Client, path, completion.ReplyMessageId!, text, token))
        {
            using var sent = await connection.Client.PostAsJsonAsync(path + "/prompt", new
            {
                id = completion.ReplyMessageId, text, delivery = "queue", resume = true,
            }, token);
            if (sent.StatusCode == HttpStatusCode.Conflict)
            {
                if (!await AdmittedAsync(connection.Client, path, completion.ReplyMessageId!, text, token)) sent.EnsureSuccessStatusCode();
            }
            else
            {
                sent.EnsureSuccessStatusCode();
                var admitted = (await sent.Content.ReadFromJsonAsync<JsonObject>(token))?["data"];
                if (admitted?["id"]?.GetValue<string>() != completion.ReplyMessageId || admitted?["payload"]?["text"]?.GetValue<string>() != text)
                    throw new IOException("OpenCode не подтвердил сохранение точного ответа. Повторите отправку того же текста.");
            }
        }
        using var persist = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await db.Completions.Where(item => item.Id == completion.Id && item.RepliedAt == null)
            .ExecuteUpdateAsync(set => set.SetProperty(item => item.RepliedAt, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()), persist.Token);
        return true;
    }

    private static async Task<bool> AdmittedAsync(HttpClient client, string path, string id, string text, CancellationToken token)
    {
        using var message = await client.GetAsync(path + "/message/" + Uri.EscapeDataString(id), token);
        if (message.StatusCode != HttpStatusCode.NotFound)
        {
            message.EnsureSuccessStatusCode();
            var data = (await message.Content.ReadFromJsonAsync<JsonObject>(token))!["data"]!;
            if (data["type"]?.GetValue<string>() != "user" || data["text"]?.GetValue<string>() != text)
                throw new InvalidOperationException("Сохранённый native ID относится к другому сообщению.");
            return true;
        }
        using var response = await client.GetAsync(path + "/inbox", token);
        response.EnsureSuccessStatusCode();
        var pending = (await response.Content.ReadFromJsonAsync<JsonObject>(token))!["data"]!.AsArray()
            .SingleOrDefault(item => item!["id"]?.GetValue<string>() == id);
        if (pending is null) return false;
        if (pending["type"]?.GetValue<string>() != "user" || pending["payload"]?["text"]?.GetValue<string>() != text)
            throw new InvalidOperationException("Сохранённый native ID относится к другому запросу.");
        return true;
    }
}
