namespace TodoGraph.Infrastructure.Persistence.Entities;

public sealed class ProcessRunHistoryRecord
{
    public long Id { get; set; }
    public Guid? ProjectTaskId { get; set; }
    public Guid? WorkspaceId { get; set; }
    public Guid ProcessRunId { get; set; }
    public Guid? PreviousRunId { get; set; }
    public string Kind { get; set; } = "ProcessStarted";
    public DateTimeOffset? OccurredAt { get; set; }
    public bool Historical { get; set; }
}
