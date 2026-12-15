namespace TodoGraph.Infrastructure.Persistence.Entities;

public sealed class ProjectStageRuleVersionRecord
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid ProcessId { get; set; }
    public int Number { get; set; }
    public Guid CollectionId { get; set; }
    public int CollectionRevision { get; set; }
    public string InputFingerprint { get; set; } = "";
    public Guid RequestId { get; set; }
    public string ApprovalJson { get; set; } = "";
    public long CreatedAt { get; set; }
}

public sealed class ProjectStageRuleBindingRecord
{
    public Guid ProjectId { get; set; }
    public Guid ProcessId { get; set; }
    public Guid VersionId { get; set; }
    public int Revision { get; set; }
}
