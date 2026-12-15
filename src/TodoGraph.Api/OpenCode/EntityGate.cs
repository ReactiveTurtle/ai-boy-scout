using System.Collections.Concurrent;

namespace TodoGraph.Api.OpenCode;

// Short keyed critical sections for independent task-coordination consumers.
public sealed class EntityGate
{
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> gates = new();

    public async Task<IDisposable> EnterAsync(Guid processId, CancellationToken token)
    {
        var gate = gates.GetOrAdd(processId, _ => new(1, 1));
        await gate.WaitAsync(token);
        return new Lease(gate);
    }

    private sealed class Lease(SemaphoreSlim gate) : IDisposable
    {
        public void Dispose() => gate.Release();
    }
}
