namespace TodoGraph.Domain.Processes;

public sealed record ProcessRunLogEntry(
    int Sequence,
    Guid StageExecutionId,
    Guid StageId,
    int ExecutionNumber,
    ProcessRunLogEntryKind Kind,
    string Text);
