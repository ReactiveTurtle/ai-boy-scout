using ModuleContracts.Applications;

namespace IsolatedRuntimeFixture;

internal sealed class FixtureLaunchProvider(IApplicationLaunchEngine engine) : IApplicationLaunchProvider
{
    public string PluginId => LocalState.PluginId;
    public async Task<IManagedApplicationProcess> StartAsync(ApplicationServiceLaunchRequest request, CancellationToken token)
    {
        await Task.Yield();
        var process = await engine.StartAsync(new(request.ProjectId, request.OwnerId, request.WorktreePath, request.Directory, request.ScriptPath, request.Ports.ToArray()), token);
        return new ProviderProcess(process);
    }
    private sealed class ProviderProcess(IManagedApplicationProcess owned) : IManagedApplicationProcess
    {
        public ApplicationProcessSnapshot Read() => owned.Read();
        public Task<ApplicationProbeResult> CheckHttpAsync(ApplicationHttpProbe probe, CancellationToken token) => owned.CheckHttpAsync(probe, token);
        public void Stop() => owned.Stop();
        public void Dispose() => owned.Dispose();
    }
}
