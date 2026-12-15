namespace TodoGraph.Infrastructure.Persistence.Entities;

/// <summary>Typed host completion fact, not an Inbox request, model observation or human message.</summary>
public sealed class DevelopmentStageEventRecord
{
    public long Id { get; set; }
    public Guid RunId { get; set; }
    public Guid ExecutionId { get; set; }
    public int ThroughSequence { get; set; }
    public string StageTitle { get; set; } = "";
    public DateTimeOffset OccurredAt { get; set; }
}
