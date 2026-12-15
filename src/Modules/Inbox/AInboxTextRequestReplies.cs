using System.Net.Http.Json;
using System.Text;
using ModuleContracts.Inbox;

namespace Inbox;

public sealed class AInboxTextRequestReplies : IInboxTextRequestReplies
{
    private readonly Func<HttpClient> clients;
    public AInboxTextRequestReplies() : this(AInbox.Client) { }
    // Owned wire fixtures supply a client for their isolated HTTP server, never replace the user's profile/key.
    public AInboxTextRequestReplies(Func<HttpClient> clients) => this.clients = clients;

    public async Task<InboxTextRequestDetails> GetAsync(long id, CancellationToken token)
    {
        Validate(id); using var client = clients();
        return await client.GetFromJsonAsync<InboxTextRequestDetails>($"v1/text-requests/{id}", token)
            ?? throw new IOException("Empty AInbox addressed request.");
    }
    public async Task<InboxTextRequestDetails> ReplyAsync(long id, string text, CancellationToken token)
    {
        Validate(id);
        if (string.IsNullOrWhiteSpace(text) || text.Contains('\0') || Encoding.UTF8.GetByteCount(text) > 16000)
            throw new ArgumentException("Ответ должен быть непустым, без NUL и не длиннее 16000 UTF-8 байт.");
        using var client = clients();
        using var response = await client.PostAsJsonAsync($"v1/text-requests/{id}/reply", new { text }, token);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<InboxTextRequestDetails>(token) ?? throw new IOException("Empty AInbox reply receipt.");
    }
    private static void Validate(long id) { if (id <= 0) throw new ArgumentException("Укажите адрес существующего обращения AInbox."); }
}
