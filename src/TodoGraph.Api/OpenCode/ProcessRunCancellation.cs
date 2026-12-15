namespace TodoGraph.Api.OpenCode;

/// <summary>Tracks only this host's per-task operations; stopping one task never stops the shared server.</summary>
public sealed class ProcessRunCancellation
{
    private readonly object gate = new();
    private readonly Dictionary<Guid, HashSet<Operation>> active = [];
    private readonly Dictionary<Guid, HashSet<Operation>> stopping = [];
    private readonly HashSet<Guid> supplementHolds = [];
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, SemaphoreSlim> changes = new();

    public async Task<T> ChangeAsync<T>(Guid taskId, Func<Task<T>> action, CancellationToken cancellationToken)
    {
        var mutex = changes.GetOrAdd(taskId, _ => new SemaphoreSlim(1, 1));
        await mutex.WaitAsync(cancellationToken);
        try { return await action(); }
        finally { mutex.Release(); }
    }

    public async Task<T> ChangeIfAvailableAsync<T>(Guid taskId, Func<Task<T>> action, CancellationToken cancellationToken)
    {
        var mutex = changes.GetOrAdd(taskId, _ => new SemaphoreSlim(1, 1));
        if (!await mutex.WaitAsync(0, cancellationToken))
            throw new InvalidOperationException("Сейчас выполняется другое изменение задачи. Обновите страницу и повторите действие.");
        try { return await action(); }
        finally { mutex.Release(); }
    }

    public Operation Register(Guid taskId, CancellationToken hostToken)
    {
        lock (gate)
        {
            var operation = new Operation(this, taskId, hostToken);
            if (!active.TryGetValue(taskId, out var operations)) active[taskId] = operations = [];
            operations.Add(operation);
            if (stopping.ContainsKey(taskId) || supplementHolds.Contains(taskId)) operation.Cancel();
            return operation;
        }
    }

    public IReadOnlyList<Operation> Cancel(Guid taskId)
    {
        lock (gate)
        {
            if (!stopping.TryGetValue(taskId, out var operations)) stopping[taskId] = operations = [];
            if (active.TryGetValue(taskId, out var current)) operations.UnionWith(current);
            foreach (var operation in operations.ToArray()) operation.Cancel();
            return operations.ToArray();
        }
    }

    private void Finish(Operation operation)
    {
        lock (gate)
        {
            if (active.TryGetValue(operation.TaskId, out var operations))
            {
                operations.Remove(operation);
                if (operations.Count == 0) active.Remove(operation.TaskId);
            }
            operation.Complete();
        }
    }

    public void Resume(Guid taskId)
    {
        lock (gate) stopping.Remove(taskId);
    }

    // Separate from a user's Stop/Resume: disposal never clears a manual stop.
    public IDisposable HoldForSupplement(Guid taskId, out IReadOnlyList<Operation> operations)
    {
        lock (gate)
        {
            if (!supplementHolds.Add(taskId)) throw new InvalidOperationException("Дополнение задачи уже передаётся.");
            operations = active.TryGetValue(taskId, out var current) ? current.ToArray() : [];
            foreach (var operation in operations) operation.Cancel();
            return new SupplementHold(this, taskId);
        }
    }

    private sealed class SupplementHold(ProcessRunCancellation owner, Guid taskId) : IDisposable
    {
        public void Dispose() { lock (owner.gate) owner.supplementHolds.Remove(taskId); }
    }

    public sealed class Operation : IDisposable
    {
        private readonly ProcessRunCancellation owner;
        private readonly CancellationTokenSource source;
        private readonly TaskCompletionSource finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly HashSet<(string SessionId, string Directory)> sessions = [];
        private bool disposed;

        internal Operation(ProcessRunCancellation owner, Guid taskId, CancellationToken hostToken)
        {
            this.owner = owner;
            TaskId = taskId;
            source = CancellationTokenSource.CreateLinkedTokenSource(hostToken);
            Token = source.Token;
        }

        public Guid TaskId { get; }
        public CancellationToken Token { get; }
        public Task Finished => finished.Task;
        public void TrackSession(string sessionId, string directory)
        {
            lock (owner.gate) sessions.Add((sessionId, directory));
        }
        public IReadOnlyList<(string SessionId, string Directory)> Sessions
        {
            get { lock (owner.gate) return sessions.ToArray(); }
        }
        internal void Cancel() { if (!disposed) source.Cancel(); }
        internal void Complete()
        {
            if (disposed) return;
            disposed = true;
            source.Dispose();
            finished.TrySetResult();
        }
        public void Dispose() => owner.Finish(this);
    }
}
