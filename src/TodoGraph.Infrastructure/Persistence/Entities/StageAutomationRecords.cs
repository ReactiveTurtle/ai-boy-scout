namespace TodoGraph.Infrastructure.Persistence.Entities;

public sealed class ProjectStageAutomationRecord
{
    public Guid ProjectId { get; set; }
    public long Revision { get; set; }
    public string DefinitionJson { get; set; } = "";
}

public sealed class StageAutomationPlanRecord
{
    public Guid ExecutionId { get; set; }
    public Guid RunId { get; set; }
    public Guid TaskId { get; set; }
    public Guid ProjectId { get; set; }
    public long ConfigurationRevision { get; set; }
    public string Directory { get; set; } = "";
    public string DefinitionJson { get; set; } = "";
    public string Sha256 { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class StageAutomationAttemptRecord
{
    public Guid Id { get; set; }
    public Guid ExecutionId { get; set; }
    public Guid ScriptId { get; set; }
    public string Phase { get; set; } = "";
    public string State { get; set; } = "Pending";
    public string? Owner { get; set; }
    public int? ExitCode { get; set; }
    public string Output { get; set; } = "";
    public string? Error { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
}
