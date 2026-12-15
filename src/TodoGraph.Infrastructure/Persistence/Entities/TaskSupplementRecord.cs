namespace TodoGraph.Infrastructure.Persistence.Entities;

public sealed class TaskSupplementRecord
{
    public long Id { get; set; }
    public Guid RequestId { get; set; }
    public Guid ProjectId { get; set; }
    public Guid TaskId { get; set; }
    public Guid? RunId { get; set; }
    public string? DialogueModel { get; set; }
    public string? DialogueVariant { get; set; }
    public bool DialogueChatCreationStarted { get; set; }
    public bool DialogueSubmitted { get; set; }
    public Guid? DialogueStageExecutionId { get; set; }
    public string Text { get; set; } = string.Empty;
    public string Source { get; set; } = "Unknown";
    public DateTimeOffset CreatedAt { get; set; }
    public string Status { get; set; } = "Pending";
    public string? Reason { get; set; }
    public string? Assignment { get; set; }
    public string? Error { get; set; }
    public Guid? ChatId { get; set; }
    public Guid TurnId { get; set; }
    public long ThroughId { get; set; }
    public string? ContextJson { get; set; }
    public string? StateRevision { get; set; }
    public Guid? TargetRunId { get; set; }
    public string? DecisionAction { get; set; }
    public Guid? TargetStageId { get; set; }
    public bool BlocksExecution { get; set; }
    public List<AgentContextImageRecord> Images { get; } = [];
}
