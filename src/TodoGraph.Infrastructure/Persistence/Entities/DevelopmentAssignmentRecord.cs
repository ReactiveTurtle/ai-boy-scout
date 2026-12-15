namespace TodoGraph.Infrastructure.Persistence.Entities;

/// <summary>A recorded host assignment, not admission to execution or a second copy of the dialogue.</summary>
public sealed class DevelopmentAssignmentRecord
{
    public long Id { get; set; }
    public Guid RequestId { get; set; }
    public Guid ProjectId { get; set; }
    public Guid TaskId { get; set; }
    public long SourceSupplementId { get; set; }
    public string Kind { get; set; } = "";
    public string Instruction { get; set; } = "";
    public Guid? RunId { get; set; }
    public Guid? ExecutionId { get; set; }
    public string? SourceRevision { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public string State { get; set; } = "Recorded";
    public Guid? DispatchRequestId { get; set; }
    public string? Directory { get; set; }
    public Guid? ContextRunId { get; set; }
    public string? ContextRevision { get; set; }
    public string? Model { get; set; }
    public string? Variant { get; set; }
    public string? Contract { get; set; }
    public string? ContextJson { get; set; }
    public Guid? ExecutorChatId { get; set; }
    public bool ChatCreationStarted { get; set; }
    public bool SubmissionStarted { get; set; }
    public string? ResultJson { get; set; }
    public string? Error { get; set; }
    public int Revision { get; set; }
    public Guid? ControlRequestId { get; set; }
    public string? ControlAction { get; set; }
}
