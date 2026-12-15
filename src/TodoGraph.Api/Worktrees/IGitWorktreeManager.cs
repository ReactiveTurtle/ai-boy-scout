namespace TodoGraph.Api.Worktrees;

public sealed record GitWorktreeDetails(string Path, string Branch, string ParentBranch);

public interface IGitWorktreeManager
{
    Task<GitWorktreeDetails> CreateAsync(
        string repositoryPath,
        string taskNumber,
        string parentBranch,
        CancellationToken cancellationToken);
}
