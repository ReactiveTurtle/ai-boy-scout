using System.Collections.Concurrent;
using ModuleContracts.Inbox;

internal sealed class ControlledSetupRequests : IInboxTextRequests
{
    private readonly ConcurrentDictionary<long, InboxTextRequest> requests = new();
    private long sequence;
    public int Replies, Cancellations;
    public void Seed(InboxTextRequest request) => requests[request.Id] = request;
    public async Task<InboxTextRequest> PublishAsync(PublishTextRequest input, CancellationToken token)
    {
        await Task.Delay(5000, token); // UI must expose content before publication completes.
        var id = Interlocked.Increment(ref sequence);
        var request = new InboxTextRequest(id, input.ExternalId, "pending", null); requests[id] = request; return request;
    }
    public Task<InboxTextRequest?> GetAsync(long id, CancellationToken token) => Task.FromResult(requests.GetValueOrDefault(id));
    public Task<IReadOnlyList<InboxTextRequest>> ListAsync(string status, CancellationToken token) => Task.FromResult<IReadOnlyList<InboxTextRequest>>(requests.Values.Where(request => request.Status == status).ToArray());
    public Task<InboxTextRequest> ReplyAsync(long id, string text, CancellationToken token)
    {
        lock (requests)
        {
            var request = requests[id];
            if (request.Status != "pending") return request.Reply?.Text == text ? Task.FromResult(request) : throw new InvalidOperationException("Conflicting setup answer.");
            Replies++; request = request with { Status = "answered", Reply = new(text, "fixture") }; requests[id] = request; return Task.FromResult(request);
        }
    }
    public Task ResolveAsync(long id, string outcome, string? message, CancellationToken token) { requests[id] = requests[id] with { Status = outcome }; return Task.CompletedTask; }
    public Task CancelAsync(long id, CancellationToken token) { Cancellations++; requests[id] = requests[id] with { Status = "cancelled" }; return Task.CompletedTask; }
}
