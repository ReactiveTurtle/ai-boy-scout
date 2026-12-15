using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Applications;

namespace TodoGraph.Plugins.Host;

// The caller owns this handle; no second process registry. Provider-scoped dependencies live until Dispose.
internal sealed class ScopedLaunchProcess(IManagedApplicationProcess process, AsyncServiceScope scope) : IManagedApplicationProcess
{
    private int disposed;
    public ApplicationProcessSnapshot Read() => process.Read();
    public Task<ApplicationProbeResult> CheckHttpAsync(ApplicationHttpProbe probe, CancellationToken token) => process.CheckHttpAsync(probe, token);
    public void Stop() => process.Stop();
    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        try { process.Dispose(); }
        finally { scope.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }
}
