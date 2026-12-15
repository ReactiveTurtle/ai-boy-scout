using System.Net;
using System.Net.Http.Json;
using ModuleContracts.Inbox;

namespace Inbox;

public sealed class AInboxSessionReplies(Func<HttpClient>? createClient = null) : IInboxSessionReplies
{
    private readonly Func<HttpClient> connect = createClient ?? AInbox.Client;
    public async Task<IReadOnlyDictionary<Guid, InboxSessionCompletion>> DescribeAsync(IReadOnlyList<Guid> notificationIds, CancellationToken token)
    {
        using var client = connect();
        var results = await Task.WhenAll(notificationIds.Select(async id =>
        {
            using var response = await client.GetAsync($"v1/notifications/{AInbox.Number(id)}/completion", token);
            if (response.StatusCode == HttpStatusCode.NotFound) return (id, completion: (InboxSessionCompletion?)null);
            response.EnsureSuccessStatusCode();
            var view = await response.Content.ReadFromJsonAsync<View>(token) ?? throw new IOException("Empty AInbox completion response.");
            return (id, completion: (InboxSessionCompletion?)new(view.Outcome, DateTimeOffset.FromUnixTimeMilliseconds(view.CompletedAtMillis),
                view.Directory, view.FullMessage, view.ReplyText, view.ReplyStatus));
        }));
        return results.Where(r => r.completion is not null).ToDictionary(r => r.id, r => r.completion!);
    }
    public async Task<bool> ReplyAsync(Guid notificationId, string text, CancellationToken token)
    {
        using var client = connect();
        using var response = await client.PostAsJsonAsync($"v1/notifications/{AInbox.Number(notificationId)}/reply", new { text }, token);
        if (response.StatusCode == HttpStatusCode.NotFound) return false;
        if (response.StatusCode == HttpStatusCode.Conflict) throw new InvalidOperationException("Уведомление уже обработано или сессия продолжилась. Обновите Входящие.");
        if (response.StatusCode == HttpStatusCode.BadRequest) throw new ArgumentException("Ответ должен быть непустым текстом до 16000 байт UTF-8 без NUL.");
        response.EnsureSuccessStatusCode();
        var view = await response.Content.ReadFromJsonAsync<View>(token) ?? throw new IOException("Empty AInbox reply response.");
        if (view.ReplyStatus != "Sent") throw new IOException("Native delivery is not confirmed.");
        return true;
    }
    private sealed record View(string Outcome, long CompletedAtMillis, string Directory, string FullMessage, string? ReplyText, string ReplyStatus);
}
