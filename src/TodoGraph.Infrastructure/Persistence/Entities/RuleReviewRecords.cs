namespace TodoGraph.Infrastructure.Persistence.Entities;

public sealed class ProjectRuleSetRecord
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public int Version { get; set; }
    public string RulesJson { get; set; } = "[]";
    public string SourcesJson { get; set; } = "[]";
    public bool EmptySetApproved { get; set; }
    public DateTimeOffset ApprovedAt { get; set; }
}

public sealed class ProjectRuleReviewPolicyRecord
{
    public Guid ProjectId { get; set; }
    public int Revision { get; set; }
    public bool Enabled { get; set; }
    public Guid RuleSetId { get; set; }
    public string BindingJson { get; set; } = "";
    public string Model { get; set; } = "";
    public string? Variant { get; set; }
    public string InputPathsJson { get; set; } = "[]";
}

public sealed class TaskRuleReviewRecord
{
    public Guid TaskId { get; set; }
    public Guid ProjectId { get; set; }
    public Guid RuleSetId { get; set; }
    public string BindingJson { get; set; } = "";
    public string Model { get; set; } = "";
    public string? Variant { get; set; }
    public string InputPathsJson { get; set; } = "[]";
    public Guid? CurrentGenerationId { get; set; }
    public int Revision { get; set; }
    public string? Error { get; set; }
}

public sealed class RuleReviewGenerationRecord
{
    public Guid Id { get; set; }
    public Guid TaskId { get; set; }
    public Guid RuleSetId { get; set; }
    public Guid RunId { get; set; }
    public int Number { get; set; }
    public int Revision { get; set; }
    public string Fingerprint { get; set; } = "";
    public string SnapshotJson { get; set; } = "";
    public string AssignmentsJson { get; set; } = "[]";
    public string ReportsJson { get; set; } = "[]";
    public string DecisionsJson { get; set; } = "[]";
    public string DecisionEventsJson { get; set; } = "[]";
}

public sealed class RuleReviewAttemptRecord
{
    public Guid Id { get; set; }
    public Guid GenerationId { get; set; }
    public string RuleId { get; set; } = "";
    public int Number { get; set; }
    public string Phase { get; set; } = "Queued";
    public Guid? ChatId { get; set; }
    public string? LeaseOwner { get; set; }
    public long LeaseUntil { get; set; }
    public string? Error { get; set; }
    public string? ReportJson { get; set; }
}

public sealed class RuleReviewGateReceiptRecord
{
    public Guid Id { get; set; }
    public Guid TaskId { get; set; }
    public Guid RunId { get; set; }
    public Guid? SourceExecutionId { get; set; }
    public Guid? TargetStageId { get; set; }
    public Guid GenerationId { get; set; }
    public int GenerationRevision { get; set; }
    public int RequirementRevision { get; set; }
    public string InputFingerprint { get; set; } = "";
    public bool AllowedWithExceptions { get; set; }
    public DateTimeOffset CheckedAt { get; set; }
}
