namespace TodoGraph.Infrastructure.Persistence.Entities;

public sealed class StageRuleDecisionHeadRecord
{
    public Guid AttemptId { get; set; }
    public int Revision { get; set; }
    public string LastEventSha256 { get; set; } = "";
}
public sealed class StageRuleDecisionEventRecord
{
    public Guid Id { get; set; }
    public Guid AttemptId { get; set; }
    public Guid RequestId { get; set; }
    public int Revision { get; set; }
    public Guid? FindingId { get; set; }
    public string Kind { get; set; } = "";
    public string Reason { get; set; } = "";
    public long CreatedAt { get; set; }
    public string ValidationSha256 { get; set; } = "";
    public string RequestJson { get; set; } = "";
    public string PreviousEventSha256 { get; set; } = "";
    public string EventSha256 { get; set; } = "";
}
