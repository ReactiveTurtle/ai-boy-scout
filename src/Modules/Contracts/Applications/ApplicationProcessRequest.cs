namespace ModuleContracts.Applications;

/// <summary>Script in a verified worktree. StartAsync resolves ScriptPath inside the project's .todograph/launch;
/// StartPackageScriptAsync resolves it inside the host-owned installed package. OwnerId is a caller-owned runtime identity,
/// not permission to create/modify a task. No shell command or caller-selected package root is accepted.</summary>
public sealed record ApplicationProcessRequest(Guid ProjectId, Guid OwnerId, string WorktreePath, string Directory,
    string ScriptPath, int[] Ports, IReadOnlyDictionary<string, string>? Environment = null);
