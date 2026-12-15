namespace ModuleContracts.GitWorkspaces;

/// <summary>Read-only parent identity using the same local-history heuristic as Parent Diff,
/// without generating file inventories or patches. No cache, fetch, upstream/main fallback or Git writes.</summary>
public interface IGitParentMetadataReader
{
    Task<GitParentMetadataSnapshot> ReadAsync(string repositoryPath, string directory, CancellationToken token);
}

public sealed record GitParentMetadataSnapshot(string State, string? Message, string? ParentRef,
    string? ParentTip, string? HeadCommit);
