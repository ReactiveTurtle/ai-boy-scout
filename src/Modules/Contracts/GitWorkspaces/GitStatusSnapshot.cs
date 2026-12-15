namespace ModuleContracts.GitWorkspaces;

public sealed record GitStatusSnapshot(
    string State,
    string? Message,
    string? WorktreePath,
    string? Branch,
    bool Detached,
    bool IsDirty,
    bool HasConflicts,
    string? Operation,
    string? OriginBaseRef,
    long? Ahead,
    long? Behind,
    DateTimeOffset? OriginFetchedAt,
    string? OriginError,
    DateTimeOffset ObservedAt);
