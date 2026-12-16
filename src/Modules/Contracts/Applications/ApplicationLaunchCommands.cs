namespace ModuleContracts.Applications;

/// <summary>Inert references to this owner's declared public operations, not a process runtime,
/// installed caller authority or consent. Native UUIDs/results remain with the command owner.</summary>
public sealed record ApplicationLaunchCommands(string Contract, string ApiContractVersion, string ResultContract,
    string Start, string Stop, string Status, string Observations)
{
    public const string ContractId = "application-launch-commands-v1";
    public IReadOnlyList<ApplicationLaunchCommandAction> Actions { get; init; } = Array.Empty<ApplicationLaunchCommandAction>();
}

/// <summary>One explicit finite component action, reconciled by its ORIGINAL operation UUID.
/// Command is a project POST; Status is a worktree GET. No implicit restart or cancellation.</summary>
public sealed record ApplicationLaunchCommandAction(string Id, string Component, string Title, string Description,
    string Contract, string Command, string Status);
