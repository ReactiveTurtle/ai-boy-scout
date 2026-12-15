using System.Net.Http.Json;
using ModuleContracts.Inbox;

namespace Inbox;

public sealed class AInboxTextRequests(Func<HttpClient>? clientFactory = null) : IInboxTextRequests
{
    private HttpClient Client() => clientFactory?.Invoke() ?? AInbox.Client();
    public async Task<InboxTextRequest?> GetAsync(long id, CancellationToken token)
    {
        using var client = Client(); using var response = await client.GetAsync($"v1/text-requests/{id}", token);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<InboxTextRequest>(token) ?? throw new IOException("Empty AInbox response.");
    }
    public async Task<InboxTextRequest> ReplyAsync(long id, string text, CancellationToken token)
    {
        using var client = Client(); using var response = await client.PostAsJsonAsync($"v1/text-requests/{id}/reply", new { text }, token);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<InboxTextRequest>(token) ?? throw new IOException("Empty AInbox response.");
    }
    public async Task<InboxTextRequest> PublishAsync(PublishTextRequest request, CancellationToken token)
    {
        using var client = Client();
        using var response = await client.PostAsJsonAsync("v1/text-requests", request, token);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<InboxTextRequest>(token) ?? throw new IOException("Empty AInbox response.");
    }
    public Task<IReadOnlyList<InboxTextRequest>> ListAsync(string status, CancellationToken token)
    {
        if (status is not ("pending" or "answered")) throw new ArgumentException("Unsupported request state.");
        return ListCoreAsync(status, token);
    }
    internal Task<IReadOnlyList<InboxTextRequest>> AllAsync(CancellationToken token) => ListCoreAsync(null, token);
    private async Task<IReadOnlyList<InboxTextRequest>> ListCoreAsync(string? status, CancellationToken token)
    {
        using var client = Client();
        var result = new List<InboxTextRequest>();
        long? after = 0; // Every new scan starts at zero: replies update older IDs.
        do
        {
            var filter = status is null ? "" : $"status={status}&";
            var page = await client.GetFromJsonAsync<Page>($"v1/text-requests?{filter}after={after}&limit=100", token)
                ?? throw new IOException("Empty AInbox page.");
            result.AddRange(page.Items);
            if (page.NextAfter is { } next && next <= after) throw new IOException("Invalid AInbox cursor.");
            after = page.NextAfter;
        } while (after is not null);
        return result;
    }
    public async Task ResolveAsync(long id, string outcome, string? message, CancellationToken token)
    {
        using var client = Client();
        using var response = await client.PostAsJsonAsync($"v1/text-requests/{id}/resolve", new { outcome, message }, token);
        response.EnsureSuccessStatusCode();
    }
    public async Task CancelAsync(long id, CancellationToken token)
    {
        using var client = Client();
        using var response = await client.PostAsJsonAsync($"v1/text-requests/{id}/cancel", new { }, token);
        response.EnsureSuccessStatusCode();
    }
    private sealed record Page(InboxTextRequest[] Items, long? NextAfter);
}
