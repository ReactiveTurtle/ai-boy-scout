namespace ModuleContracts.GitWorkspaces;

/// <summary>Fresh identity of a registered linked worktree, without status/diff/fetch or file inventories.
/// Ready confirms only repository/root/registration/HEAD/branch, not cleanliness, readiness or permission to execute.</summary>
public interface IGitWorktreeIdentityReader
{
    Task<GitWorktreeIdentity> ReadAsync(string repositoryPath, string directory, CancellationToken token);
}

public sealed record GitWorktreeIdentity(string State, string? Message, string? Directory, string? Branch, DateTimeOffset ObservedAt);
