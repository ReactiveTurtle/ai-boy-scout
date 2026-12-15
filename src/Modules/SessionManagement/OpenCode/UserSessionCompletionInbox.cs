using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using ModuleContracts.Inbox;
using ModuleContracts.Sessions.Transport;
using SessionManagement.Persistence;

namespace SessionManagement.OpenCode;

// The native idle message is durable, unlike the global event stream. Each idle is one completed turn.
public sealed class UserSessionCompletionInbox
{
    private readonly SessionDbContext db;
    private readonly ISessionTransport transport;
    private readonly IInboxNotifications notifications;

    internal UserSessionCompletionInbox(SessionDbContext db, ISessionTransport transport, IInboxNotifications notifications)
    { this.db = db; this.transport = transport; this.notifications = notifications; }

    public async Task ReconcileAsync(CancellationToken token)
    {
        var scanStarted = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var checkpoint = await db.CompletionCheckpoints.SingleOrDefaultAsync(token);
        if (checkpoint is null)
        {
            checkpoint = new() { Id = 1, EnabledAt = scanStarted, ScannedAt = scanStarted };
            db.CompletionCheckpoints.Add(checkpoint);
            await db.SaveChangesAsync(token);
        }
        await PublishPendingAsync(token);
        using var connection = await transport.ConnectAsync(token);
        // Overlap handles session updates while paginating. Unique idle IDs make reconciliation idempotent.
        var after = Math.Max(checkpoint.EnabledAt, checkpoint.ScannedAt - 60000);
        var registered = (await db.Chats.Select(item => item.OpenCodeSessionId).ToArrayAsync(token)).ToHashSet(StringComparer.Ordinal);
        var cursors = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;
        do
        {
            var path = "api/session?limit=100&" + (cursor is null ? "order=desc" : "cursor=" + Uri.EscapeDataString(cursor));
            var page = await GetAsync(connection.Client, path, token);
            var sessions = page!["data"]!.AsArray();
            foreach (var session in sessions)
            {
                if (Number(session!["time"], "updated") < after) continue;
                if (session["parentID"] is not null || registered.Contains(Text(session, "id"))) continue;
                await CaptureAsync(connection.Client, session, after, token);
            }
            // Native session pagination is ordered by updated time (also encoded in its opaque cursor).
            if (sessions.Count == 0 || sessions.All(session => Number(session!["time"], "updated") < after)) break;
            cursor = page["cursor"]?["next"]?.GetValue<string>();
            if (cursor is not null && !cursors.Add(cursor)) throw new IOException("OpenCode repeated its session cursor.");
        } while (cursor is not null);
        await PublishPendingAsync(token);
        checkpoint.ScannedAt = scanStarted;
        await db.SaveChangesAsync(token);
    }

