using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace ModuleContracts.Plugins;

/// <summary>Trusted, in-process plugin ABI v1. This is NOT a security sandbox.</summary>
public interface ITodoGraphPlugin
{
    void ConfigureServices(IServiceCollection services);
    void MapEndpoints(IEndpointRouteBuilder endpoints);
}

public interface IPluginProjectContext
{
    Task<string> RepositoryAsync(Guid projectId, CancellationToken token);
    Task DemandIdleAsync(Guid projectId, string directory, CancellationToken token);
}

/// <summary>Host-owned project preferences. Missing preference means enabled; this is not a security sandbox.</summary>
public interface IPluginProjectSettings
{
    Task<IReadOnlySet<string>> DisabledAsync(Guid projectId, CancellationToken token);
    Task SetEnabledAsync(Guid projectId, string pluginId, bool enabled, CancellationToken token);
}

/// <summary>Installed package ownership, not a sandbox or a replacement for project enablement.</summary>
public interface IPluginProjectScope
{
    /// <summary>False for unknown packages and another project's package. Check project settings as well before background work.</summary>
    bool Allows(string pluginId, Guid projectId);
}

public interface IPluginTextAgent
{
    Task<string> SuggestAsync(Guid requestId, string directory, string model, string? variant, string context, string stateDirectory, CancellationToken token);
}

/// <summary>Authors the message for an explicitly requested automatic all-worktree commit.
/// The host, not an unrestricted model shell, validates and commits the pinned tree.</summary>
public interface IPluginCommitMessageAgent
{
    Task<string> ComposeAsync(Guid requestId, string directory, string model, string? variant, string context, string stateDirectory, CancellationToken token);
}

/// <summary>A terminal model failure, not an uncertain admission. A new proposal requires a new explicit human action.</summary>
public sealed class PluginTextFailureException(string message) : Exception(message);

public sealed record PluginContribution(string Slot, string Entry, string Element, int Order = 0)
{
    /// <summary>Human-readable title, required for worktree.tab. Kept outside the positional ABI.</summary>
    public string? Title { get; init; }
    /// <summary>Optional worktree.tab URL aliases. Host validates bounded syntax and refuses catalog conflicts.
    /// Not a permission grant; kept outside the positional constructor/Deconstruct ABI.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string[]? Aliases { get; init; }
    /// <summary>Optional presentation only, on repository.row-tags. Omit for required UI diagnostics.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool OptionalInformation { get; init; }
}
public sealed record PluginManifest(string Id, string Name, string Version, int ApiVersion, string? Assembly,
    IReadOnlyList<PluginContribution> Contributions, IReadOnlyList<string>? Dependencies = null)
{
    /// <summary>Author-declared release instant of this exact package version, in UTC. Not installation or file modification time; omitted for unknown legacy dates.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? ReleasedAt { get; init; }
    /// <summary>Необязательный упорядоченный список индикаторов launch-провайдера; до32 уникальных компонентов. Декларация не разрешает исполнение.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ModuleContracts.Applications.ApplicationLaunchPresentationEntry>? LaunchPresentation { get; init; }
    /// <summary>Command-only mode of the same launch catalog/binding. No engine/provider handle export.
    /// References are validated against this manifest's public API before code executes.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ModuleContracts.Applications.ApplicationLaunchCommands? LaunchCommands { get; init; }
    /// <summary>Optional local Material Symbols name for menu/catalog presentation. No URLs, HTML or permission semantics.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Icon { get; init; }
    /// <summary>Parser default is retained for UI-only metadata. Backend requires explicit isolated-v1; removed startup/root-DI loading is refused before DLL execution.</summary>
    public string RuntimeMode { get; init; } = "startup";
    /// <summary>Explicit isolated host capabilities, not permission grants. Supported IDs require host-owned typed proxies and generation leases.</summary>
    public IReadOnlyList<string> Exports { get; init; } = [];
    /// <summary>Optional declarative public API metadata; no permission grant. Host validates the bounded JSON declaration.
    /// Kept outside the positional constructor/Deconstruct ABI. Omit when no public API is declared.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public System.Text.Json.Nodes.JsonObject? Api { get; init; }
}
