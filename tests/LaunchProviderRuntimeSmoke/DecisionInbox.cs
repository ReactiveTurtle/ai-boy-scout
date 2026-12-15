using ModuleContracts.Inbox;

// Owned AInbox contract double: no production messages, credentials or provider API.
internal sealed class DecisionInbox : IInboxTextRequests, IInboxTextRequestReplies
{
    private readonly Dictionary<string, (PublishTextRequest Draft, InboxTextRequest Request)> rows = [];
    public bool Fail;
    public bool LoseReply;
    public bool RefuseNextResolve;
    public Func<Task>? AfterRead;
    public int Replies;
    public int Count { get { lock (rows) return rows.Count; } }
    public Task<InboxTextRequest> PublishAsync(PublishTextRequest draft, CancellationToken token)
    {
        lock (rows)
        {
            if (Fail) throw new IOException("Owned AInbox unavailable");
            if (rows.TryGetValue(draft.ExternalId, out var existing))
            {
                if (draft != existing.Draft) throw new IOException("Immutable payload changed");
                return Task.FromResult(existing.Request);
            }
            var request = new InboxTextRequest(rows.Count + 1, draft.ExternalId, "pending", null);
            rows[draft.ExternalId] = (draft, request); return Task.FromResult(request);
        }
    }
    public async Task<InboxTextRequestDetails> GetAsync(long id, CancellationToken token)
    {
        InboxTextRequestDetails value;
        lock (rows)
        {
            if (Fail) throw new HttpRequestException("Owned AInbox denied", null, System.Net.HttpStatusCode.Forbidden);
            var row = rows.Values.Single(item => item.Request.Id == id);
            value = new(id, row.Draft.ExternalId, row.Draft.Title, row.Draft.Message, row.Request.Status, row.Request.Reply);
        }
        if (AfterRead is { } after) { AfterRead = null; await after(); }
        return value;
    }
    public Task<InboxTextRequestDetails> ReplyAsync(long id, string text, CancellationToken token)
    {
        lock (rows)
        {
            var pair = rows.Single(item => item.Value.Request.Id == id); var row = pair.Value;
            if (Fail) throw new HttpRequestException("Owned reply denied", null, System.Net.HttpStatusCode.Forbidden);
            if (row.Request.Reply is not null) throw new IOException("Unexpected duplicate reply side effect");
            rows[pair.Key] = (row.Draft, row.Request with { Status = "answered", Reply = new(text, "consumerApi") }); Replies++;
            if (LoseReply) { LoseReply = false; throw new IOException("Owned lost reply acknowledgement"); }
        }
        return GetAsync(id, token);
    }
    public void ExternalReply(long id, string text)
    {
        lock (rows) { var pair = rows.Single(item => item.Value.Request.Id == id); rows[pair.Key] = (pair.Value.Draft, pair.Value.Request with { Status = "answered", Reply = new(text, "telegram") }); }
    }
    public Task<IReadOnlyList<InboxTextRequest>> ListAsync(string status, CancellationToken token)
    { lock (rows) return Task.FromResult<IReadOnlyList<InboxTextRequest>>(rows.Values.Select(item => item.Request).Where(item => item.Status == status).ToArray()); }
    public Task ResolveAsync(long id, string outcome, string? message, CancellationToken token)
    { lock (rows) { if (RefuseNextResolve) { RefuseNextResolve = false; throw new HttpRequestException("Owned resolve refused", null, System.Net.HttpStatusCode.ServiceUnavailable); } var pair = rows.Single(item => item.Value.Request.Id == id); rows[pair.Key] = (pair.Value.Draft, pair.Value.Request with { Status = outcome }); } return Task.CompletedTask; }
    public Task CancelAsync(long id, CancellationToken token) => ResolveAsync(id, "cancelled", null, token);
}
