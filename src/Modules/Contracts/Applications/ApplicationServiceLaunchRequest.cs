using System.Text.Json.Serialization;

namespace ModuleContracts.Applications;

/// <summary>One saved service and an exact host-owned context. No commands, domain objects or authorization token.
/// Collections are a detached read-only snapshot; SelectedComponents is canonical, or null for a legacy full launch.</summary>
public sealed record ApplicationServiceLaunchRequest(Guid ProjectId, Guid OwnerId, string OwnerLabel, string WorktreePath,
    string ProfileVersion, string ServiceName, string Directory, string ScriptPath, IReadOnlyList<int> Ports,
    IReadOnlyList<string>? SelectedComponents)
{
    /// <summary>Exact opt-in service/component identity; null retains the whole-launch ABI.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ComponentName { get; init; }
}
