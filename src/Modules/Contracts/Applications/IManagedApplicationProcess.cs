namespace ModuleContracts.Applications;

/// <summary>Handle to exactly one owned Job and all descendants. Dispose closes the Job and terminates its processes.</summary>
public interface IManagedApplicationProcess : IDisposable
{
    ApplicationProcessSnapshot Read();
    Task<ApplicationProbeResult> CheckHttpAsync(ApplicationHttpProbe probe, CancellationToken token);
    void Stop();
}
