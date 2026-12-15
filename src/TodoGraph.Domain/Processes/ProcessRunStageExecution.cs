namespace TodoGraph.Domain.Processes;

public sealed record ProcessRunStageExecution(
    Guid Id,
    Guid BlockId,
    Guid StageId,
    int Sequence,
    int ExecutionNumber,
    OpenCodeChatReference? OpenCodeChat)
{
    public ProcessStageTiming? Timing { get; init; }
}
