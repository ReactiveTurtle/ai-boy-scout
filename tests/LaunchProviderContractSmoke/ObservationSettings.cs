using System.Collections.Concurrent;
using ModuleContracts.Plugins;

internal sealed class ObservationSettings : IPluginProjectSettings
{
    private readonly ConcurrentDictionary<string, byte> disabled = new(StringComparer.Ordinal);
    public Task<IReadOnlySet<string>> DisabledAsync(Guid projectId, CancellationToken token) =>
        Task.FromResult<IReadOnlySet<string>>(disabled.Keys.ToHashSet(StringComparer.Ordinal));
    public Task SetEnabledAsync(Guid projectId, string pluginId, bool enabled, CancellationToken token)
    {
        if (enabled) disabled.TryRemove(pluginId, out _); else disabled[pluginId] = 0;
        return Task.CompletedTask;
    }
}
