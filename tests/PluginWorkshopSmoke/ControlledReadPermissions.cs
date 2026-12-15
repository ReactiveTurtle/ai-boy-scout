using System.Collections.Concurrent;
using ModuleContracts.Inbox;

// AInbox contract fixture, not a claim about native enforcement or Telegram delivery.
internal sealed class ControlledReadPermissions : IInboxNativePermissions
{
    private readonly ConcurrentDictionary<long, Entry> entries = new();
    private long sequence;
    public int Replies;
    public bool Ready = true;
    public async Task<bool> RequestAsync(string session, string action, CancellationToken token)
    {
        var id = Interlocked.Increment(ref sequence);
        var entry = new Entry(new(id, "per_fixture_" + id, session, action, ["C:/owned-fixture/reference/длинное-название-справочника.txt"],
            "Для текущего поручения нужен справочник. Только чтение; изменения не запрашиваются.", "pending", null, false));
        entries[id] = entry;
        return await entry.Answer.Task.WaitAsync(token);
    }
    public Task<IReadOnlyList<InboxNativePermission>> ListAsync(string sessionId, CancellationToken token) =>
        Task.FromResult<IReadOnlyList<InboxNativePermission>>(entries.Values.Where(entry => entry.View.SessionId == sessionId && (entry.View.State == "pending" || entry.View.Decision == "reject")).Select(entry => entry.View).ToArray());
    public Task<InboxNativePermission> ReplyAsync(string sessionId, long id, string decision, CancellationToken token)
    {
        if (!entries.TryGetValue(id, out var entry) || entry.View.SessionId != sessionId) throw new KeyNotFoundException();
        lock (entry)
        {
            if (entry.View.State == "sent") return entry.View.Decision == decision ? Task.FromResult(entry.View) : throw new InvalidOperationException("Conflicting fixture decision.");
            if (decision is not ("once" or "reject")) throw new ArgumentException("Unknown decision.");
            Interlocked.Increment(ref Replies);
            entry.View = entry.View with { State = "sent", Decision = decision };
            entry.Answer.SetResult(decision == "once"); return Task.FromResult(entry.View);
        }
    }
    private sealed class Entry(InboxNativePermission view)
    {
        public InboxNativePermission View = view;
        public TaskCompletionSource<bool> Answer { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
