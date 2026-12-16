namespace TodoGraph.TasksPlugin;

// Two durable cursors share the existing single monitor/Jira admission. A light
// discovery page holds at most 50 unknown IDs, not a second copy of Jira tasks.
internal sealed record JiraLoading(int DiscoveryCursor, List<string> PendingIds, int? NextDiscoveryCursor,
    DateTimeOffset DiscoveryDueAt, int RefreshCursor, int? RefreshCount, DateTimeOffset RefreshDueAt,
    string LastLane = "refresh", DateTimeOffset? LastDiscoveryAt = null, DateTimeOffset? LastRefreshAt = null,
    DateTimeOffset? LastRefreshCompletedAt = null)
{
    internal static JiraLoading From(JiraMonitor monitor) => monitor.Loading ?? new(
        monitor.Phase == "discover" ? monitor.Cursor : 0, [], null, monitor.NextAt,
        monitor.Phase == "refresh" ? Math.Min(monitor.Cursor, monitor.Items.Count) : 0, null, monitor.NextAt);
    internal static bool Valid(JiraLoading value) => value.DiscoveryCursor is >= 0 and <= 10050 &&
        value.NextDiscoveryCursor is null or (>= 0 and <= 10050) && value.PendingIds is { Count: <= 50 } &&
        value.PendingIds.All(JiraStatuses.NumericId) && value.PendingIds.Distinct(StringComparer.Ordinal).Count() == value.PendingIds.Count &&
        value.RefreshCursor is >= 0 and <= 2000 && value.RefreshCount is null or (>= 0 and <= 2000) &&
        (value.RefreshCount is null || value.RefreshCursor <= value.RefreshCount) && value.LastLane is "discover" or "refresh";
    internal static JiraMonitor Apply(JiraMonitor monitor, JiraLoading value)
    {
        var due = value.DiscoveryDueAt < value.RefreshDueAt ? value.DiscoveryDueAt : value.RefreshDueAt;
        var complete = value.LastDiscoveryAt is { } discover && value.LastRefreshCompletedAt is { } refresh
            ? (discover < refresh ? discover : refresh) : monitor.LastCycleAt;
        return monitor with { Loading = value, NextAt = due, LastCycleAt = complete,
            Phase = value.LastLane, Cursor = value.LastLane == "discover" ? value.DiscoveryCursor : value.RefreshCursor,
            CycleStartedAt = due };
    }
    internal static JiraLoadingStatus View(JiraMonitor monitor, bool active)
    {
        var value = From(monitor); var now = DateTimeOffset.UtcNow;
        string State(string lane, DateTimeOffset due) => !monitor.Enabled || monitor.Problem is not null ? "paused" :
            active && value.LastLane == lane ? "running" : due <= now ? "queued" : "scheduled";
        return new(State("discover", value.DiscoveryDueAt), State("refresh", value.RefreshDueAt),
            value.LastDiscoveryAt, value.LastRefreshAt, value.PendingIds.Count, value.RefreshCursor, value.RefreshCount);
    }
}
internal sealed record JiraLoadingStatus(string Discovery, string Refresh, DateTimeOffset? LastDiscoveryAt,
    DateTimeOffset? LastRefreshAt, int PendingNew, int RefreshDone, int? RefreshTotal);
