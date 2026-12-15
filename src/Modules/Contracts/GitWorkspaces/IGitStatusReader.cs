namespace ModuleContracts.GitWorkspaces;

/// <summary>Reads an explicitly selected linked worktree in the specified repository.
/// GET-style reads never fetch. Explicit fetch updates only the origin base ref, not HEAD/index/files.
/// The caller owns task/project authorization; this contract has no TodoGraph entities.</summary>
public interface IGitStatusReader
{
    Task<GitStatusSnapshot> ReadAsync(string repositoryPath, string? directory, string? parentBranch,
        bool fetchOrigin, CancellationToken token);
}
