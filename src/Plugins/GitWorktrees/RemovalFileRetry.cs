namespace TodoGraph.GitWorktreesPlugin;

// Retry only a known Windows sharing/lock violation inside the same admitted
// mutation. The callback repeats identity checks before each filesystem action.
internal static class RemovalFileRetry
{
    internal static async Task Run(Func<Task> action, CancellationToken token)
    {
        for (var attempt = 0; ; attempt++)
        {
            token.ThrowIfCancellationRequested();
            try { await action(); return; }
            catch (IOException error) when (OperatingSystem.IsWindows() && ((error.HResult & 0xFFFF) is 32 or 33) && attempt < 3)
            { await Task.Delay(TimeSpan.FromMilliseconds(200 * (1 << attempt)), token); }
        }
    }
}
