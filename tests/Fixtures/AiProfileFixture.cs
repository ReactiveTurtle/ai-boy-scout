using ModuleContracts.Plugins;

/// <summary>Inert preference fixture for plugin-only hosts without TodoGraph storage/catalog.
/// Production persistence/CAS/catalog guards are tested independently by ProjectAiProfilesSmoke.</summary>
public sealed class AiProfileFixture(AiProfile? baseline = null) : IPluginAiProfiles
{
    private readonly Dictionary<(Guid Project, string Plugin, string Purpose, string Directory), (AiProfile? Profile, long Revision)> rows = [];
    private readonly object gate = new();
    public Task<PluginAiProfile> ReadAsync(Guid projectId, string pluginId, string purpose, string? directory, CancellationToken token)
    {
        lock (gate)
        {
            var address = directory ?? "";
            rows.TryGetValue((projectId, pluginId, purpose, address), out var exact);
            rows.TryGetValue((projectId, pluginId, purpose, ""), out var parent);
            var profile = exact.Profile ?? parent.Profile ?? baseline;
            return Task.FromResult(new PluginAiProfile(profile, exact.Profile is not null ? address == "" ? "case" : "worktree" : parent.Profile is not null ? "case" : profile is not null ? "project" : "unset", exact.Profile is not null, exact.Revision));
        }
    }
    public Task<PluginAiProfile> WriteAsync(Guid projectId, string pluginId, string purpose, string? directory, AiProfile? profile, long expectedRevision, CancellationToken token)
    {
        lock (gate)
        {
            var key = (projectId, pluginId, purpose, directory ?? ""); rows.TryGetValue(key, out var current);
            if (current.Revision != expectedRevision) throw new InvalidOperationException("Fixture revision conflict");
            rows[key] = (profile, current.Revision + 1);
            return ReadAsync(projectId, pluginId, purpose, directory, token);
        }
    }
}
