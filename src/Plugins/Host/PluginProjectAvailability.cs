using ModuleContracts.Plugins;

namespace TodoGraph.Plugins.Host;

internal sealed class PluginProjectAvailability(PluginCatalog catalog, IPluginProjectSettings settings) : IPluginProjectAvailability
{
    public async Task<bool> EnabledAsync(string pluginId, Guid projectId, CancellationToken token) =>
        (await catalog.ProjectCatalog(projectId, settings, token)).Plugins.Any(item => item.Id == pluginId && item.Enabled);
}