    private async Task CaptureAsync(HttpClient client, JsonNode session, long after, CancellationToken token)
    {
        var sessionId = Text(session, "id");
        // Creation may have completed after the batch registry snapshot.
        if (await db.Chats.AnyAsync(item => item.OpenCodeSessionId == sessionId, token)) return;
        // Idle markers disappear from session.time while a following turn is busy; read history for updated users too.
        var pending = new HashSet<string>(StringComparer.Ordinal);
        string? idleCursor = null;
        var idleCursors = new HashSet<string>(StringComparer.Ordinal);
        do
        {
            var page = await GetAsync(client, "api/session/" + Uri.EscapeDataString(sessionId) + "/message?type=idle&limit=100&" +
                (idleCursor is null ? "order=desc" : "cursor=" + Uri.EscapeDataString(idleCursor)), token, allowMissing: true);
            if (page is null) return;
            var idles = page["data"]!.AsArray();
            foreach (var idle in idles.Where(idle => Number(idle!["time"], "created") >= after))
            {
                var id = Text(idle, "id");
                if (!await db.Completions.AnyAsync(item => item.SessionId == sessionId && item.IdleMessageId == id, token)) pending.Add(id);
            }
            if (idles.Count == 0 || idles.Any(idle => Number(idle!["time"], "created") < after)) break;
            idleCursor = page["cursor"]?["next"]?.GetValue<string>();
            if (idleCursor is not null && !idleCursors.Add(idleCursor)) throw new IOException("OpenCode repeated its idle cursor.");
        } while (idleCursor is not null);
        if (pending.Count == 0) return;
        var messages = new List<JsonNode>();
        var cursors = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;
        do
        {
            var path = "api/session/" + Uri.EscapeDataString(sessionId) + "/message?limit=100&" +
                (cursor is null ? "order=desc" : "cursor=" + Uri.EscapeDataString(cursor));
            var page = await GetAsync(client, path, token, allowMissing: true);
            if (page is null) return; // Deleted after the session listing: no invented completion.
            messages.AddRange(page["data"]!.AsArray().Select(message => message!));
            // Read through the preceding turn boundary, including when the answer spans several message pages.
            if (messages.Any(message => Text(message, "type") is "idle" or "user" && Number(message["time"], "created") < after)) break;
            cursor = page["cursor"]?["next"]?.GetValue<string>();
            if (cursor is not null && !cursors.Add(cursor)) throw new IOException("OpenCode repeated its message cursor.");
        } while (cursor is not null);

        // Descending history: an idle's answer is the first preceding assistant, never output from an earlier turn.
        for (var i = messages.Count - 1; i >= 0; i--)
        {
            var idle = messages[i];
            if (Text(idle, "type") != "idle" || Number(idle["time"], "created") < after) continue;
            var idleId = Text(idle, "id");
            if (await db.Completions.AnyAsync(item => item.SessionId == sessionId && item.IdleMessageId == idleId, token)) continue;
            // Creation may have completed after the registry snapshot was read. A title is not ownership evidence.
            if (await db.Chats.AnyAsync(item => item.OpenCodeSessionId == sessionId, token)) return;
            JsonNode? assistant = null;
            for (var j = i + 1; j < messages.Count; j++)
            {
                if (Text(messages[j], "type") is "idle" or "user") break;
                if (Text(messages[j], "type") == "assistant") { assistant = messages[j]; break; }
            }
            var outcome = Text(idle, "outcome");
            var text = assistant is not null && Text(assistant, "finish") != "tool-calls"
                ? string.Join("\n\n", assistant["content"]!.AsArray().Where(part => Text(part, "type") == "text").Select(part => Text(part, "text"))).Trim()
                : "";
            var error = Text(idle["error"], "message");
            if (error.Length > 0) text = (text.Length == 0 ? "" : text + "\n\n") + "Ошибка: " + error;
            if (text.Length == 0) text = outcome switch
            {
                "failed" => "Сессия завершилась с ошибкой без итогового сообщения.",
                "interrupted" => "Сессия остановлена без итогового сообщения.",
                _ => "Сессия завершилась без текстового итогового сообщения.",
            };
            db.Completions.Add(new()
            {
                Id = Guid.NewGuid(), SessionId = sessionId, IdleMessageId = idleId,
                Title = Text(session, "title"), Directory = Text(session["location"], "directory"),
                Outcome = outcome, Message = text, CompletedAt = Number(idle["time"], "created"),
            });
            await db.SaveChangesAsync(token);
        }
    }

    private async Task PublishPendingAsync(CancellationToken token)
    {
        foreach (var completion in await db.Completions.Where(item => item.NotificationId == null).OrderBy(item => item.CompletedAt).ToArrayAsync(token))
        {
            var prefix = completion.Outcome switch { "failed" => "Ошибка сессии", "interrupted" => "Сессия остановлена", _ => "Сессия завершена" };
            var title = prefix + (string.IsNullOrWhiteSpace(completion.Title) ? "" : ": " + completion.Title);
            const string truncated = "\n\n[Сообщение сокращено. Полный текст доступен в исходной сессии.]";
            var message = completion.Message.Length <= 16000 ? completion.Message : completion.Message[..(16000 - truncated.Length)] + truncated;
            var result = await notifications.PublishAsync(new("OpenCode", "user-session-" + completion.Id.ToString("N"),
                title.Length <= 240 ? title : title[..239] + "…", message, completion.SessionId), token);
            completion.NotificationId = result.Notification.Id;
            await db.SaveChangesAsync(token);
        }
    }

    private static async Task<JsonObject?> GetAsync(HttpClient client, string path, CancellationToken token, bool allowMissing = false)
    {
        using var response = await client.GetAsync(path, token);
        if (allowMissing && response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<JsonObject>(token))!;
    }
    private static string Text(JsonNode? node, string key) => node?[key]?.GetValue<string>() ?? "";
    private static long Number(JsonNode? node, string key) => node?[key]?.GetValue<long>() ?? 0;
}
