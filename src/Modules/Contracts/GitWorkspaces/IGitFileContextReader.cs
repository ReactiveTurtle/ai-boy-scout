namespace ModuleContracts.GitWorkspaces;

/// <summary>Additional native unified context for an already observed file. The canonical version/snapshot never changes just to show more lines.</summary>
public interface IGitFileContextReader
{
    Task<GitFileContext> ReadAsync(string repositoryPath, string directory, string comparison, string fileId,
        GitDiffVersion expectedVersion, int contextLines, CancellationToken token);
}
public sealed record GitFileContext(string Comparison, string FileId, GitDiffVersion Version, int ContextLines, string Patch, bool Complete);
public sealed class GitFileContextChangedException(string message) : InvalidOperationException(message);
