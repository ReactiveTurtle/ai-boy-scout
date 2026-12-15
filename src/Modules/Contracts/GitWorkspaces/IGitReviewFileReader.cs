namespace ModuleContracts.GitWorkspaces;

/// <summary>Fresh server-owned capture for a review comment, without generating other files' patches.
/// The snapshot contains one file and a selection-scoped version, not a full group version.</summary>
public interface IGitReviewFileReader
{
    Task<GitDiffSnapshot> ReadAsync(string repositoryPath, string directory, string comparison, string fileId,
        GitDiffVersion expectedVersion, int? contextLines, CancellationToken token);
}
