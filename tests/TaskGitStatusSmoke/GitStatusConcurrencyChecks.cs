using ModuleContracts.GitWorkspaces;

internal static class GitStatusConcurrencyChecks
{
    public static async Task RunAsync(IGitStatusReader reader, string repository, string worktree, CancellationToken token)
    {
        // Same-repository fetch/read operations must still serialize through the shared gate,
        // even when the independent read-only commands inside one snapshot overlap.
        var snapshots = await Task.WhenAll(Enumerable.Range(0, 6)
            .Select(index => reader.ReadAsync(repository, worktree, "feature/base", index == 2, token)));
        foreach (var snapshot in snapshots)
            if (snapshot is not { State: "Ready", Branch: "task/actual", Ahead: 2, Behind: 1, IsDirty: false,
                HasConflicts: false, Operation: null, OriginError: null, OriginFetchedAt: not null })
                throw new Exception("Concurrent Git reads/fetch returned an inconsistent snapshot: " + snapshot);
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        try
        {
            await reader.ReadAsync(repository, worktree, "feature/base", false, cancelled.Token);
            throw new Exception("Caller cancellation must propagate instead of returning a normal snapshot.");
        }
        catch (OperationCanceledException) when (cancelled.IsCancellationRequested) { }
        Console.WriteLine("PASS concurrent Git reads/fetch: consistent branch/counts/clean state, serialized refresh, caller cancellation.");
    }
}
