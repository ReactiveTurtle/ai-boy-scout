namespace ModuleContracts.Plugins;

/// <summary>A model/variant pair. Empty variant means the selected model's own default, never another model.</summary>
public sealed record AiProfile(string Model, string Variant);
public sealed record ProjectAiDefaults(AiProfile? Profile, long Revision);
public sealed record PluginAiProfile(AiProfile? Profile, string Source, bool HasOverride, long Revision);

/// <summary>Read-only project baseline for every plugin. Does not start work or change existing sessions.</summary>
public interface IProjectAiDefaults
{
    Task<ProjectAiDefaults> ReadAsync(Guid projectId, CancellationToken token);
}

/// <summary>Durable plugin-owned case preferences in host storage. Checks project ownership and enablement.
/// Resolve only before a NEW intent; recovery must replay its original pinned pair.</summary>
public interface IPluginAiProfiles
{
    Task<PluginAiProfile> ReadAsync(Guid projectId, string pluginId, string purpose, string? directory, CancellationToken token);
    Task<PluginAiProfile> WriteAsync(Guid projectId, string pluginId, string purpose, string? directory,
        AiProfile? profile, long expectedRevision, CancellationToken token);
}

public sealed record WriteAiProfile(AiProfile? Profile, long ExpectedRevision);

/// <summary>Effective host check: loaded package, ownership, project enablement and dependencies.</summary>
public interface IPluginProjectAvailability
{
    Task<bool> EnabledAsync(string pluginId, Guid projectId, CancellationToken token);
}

public static class ProjectAiProfileGuide
{
    public const string Instructions = "Project AI defaults: the host owns the persistent model/variant baseline at GET /api/projects/{projectId}/ai/defaults and read-only IProjectAiDefaults.ReadAsync. Plugins own independent overrides keyed by project/pluginId/purpose/optional absolute directory, backed by host storage. Use GET/PUT /api/plugins/{pluginId}/projects/{projectId}/ai-profiles/{purpose}?directory=... or IPluginAiProfiles.ReadAsync/WriteAsync; writes require {profile:{model,variant},expectedRevision}, profile:null resets to inheritance. Resolve worktree override, then case override, then project baseline; the pair is atomic. Reuse src/Plugins/UI/ai-profile.mjs (tg-ai-profile address={projectId,pluginId,purpose,directory}, profilechange.ready) or src/ui/ai-profile-controller.ts, rather than a private browser-only default. Never write on load or start AI when restoring. A profile selection or preference save is not authorization to start work, switch an active session, or change project defaults. Recovery replays the original pinned model/variant/request ID. Preserve drafts and unavailable profiles; no automatic replacement. HTTP/SDK enforce plugin ownership, enablement and dependencies; a 403/404 or unsupported host is a blocker to explain with settings/retry or a separately approved capability change, never a shell/DB/legacy bypass. See docs/project-ai-profiles.md before implementing an AI consumer.";
}
