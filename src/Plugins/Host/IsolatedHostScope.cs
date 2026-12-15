using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Plugins;

namespace TodoGraph.Plugins.Host;

// Explicit contract bridges, not a generic fallback to arbitrary host services. The private scope owns
// one host scope; forwarding interfaces do not cause DI to dispose the same host object twice.
internal sealed class IsolatedHostScope(IServiceScopeFactory factory) : IAsyncDisposable
{
    private readonly AsyncServiceScope scope = factory.CreateAsyncScope();
    internal T Resolve<T>() where T : notnull => scope.ServiceProvider.GetService<T>() ??
        throw new InvalidOperationException("Host capability " + typeof(T).Name + " не подключена. Требуется поддержанное подключение/обновление host; прямого provider или IServiceProvider fallback нет.");
    public ValueTask DisposeAsync() => scope.DisposeAsync();
}

internal sealed class IsolatedProjectContext(IsolatedHostScope scope) : IPluginProjectContext
{
    public Task<string> RepositoryAsync(Guid projectId, CancellationToken token) => scope.Resolve<IPluginProjectContext>().RepositoryAsync(projectId, token);
    public Task DemandIdleAsync(Guid projectId, string directory, CancellationToken token) => scope.Resolve<IPluginProjectContext>().DemandIdleAsync(projectId, directory, token);
}

internal sealed class IsolatedProjectSettings(IsolatedHostScope scope) : IPluginProjectSettings
{
    public Task<IReadOnlySet<string>> DisabledAsync(Guid projectId, CancellationToken token) => scope.Resolve<IPluginProjectSettings>().DisabledAsync(projectId, token);
    public Task SetEnabledAsync(Guid projectId, string pluginId, bool enabled, CancellationToken token) => scope.Resolve<IPluginProjectSettings>().SetEnabledAsync(projectId, pluginId, enabled, token);
}

internal sealed class IsolatedProjectScope(PluginCatalog catalog) : IPluginProjectScope
{
    public bool Allows(string pluginId, Guid projectId) => catalog.Allows(pluginId, projectId);
}

internal sealed class IsolatedProjectAvailability(IsolatedHostScope scope) : IPluginProjectAvailability
{
    public Task<bool> EnabledAsync(string pluginId, Guid projectId, CancellationToken token) => scope.Resolve<IPluginProjectAvailability>().EnabledAsync(pluginId, projectId, token);
}
