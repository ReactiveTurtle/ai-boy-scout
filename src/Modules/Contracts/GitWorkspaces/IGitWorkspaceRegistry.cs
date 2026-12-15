namespace ModuleContracts.GitWorkspaces;

/// <summary>Registry of existing local Git resources. No method creates or modifies Git objects.
/// consumerReference is an opaque identifier supplied by an authorized adapter, not an authorization grant.
/// Connection records prove only a past observation/connection, never who created a Git object or permission to delete it.</summary>
public interface IGitWorkspaceRegistry
{
    Task<GitRegistrySnapshot> ReadAsync(string repositoryPath, string consumerReference, CancellationToken token);
    Task<GitResourceConnection> ConnectAsync(string repositoryPath, string consumerReference,
        ConnectGitResource request, CancellationToken token);
    Task<GitConnectionHistory> HistoryAsync(string repositoryPath, string consumerReference, long after, CancellationToken token);
}

public sealed record ConnectGitResource(Guid RequestId, string Kind, string Name);

public sealed record GitResourceConnection(Guid Id, string Kind, string Name, string Relationship,
    string CreationOrigin, string? ObservedHead, DateTimeOffset ConnectedAt);

public sealed record GitRegistryResource(string Kind, string Name, bool Exists, string? Head, string? Branch,
    bool IsMainWorktree, bool Locked, bool Prunable, string CreationOrigin, GitResourceConnection? Connection,
    GitResourceCreationEvidence? Creation = null);

public sealed record GitRegistrySnapshot(string RepositoryPath, DateTimeOffset ObservedAt, IReadOnlyList<GitRegistryResource> Resources);

public sealed record GitConnectionEvent(long Sequence, Guid RequestId, Guid ConnectionId,
    string Kind, string Name, DateTimeOffset RecordedAt);

public sealed record GitConnectionHistory(IReadOnlyList<GitConnectionEvent> Events, long? NextAfter);

public sealed class GitRegistryUnavailableException(string message, Exception innerException) : Exception(message, innerException);
