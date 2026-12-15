namespace ModuleContracts.GitWorkspaces;

/// <summary>Read a registered worktree, including the primary checkout, independently of tasks/processes.
/// The authorized caller supplies the repository and directory. Local changes require no origin/base.
/// Never switches Git or creates associations. The explicit-base methods remain for existing consumers.</summary>
public interface IGitWorktreeReader
{
    Task<GitStatusSnapshot> ReadStatusAsync(string repositoryPath, string directory, string? baseBranch, bool fetchOrigin, CancellationToken token);
    Task<GitDiffSnapshot> ReadDiffAsync(string repositoryPath, string directory, string? baseBranch, bool fetchOrigin, CancellationToken token);
    Task<GitDiffSnapshot> ReadChangesAsync(string repositoryPath, string directory, string comparison, CancellationToken token);
}
