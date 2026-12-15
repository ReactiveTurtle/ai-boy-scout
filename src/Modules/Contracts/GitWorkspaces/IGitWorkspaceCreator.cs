namespace ModuleContracts.GitWorkspaces;

/// <summary>Creates one NEW branch and linked worktree from an explicit full commit SHA.
/// Calls require an authorized adapter and trusted repository checkout filters. Never fetches, overwrites,
/// changes an existing checkout, assigns upstream, or automatically retries an unconfirmed Git mutation.</summary>
public interface IGitWorkspaceCreator
{
    Task<GitWorkspaceCreation> CreateAsync(string repositoryPath, string consumerReference, CreateGitWorkspace request, CancellationToken token);
    Task<GitWorkspaceCreation?> ReadAsync(string repositoryPath, string consumerReference, Guid requestId, CancellationToken token);
    Task<GitWorkspaceCreationHistory> HistoryAsync(string repositoryPath, string consumerReference, long after, CancellationToken token);
    /// <summary>Read-only inspection of an original failed creation; never adopts or mutates Git.</summary>
    Task<GitWorkspaceRecoveryStatus> InspectRecoveryAsync(string repositoryPath, string consumerReference, Guid requestId, CancellationToken token) =>
        Task.FromException<GitWorkspaceRecoveryStatus>(new NotSupportedException("Этот исполнитель не поддерживает восстановление создания."));
    /// <summary>Explicit human-authorized recovery of the ORIGINAL intent, not a new creation.
    /// Only an unchanged original branch and an absent/unregistered destination are eligible.
    /// A recoveryRequestId is durable and must not be replaced after an uncertain recovery.</summary>
    Task<GitWorkspaceCreation> RecoverAsync(string repositoryPath, string consumerReference, Guid requestId, Guid recoveryRequestId, CancellationToken token) =>
        Task.FromException<GitWorkspaceCreation>(new NotSupportedException("Этот исполнитель не поддерживает восстановление создания."));
}

public sealed record CreateGitWorkspace(Guid RequestId, string Branch, string DirectoryName, string StartCommit);

/// <summary>Completed confirms a historical creation, NOT the present identity/ownership of a mutable ref/path.
/// Unconfirmed may be in progress or interrupted. Uncertain must be inspected, never auto-retried.</summary>
public sealed record GitWorkspaceCreation(Guid OperationId, Guid RequestId, string State, string? Message,
    string Branch, string WorktreePath, string StartCommit, DateTimeOffset RecordedAt, DateTimeOffset? ConfirmedAt);

public sealed record GitWorkspaceCreationHistory(IReadOnlyList<GitWorkspaceCreation> Items, long? NextAfter);
public sealed record GitWorkspaceRecoveryStatus(GitWorkspaceCreation Creation, bool CanRecover, string? Reason, Guid? RecoveryRequestId);

public sealed record GitResourceCreationEvidence(Guid OperationId, string Creator, string InitialCommit,
    DateTimeOffset ConfirmedAt, bool ForCurrentConsumer);

public sealed class GitCreationUnavailableException(string message, Exception innerException) : Exception(message, innerException);
