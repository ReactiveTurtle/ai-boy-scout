using ModuleContracts.Applications;

namespace TodoGraph.Plugins.Host;

internal sealed class IsolatedLaunchProvider(string id, IsolatedPluginRuntime runtime) : IApplicationLaunchProvider
{
    public string PluginId => id;
    public bool SupportsIndependentComponents => runtime.ProviderSupportsIndependentComponents(id);
    public IReadOnlyList<ApplicationComponentAction> ComponentActions => runtime.ProviderComponentActions(id);
    public Task<IManagedApplicationProcess> StartAsync(ApplicationServiceLaunchRequest request, CancellationToken token) => runtime.StartProviderAsync(id, request, token);
    public Task<IManagedApplicationProcess> StartActionAsync(ApplicationComponentActionRequest request, CancellationToken token) => runtime.StartProviderActionAsync(id, request, token);
    public Task<ApplicationLaunchRecoveryCheck> CheckRecoveryAsync(ApplicationServiceLaunchRequest request, CancellationToken token) => runtime.CheckProviderRecoveryAsync(id, request, token);
}
