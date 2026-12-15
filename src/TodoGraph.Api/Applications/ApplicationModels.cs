using System.Text.Json.Serialization;

namespace TodoGraph.Api.Applications;

public sealed record ApplicationServiceProfile(string Name, string Directory, string Command, int[] Ports)
{
    public string? ScriptPath { get; init; }
}
public sealed record ApplicationProfileFile(string Path, string Content)
{
    public string? StoragePath { get; init; }
}
public sealed record ApplicationLaunchComponent(string Name, string[] Requires);
public sealed record StartTaskApplicationRequest(string[]? Components);
public sealed record ApplicationProfile(ApplicationServiceProfile[] Services)
{
    public string Version { get; init; } = string.Empty;
    public DateTimeOffset? GeneratedAt { get; init; }
    public string? GenerationSummary { get; init; }
    public string? GenerationModel { get; init; }
    public Guid? PreparationId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool UsesProjectLaunchLock { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IndependentComponents { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ApplicationLaunchComponent[]? StartComponents { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ApplicationProfileFile[]? Files { get; init; }
}
public sealed record ApplicationPortOwner(int Pid, string? Name);
public sealed record ApplicationPortStatus(int Port, string State, ApplicationPortOwner[] Owners);
public sealed record ApplicationPortStopTarget(string Id, string Kind, string Name, int[] Ports, int[] ProcessIds,
    Guid? TaskId, string? TaskLabel, string? WorktreePath, string ApplicationPath);
public sealed record ApplicationPortStopBlocked(int Port, int Pid, string? Name, string Reason);
public sealed record ApplicationPortStopPlan(Guid ConfirmationId, DateTimeOffset ExpiresAt, string Warning,
    ApplicationPortStopTarget[] Targets, ApplicationPortStopBlocked[] Blocked);
public sealed record ConfirmApplicationPortStop(Guid ConfirmationId, bool Confirmed);
public sealed record ApplicationServiceStatus(string Name, string Directory, string Command, string State,
    int? Pid, int[] ProcessIds, int? ExitCode, string? Error, ApplicationPortStatus[] Ports, string[] Output)
{
    public string? ScriptPath { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public DateTimeOffset? StartedAt { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? InstanceId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? LastOperationId { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool CanStart { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool CanStop { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? StartDisabledReason { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? StopDisabledReason { get; init; }
    public ApplicationComponentActionView[] Actions { get; init; } = [];
}
public sealed record TaskApplicationStatus(ApplicationProfile Profile, string? WorktreePath, bool Supported,
    bool CanStart, bool CanStop, string? StartDisabledReason, ApplicationServiceStatus[] Services,
    DateTimeOffset ObservedAt)
{
    public IReadOnlyList<ModuleContracts.Applications.ApplicationLaunchPresentationEntry> LaunchPresentation { get; init; } = [];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool IndependentComponents { get; init; }
    public Guid ProjectId { get; init; }
    public Guid TaskId { get; init; }
    public string TaskLabel { get; init; } = string.Empty;
    public bool CanWaitForProjectLaunch { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string[]? SelectedComponents { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ApplicationPanelView? Panel { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ApplicationPresetOrigin? LaunchPreset { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Guid? InstanceId { get; init; }
}
