namespace TodoGraph.Infrastructure.Persistence.Entities;

public sealed class RunProjectStageRulesRecord
{
    public Guid ProcessRunId { get; set; }
    public string SnapshotJson { get; set; } = "";
}
