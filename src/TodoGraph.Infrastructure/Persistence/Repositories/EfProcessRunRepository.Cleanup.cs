using Microsoft.EntityFrameworkCore;
using TodoGraph.Domain.Processes;

namespace TodoGraph.Infrastructure.Persistence.Repositories;

public sealed partial class EfProcessRunRepository
{
    public async Task ClearDeletedOpenCodeChatAsync(Guid completedRunId, Guid executionId, string sessionId,
        CancellationToken cancellationToken)
    {
        await context.ProcessRunStageExecutions
            .Where(execution => execution.Id == executionId && execution.OpenCodeSessionId == sessionId &&
                context.ProcessRuns.Any(owner => owner.Id == execution.ProcessRunId &&
                    context.ProcessRuns.Any(completed => completed.Id == completedRunId &&
                        ((completed.ProjectTaskId != null && completed.ProjectTaskId == owner.ProjectTaskId) ||
                         (completed.WorkspaceId != null && completed.WorkspaceId == owner.WorkspaceId)) && completed.Status == ProcessRunStatus.Completed)))
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.OpenCodeSessionId, (string?)null)
                .SetProperty(item => item.OpenCodeChatUrl, (string?)null), cancellationToken);
    }
}
