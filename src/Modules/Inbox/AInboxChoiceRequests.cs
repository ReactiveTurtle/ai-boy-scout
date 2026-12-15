using System.Net;
using System.Net.Http.Json;
using ModuleContracts.Inbox;

namespace Inbox;

public sealed class AInboxChoiceRequests : IInboxChoiceRequests
{
    private readonly Func<HttpClient> createClient;
    public AInboxChoiceRequests() : this(AInbox.Client) { }
    public AInboxChoiceRequests(Func<HttpClient> createClient) => this.createClient = createClient;
    public Task<InboxChoiceRequest> PublishAsync(PublishChoiceRequest request, CancellationToken token) => PostAsync("v1/requests", request, token);
    public Task<InboxChoiceRequest> ReplyAsync(long id, string optionId, CancellationToken token) =>
        PostAsync($"v1/requests/{id}/reply", new { optionId, comment = (string?)null }, token);
    public async Task ResolveAsync(long id, string optionId, string outcome, string? message, CancellationToken token) =>
        _ = await PostAsync($"v1/requests/{id}/resolve", new { optionId, outcome, message }, token);
    public async Task CancelAsync(long id, CancellationToken token) =>
        _ = await PostAsync($"v1/requests/{id}/cancel", new { }, token);
    public async Task<IReadOnlyList<InboxChoiceRequest>> ListAsync(string? status, CancellationToken token)
    {
        if (status is not (null or "pending" or "answered")) throw new ArgumentException("Unsupported choice state.");
        using var client = createClient();
        var result = new List<InboxChoiceRequest>(); long? after = 0;
        do
        {
            var filter = status is null ? "" : $"status={status}&";
            var page = await client.GetFromJsonAsync<Page>($"v1/requests?{filter}after={after}&limit=100", token)
                ?? throw new IOException("Empty AInbox choice response.");
            result.AddRange(page.Items); after = page.NextAfter;
        } while (after is not null);
        return result;
    }
    private async Task<InboxChoiceRequest> PostAsync<T>(string path, T request, CancellationToken token)
    {
        using var client = createClient();
        using var response = await client.PostAsJsonAsync(path, request, token);
        if (response.StatusCode == HttpStatusCode.Conflict) throw new InvalidOperationException("Обращение AInbox уже изменилось. Обновите задачу.");
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<InboxChoiceRequest>(token) ?? throw new IOException("Empty AInbox choice response.");
    }
    private sealed record Page(IReadOnlyList<InboxChoiceRequest> Items, long? NextAfter);
}
