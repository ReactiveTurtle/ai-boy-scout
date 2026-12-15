using System.Threading.RateLimiting;

namespace TodoGraph.BoyScoutPlugin;

// One owner-wide instance per generation, shared by HTTP and the managed worker.
// Framework limiters provide finite FIFO waiting and cancellation, not per-request semaphores.
internal sealed class ScoutResources : IDisposable
{
    private readonly ConcurrencyLimiter io = new(new() { PermitLimit = 1, QueueLimit = 16, QueueProcessingOrder = QueueProcessingOrder.OldestFirst });
    private readonly ConcurrencyLimiter network = new(new() { PermitLimit = 2, QueueLimit = 16, QueueProcessingOrder = QueueProcessingOrder.OldestFirst });
    internal Task<RateLimitLease> Io(CancellationToken token) => Enter(io, token);
    internal Task<RateLimitLease> Network(CancellationToken token) => Enter(network, token);
    private static async Task<RateLimitLease> Enter(ConcurrencyLimiter limiter, CancellationToken token)
    {
        var lease = await limiter.AcquireAsync(1, token);
        if (lease.IsAcquired) return lease;
        lease.Dispose(); throw new IOException("Очередь ресурсов Boy Scout заполнена (16 ожидающих). Исходный ввод сохранён; повторите чтение/сверьте прежнюю квитанцию.");
    }
    public void Dispose() { io.Dispose(); network.Dispose(); }
}
