namespace ModuleContracts.GitWorkspaces;

public sealed record GitDiffSnapshot(
    string State, string? Message, string? Warning, string? BaseRef, string? BaseCommit,
    DateTimeOffset? OriginFetchedAt, DateTimeOffset CapturedAt, IReadOnlyList<GitDiffFile> Files)
{
    public GitDiffVersion? Version { get; init; }
    public string Comparison { get; init; } = "Base";
    public string? HeadCommit { get; init; }
    public string? ParentTip { get; init; }
    public string? ParentDetection { get; init; }
    public IReadOnlyList<string> ParentCandidates { get; init; } = [];
}

public sealed record GitDiffFile(string Id, string Path, string? OldPath, string Status, string Source,
    string Kind, string? Message, string? Patch)
{
    public GitDiffVersion? Version { get; init; }
}

/// <summary>Opaque comparison evidence, not approval or authorization. ContentFingerprint covers observed
/// bytes/link targets/absence; MetadataOnly cannot prove unchanged content (large files/submodules).
/// Even ContentFingerprint does not mean that unavailable/binary code was rendered or reviewed.</summary>
public sealed record GitDiffVersion(string Id, string Kind);
