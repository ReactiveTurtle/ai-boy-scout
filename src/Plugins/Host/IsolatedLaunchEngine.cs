using ModuleContracts.Applications;

namespace TodoGraph.Plugins.Host;

internal sealed class IsolatedLaunchEngine(string id, IsolatedPluginRuntime runtime) : IApplicationLaunchEngine
{
    public bool Supported => runtime.LaunchEngineCapabilities(id)?.Supported == true;
    public bool SupportsPackageScripts => runtime.LaunchEngineCapabilities(id)?.PackageScripts == true;
    public Task<IManagedApplicationProcess> StartAsync(ApplicationProcessRequest request, CancellationToken token) => runtime.StartApplicationAsync(id, null, request, token);
    public Task<IManagedApplicationProcess> StartPackageScriptAsync(string pluginId, ApplicationProcessRequest request, CancellationToken token) => runtime.StartApplicationAsync(id, pluginId, request, token);
}

internal sealed record IsolatedLaunchCapabilities(bool Supported, bool PackageScripts);

// This is the one deliberate cross-boundary reference: it is covered by a generation lease
// until the caller disposes its handle, including every asynchronous probe in progress.
internal sealed class IsolatedManagedProcess(IManagedApplicationProcess owned, IsolatedExportLease ownedLease, Action<IsolatedManagedProcess> released) : IManagedApplicationProcess
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private IManagedApplicationProcess? process = owned;
    private IsolatedExportLease? lease = ownedLease;
    public ApplicationProcessSnapshot Read()
    {
        gate.Wait(); IsolatedGuardOutcome? error = null; ApplicationProcessSnapshot? result = null;
        try { ObjectDisposedException.ThrowIf(process is null, this); result = process.Read(); }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException) { error = IsolatedGuardOutcome.Failure(exception); }
        finally { gate.Release(); }
        error?.DemandSuccess(CancellationToken.None); return result!;
    }
    public async Task<ApplicationProbeResult> CheckHttpAsync(ApplicationHttpProbe probe, CancellationToken token)
    {
        await gate.WaitAsync(token); IsolatedGuardOutcome? error = null; ApplicationProbeResult? result = null;
        try { ObjectDisposedException.ThrowIf(process is null, this); result = await process.CheckHttpAsync(probe, token); }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException) { error = IsolatedGuardOutcome.Failure(exception); }
        finally { gate.Release(); }
        error?.DemandSuccess(token); return result!;
    }
    public void Stop()
    {
        gate.Wait(); IsolatedGuardOutcome? error = null;
        try { ObjectDisposedException.ThrowIf(process is null, this); process.Stop(); }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException) { error = IsolatedGuardOutcome.Failure(exception); }
        finally { gate.Release(); }
        error?.DemandSuccess(CancellationToken.None);
    }
    public void Dispose()
    {
        gate.Wait(); IsolatedGuardOutcome? error = null;
        try
        {
            try { process?.Dispose(); }
            finally
            {
                process = null;
                try { lease?.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
                finally { lease = null; released(this); }
            }
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException) { error = IsolatedGuardOutcome.Failure(exception); }
        finally { gate.Release(); }
        error?.DemandSuccess(CancellationToken.None);
    }
}
