using ModuleContracts.Inbox;

internal sealed class ResearchChoiceFixture : IInboxChoiceRequests
{
    private readonly Dictionary<string, InboxChoiceRequest> items = new();
    public bool Unavailable;
    public int Publishes;
    public Task<InboxChoiceRequest> PublishAsync(PublishChoiceRequest request, CancellationToken token)
    {
        lock (items)
        {
            if (Unavailable) throw new HttpRequestException("Fixture AInbox unavailable");
            if (!items.TryGetValue(request.ExternalId, out var item))
            { item = new(++Publishes, request.ExternalId, "pending", null); items[request.ExternalId] = item; }
            return Task.FromResult(item);
        }
    }
    public Task<IReadOnlyList<InboxChoiceRequest>> ListAsync(string? status, CancellationToken token)
    { lock (items) { if (Unavailable) throw new HttpRequestException("Fixture AInbox unavailable"); return Task.FromResult<IReadOnlyList<InboxChoiceRequest>>(items.Values.ToArray()); } }
    public Task<InboxChoiceRequest> ReplyAsync(long id, string optionId, CancellationToken token)
    { lock (items) { var item = items.Values.Single(v => v.Id == id); return Task.FromResult(items[item.ExternalId] = item with { Status = "answered", Reply = new(optionId, null, "fixture") }); } }
    public Task ResolveAsync(long id, string optionId, string outcome, string? message, CancellationToken token)
    { lock (items) { var item = items.Values.Single(v => v.Id == id); items[item.ExternalId] = item with { Status = "resolved" }; return Task.CompletedTask; } }
    public Task CancelAsync(long id, CancellationToken token)
    { lock (items) { var item = items.Values.Single(v => v.Id == id); items[item.ExternalId] = item with { Status = "cancelled" }; return Task.CompletedTask; } }
}
