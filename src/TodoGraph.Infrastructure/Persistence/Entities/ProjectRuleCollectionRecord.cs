namespace TodoGraph.Infrastructure.Persistence.Entities;

public sealed class ProjectRuleCollectionRecord
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid RequestId { get; set; }
    public Guid ProcessId { get; set; }
    public string RequestJson { get; set; } = "";
    public string InputJson { get; set; } = "";
    public string Status { get; set; } = "Queued";
    public Guid? ChatId { get; set; }
    public string? DraftJson { get; set; }
    public string? Error { get; set; }
    public string? LeaseOwner { get; set; }
    public long LeaseUntil { get; set; }
    public int Revision { get; set; }
    public long CreatedAt { get; set; }
    public long? CompletedAt { get; set; }
}
