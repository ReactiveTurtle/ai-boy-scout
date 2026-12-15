namespace GitWorkspaces.Persistence;

internal sealed class StoredGitCreation
{
    public long Sequence { get; set; }
    public Guid Id { get; set; }
    public string RepositoryKey { get; set; } = "";
    public string ConsumerReference { get; set; } = "";
    public Guid RequestId { get; set; }
    public string Branch { get; set; } = "";
    public string DirectoryName { get; set; } = "";
    public string WorktreePath { get; set; } = "";
    public string WorktreeKey { get; set; } = "";
    public string StartCommit { get; set; } = "";
    public string State { get; set; } = "Unconfirmed";
    public string? Message { get; set; }
    public long RecordedAt { get; set; }
    public long? ConfirmedAt { get; set; }
}

internal sealed class StoredGitCreationEvidence
{
    public string RepositoryKey { get; set; } = "";
    public string Kind { get; set; } = "";
    public string ResourceKey { get; set; } = "";
    public string Name { get; set; } = "";
    public Guid OperationId { get; set; }
}
