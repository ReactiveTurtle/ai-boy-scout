using ModuleContracts.Plugins;

namespace TodoGraph.Plugins.Host;

internal static class ApplicationLaunchCapabilityContracts
{
    internal static bool Allows(PluginManifest provider, PluginManifest engine, ProjectPluginCatalog state) =>
        provider.Exports.Contains(IsolatedExports.LaunchProvider, StringComparer.Ordinal) &&
        engine.Exports.Contains(IsolatedExports.LaunchEngine, StringComparer.Ordinal) &&
        (engine.Id == provider.Id || (provider.Dependencies ?? []).Contains(engine.Id, StringComparer.Ordinal)) &&
        state.Plugins.Any(item => item.Id == provider.Id && item.Enabled) &&
        state.Plugins.Any(item => item.Id == engine.Id && item.Enabled);
}
