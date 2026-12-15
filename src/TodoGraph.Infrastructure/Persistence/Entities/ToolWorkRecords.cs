namespace TodoGraph.Infrastructure.Persistence.Entities;

// ProcessRun remains the source of task/artifact/transition state. These rows own only agent assignments and command receipts.
public sealed class ToolWorkRunRecord
{
    public Guid RunId { get; set; }
    public Guid TaskId { get; set; }
    public Guid RequestId { get; set; }
    public string CoordinatorModel { get; set; } = "";
    public string? CoordinatorVariant { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

public sealed class ToolWorkTurnRecord
{
    public Guid Id { get; set; }
    public Guid RunId { get; set; }
    public Guid ExecutionId { get; set; }
    public int ResumeSequence { get; set; }
    public string State { get; set; } = "Coordinate";
    public string SourceRevision { get; set; } = "";
    public Guid? CoordinatorChatId { get; set; }
    public Guid? ExecutorChatId { get; set; }
    public bool CoordinatorChatCreationStarted { get; set; }
    public bool ExecutorChatCreationStarted { get; set; }
    public bool CoordinatorSubmitted { get; set; }
    public bool ExecutorSubmitted { get; set; }
    public bool ReviewSubmitted { get; set; }
    public string? AssignmentJson { get; set; }
    public string ReadThroughJson { get; set; } = "{}";
    public string CoordinatorReadThroughJson { get; set; } = "{}";
    public string? ExecutorResult { get; set; }
    public string? Error { get; set; }
    public int Revision { get; set; }
}

public sealed class ToolWorkActionRecord
{
    public Guid TurnId { get; set; }
    public Guid RunId { get; set; }
    public int Sequence { get; set; }
    public Guid RequestId { get; set; }
    public string Kind { get; set; } = "";
    public string InputSha256 { get; set; } = "";
    public string ResultJson { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}
