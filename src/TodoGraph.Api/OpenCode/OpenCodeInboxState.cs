namespace TodoGraph.Api.OpenCode;

public sealed class OpenCodeInboxState
{
    private readonly object sync = new();
    private Dictionary<string, OpenCodeInboxItem> pending = new(StringComparer.Ordinal);
    private bool hasSnapshot;
    private bool connected;

    public bool TryGetConnectedSnapshot(out IReadOnlyList<OpenCodeInboxItem> items)
    {
        lock (sync)
        {
            items = pending.Values
                .OrderBy(item => item.SessionTitle, StringComparer.OrdinalIgnoreCase)
                .ThenBy(item => item.Id, StringComparer.Ordinal)
                .ToArray();
            return connected && hasSnapshot;
        }
    }

    public void ReconcileFromEventStream(IReadOnlyList<OpenCodeInboxItem> currentPending)
    {
        lock (sync)
        {
            pending = currentPending
                .GroupBy(item => item.Id, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
            hasSnapshot = true;
            connected = true;
        }
    }

    public void ReplaceFromApi(IReadOnlyList<OpenCodeInboxItem> currentPending)
    {
        lock (sync)
        {
            pending = currentPending
                .GroupBy(item => item.Id, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
            hasSnapshot = true;
        }
    }

    public void Resolve(string requestId)
    {
        lock (sync) pending.Remove(requestId);
    }

    public void MarkDisconnected()
    {
        lock (sync) connected = false;
    }
}
