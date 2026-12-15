using ModuleContracts.Plugins;

namespace TodoGraph.Plugins.Host;

// Existing preference SDK, bound to the actual private consumer. Never grant a plugin
// another package's writable profile by trusting its pluginId argument.
internal sealed class IsolatedPluginAiProfiles(IsolatedHostScope scope, string caller) : IPluginAiProfiles
{
    public Task<PluginAiProfile> ReadAsync(Guid projectId, string pluginId, string purpose, string? directory, CancellationToken token)
    {
        Demand(pluginId); return scope.Resolve<IPluginAiProfiles>().ReadAsync(projectId, caller, purpose, directory, token);
    }
    public Task<PluginAiProfile> WriteAsync(Guid projectId, string pluginId, string purpose, string? directory, AiProfile? profile, long expectedRevision, CancellationToken token)
    {
        Demand(pluginId); return scope.Resolve<IPluginAiProfiles>().WriteAsync(projectId, caller, purpose, directory, profile, expectedRevision, token);
    }
    private void Demand(string pluginId)
    {
        if (!string.Equals(pluginId, caller, StringComparison.Ordinal)) throw new UnauthorizedAccessException("AI profile belongs to another plugin. Use the actual caller's profile.");
    }
}
