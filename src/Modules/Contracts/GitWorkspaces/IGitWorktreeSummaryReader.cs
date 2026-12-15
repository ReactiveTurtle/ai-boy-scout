namespace ModuleContracts.GitWorkspaces;

/// <summary>Repository inventory with bounded, read-only per-worktree observations. Counts use actual local upstream refs, never an inferred origin base.</summary>
public interface IGitWorktreeSummaryReader
{
    Task<GitWorktreeListing> ReadAsync(string repositoryPath, CancellationToken token);

    /// <summary>Observe one registered root without reading other worktrees' status. No retained cache.
    /// The default preserves compatibility for existing implementations; the built-in host overrides it with a targeted read.</summary>
    async Task<GitWorktreeListEntry> ReadWorktreeAsync(string repositoryPath, string directory, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(directory)) throw new ArgumentException("Нужен абсолютный корень worktree.");
        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return (await ReadAsync(repositoryPath, token)).Worktrees.SingleOrDefault(row =>
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(row.Path)).Equals(path, comparison))
            ?? throw new ArgumentException("Путь не зарегистрирован в репозитории.");
    }
}

public sealed record GitWorktreeListing(string RepositoryPath, DateTimeOffset ObservedAt, IReadOnlyList<GitWorktreeListEntry> Worktrees);
public sealed record GitWorktreeListEntry(string Path, bool Exists, string? Head, string? Branch, bool IsMainWorktree,
    bool Locked, bool Prunable, GitWorktreeSummary Summary);
public sealed record GitWorktreeSummary(string State, string? Message, bool? Accessible, bool? IsDirty,
    int? ChangedFileCount, bool? HasConflicts, string? Upstream, string UpstreamState,
    long? Ahead, long? Behind, DateTimeOffset? LastCommitAt, DateTimeOffset ObservedAt);
