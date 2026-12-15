namespace TodoGraph.TasksPlugin;

// One generation-wide Jira budget, shared by check, source preview and assignment reads.
// Zero queue: competing callers receive explicit backpressure and can retry a read.
internal sealed class JiraReadGate : IDisposable
{
    private readonly SemaphoreSlim slot = new(1, 1);
    internal IDisposable Enter(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!slot.Wait(0)) throw new JiraReadFailure("JiraBusy", "Подключение Jira занято другим чтением. Дождитесь его завершения и повторите эту область; запрос не поставлен в очередь.", 429);
        return new Lease(slot);
    }
    public void Dispose() => slot.Dispose();
    private sealed class Lease(SemaphoreSlim semaphore) : IDisposable
    {
        private SemaphoreSlim? current = semaphore;
        public void Dispose() => Interlocked.Exchange(ref current, null)?.Release();
    }
}
internal sealed class JiraReadFailure(string code, string message, int status = 502, int? upstreamStatus = null) : Exception(message)
{
    internal string Code { get; } = code;
    internal int Status { get; } = status;
    internal int? UpstreamStatus { get; } = upstreamStatus;
}
