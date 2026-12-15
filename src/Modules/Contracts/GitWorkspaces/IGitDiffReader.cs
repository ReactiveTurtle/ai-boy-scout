namespace ModuleContracts.GitWorkspaces;

/// <summary>Compares committed and current worktree content directly with local origin/parentBranch.
/// Explicit fetch may refresh that ref. A missing base is never replaced with main or merge-base.
/// Limits and unavailable content are explicit in the snapshot; this grants no Git mutation capability.
/// Ready snapshots include opaque scope/base/content version evidence; MetadataOnly is not content identity.
/// Non-Ready snapshots have no version. CapturedAt and fetch freshness are not content versions.</summary>
public interface IGitDiffReader
{
    Task<GitDiffSnapshot> ReadAsync(string repositoryPath, string? directory, string? parentBranch,
        bool fetchOrigin, CancellationToken token);
}
