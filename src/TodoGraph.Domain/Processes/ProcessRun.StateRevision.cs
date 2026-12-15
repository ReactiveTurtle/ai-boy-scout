using System.Security.Cryptography;
using System.Text.Json;

namespace TodoGraph.Domain.Processes;

public sealed partial class ProcessRun
{
    // Shared freshness stamp for task dialogue, review and manual actions; elapsed timing is excluded.
    public string RecoveryStateRevision() => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
    {
        Id, Status, CurrentBlockId, CurrentStageId, CurrentStageExecutionId,
        CurrentUserPrompt, PendingInteractionId, PendingUserResponse, Error, CurrentArtifactId,
        CurrentGitLabDiscussionId, CurrentGitLabDiscussionThroughSequence, LastUserAction,
        Snapshot.ProcessId, Snapshot.Name,
        blocks = Snapshot.Blocks.OrderBy(block => block.Position).Select(block => new
        {
            block.BlockId, block.Position,
            stages = block.Stages.OrderBy(stage => stage.Position).Select(stage => new { stage.StageId, stage.Position, stage.StageHash }),
        }),
        logs = taskLog.OrderBy(entry => entry.Sequence),
        executions = stageExecutions.OrderBy(execution => execution.Sequence).Select(execution => new
        { execution.Id, execution.BlockId, execution.StageId, execution.Sequence, execution.ExecutionNumber, execution.OpenCodeChat }),
        documents = artifacts.OrderBy(artifact => artifact.Id),
        repeats = backwardLinkRepeatCounts.OrderBy(item => item.Key),
    })));
}
