namespace TodoGraph.Infrastructure.Persistence.Entities;

public sealed class StageRuleFixClaimHeadRecord
{
    public Guid SourceAttemptId { get; set; }
    public Guid FindingId { get; set; }
    public int Revision { get; set; }
    public string LastClaimSha256 { get; set; } = "";
}
public sealed class StageRuleFixClaimRecord
{
    public Guid Id { get; set; }
    public Guid SourceAttemptId { get; set; }
    public Guid FindingId { get; set; }
    public Guid TargetRoundId { get; set; }
    public Guid RequestId { get; set; }
    public int Revision { get; set; }
    public long CreatedAt { get; set; }
    public string ContractVersion { get; set; } = "";
    public string SourceValidationSha256 { get; set; } = "";
    public string SourceDecisionEventSha256 { get; set; } = "";
    public string RequestJson { get; set; } = "";
    public string PreviousClaimSha256 { get; set; } = "";
    public string ClaimSha256 { get; set; } = "";
}
