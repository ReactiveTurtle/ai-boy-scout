namespace ModuleContracts.GitWorkspaces;

/// <summary>Read-only repository-wide linked-worktree membership, without status/diff/fetch,
/// file inventories, branch readiness or permission to execute. The authorized caller supplies
/// a repository root and still enforces project ownership, enablement and freshness before use.
/// Concurrent reads of the same normalized root share one bounded operation; cancelling one
/// observer does not cancel others. No completed result is cached. Unsupported/replaced metadata
/// is Unavailable, never a confirmed empty listing. This is an observation, not an atomic path lease.</summary>
public interface IGitWorktreeMembershipReader
{
    Task<GitWorktreeMembershipSnapshot> ReadAsync(string repositoryPath, CancellationToken token);
}

/// <summary>Ready means the inventory was read, not that every entry is usable.
/// Only an entry with State=Ready confirms an existing linked worktree at ObservedAt.
/// Unavailable has no successful timestamp and must not clear the consumer's last-good data.</summary>
public sealed record GitWorktreeMembershipSnapshot(string RepositoryPath, string State, string? Message,
    DateTimeOffset? ObservedAt, IReadOnlyList<GitWorktreeMembership> Worktrees);

/// <summary>MainWorktree is explicitly not a linked worktree; Unavailable preserves the registered
/// path but does not confirm membership. Neither this snapshot nor its age authorizes Start/Stop.</summary>
public sealed record GitWorktreeMembership(string Directory, string State, string? Message);
