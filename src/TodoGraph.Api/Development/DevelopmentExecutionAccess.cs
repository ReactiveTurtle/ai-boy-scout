using Microsoft.EntityFrameworkCore;
using ModuleContracts.Sessions.Transport;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Domain.Processes;

namespace TodoGraph.Api.Development;

/// <summary>Checks durable assignment fences and surviving managed native sessions before using the host directory mutex.</summary>
public sealed class DevelopmentExecutionAccess(IServiceScopeFactory scopes, IOpenCodeSessionClient native, ISessionTransport transport)
{
    public async Task<bool> CanUseAsync(string directory, long? assignmentId, string? ownStageSession,
        Guid? ownToolWorkOwner, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var db = services.GetRequiredService<TodoGraphDbContext>();
        var fences = await db.DevelopmentAssignments.AsNoTracking().Where(item => item.Directory != null &&
            (item.State == "Queued" || item.State == "CreatingChat" || item.State == "Running" || item.State == "Uncertain"))
            .Select(item => new { item.Id, item.Directory, item.State }).ToArrayAsync(token);
        var recovering = fences.Any(item => item.Id == assignmentId && item.State != "Queued");
        if (fences.Any(item => item.Id != assignmentId && DevelopmentWorktreeGate.Same(item.Directory!, directory) &&
            (item.State != "Queued" || !recovering && (assignmentId is null || item.Id < assignmentId)))) return false;

        // Most Stage starts have no other native work to probe. Do not load every run's documents/history just to discover that.
        var candidates = await db.ProcessRuns.AsNoTracking().Where(run => run.Status != ProcessRunStatus.Superseded &&
            (db.ProcessRunStageExecutions.Any(execution => execution.ProcessRunId == run.Id && execution.OpenCodeSessionId != null && execution.OpenCodeSessionId != ownStageSession) ||
             db.ToolWorkTurns.Any(turn => turn.RunId == run.Id && turn.State != "Done" && (turn.CoordinatorChatId != null || turn.ExecutorChatId != null))))
            .Select(run => run.WorkspaceId ?? run.ProjectTaskId!.Value).ToArrayAsync(token);
        if (candidates.Length == 0) return true;
        var projects = services.GetRequiredService<IProjectRepository>();
        var runs = services.GetRequiredService<IProcessRunRepository>();
        foreach (var project in await projects.ListAsync(token))
        {
            // Include archived owners: archiving alone is not proof that a surviving native loop is idle.
            var taskIds = await db.Projects.AsNoTracking().Where(item => item.Id == project.Id).SelectMany(item => item.Tasks)
                .Where(item => candidates.Contains(item.Id)).Select(item => item.Id).ToArrayAsync(token);
            var workspaceIds = await db.RepositoryWorkspaces.AsNoTracking().Where(item => item.ProjectId == project.Id && candidates.Contains(item.Id))
                .Select(item => item.Id).ToArrayAsync(token);
            foreach (var ownerId in taskIds.Concat(workspaceIds))
            {
                var run = await runs.GetForWorkContextAsync(ownerId, token);
                if (run is null) continue;
                foreach (var execution in run.StageExecutions.Where(item => item.OpenCodeChat is not null))
                {
                    var path = run.DirectoryForExecution(execution.Id, project.FullPath);
                    var sessionId = execution.OpenCodeChat!.SessionId;
                    if (sessionId != ownStageSession && DevelopmentWorktreeGate.Same(path, directory) &&
                        await native.IsSessionWaitingAsync(sessionId, path, token)) return false;
                }
                if (ownerId == ownToolWorkOwner) continue;
                var turns = await db.ToolWorkTurns.AsNoTracking().Where(item => item.RunId == run.Id && item.State != "Done")
                    .Select(item => new { item.ExecutionId, item.CoordinatorChatId, item.ExecutorChatId }).ToArrayAsync(token);
                foreach (var turn in turns)
                {
                    var path = run.DirectoryForExecution(turn.ExecutionId, project.FullPath);
                    if (!DevelopmentWorktreeGate.Same(path, directory)) continue;
                    foreach (var chatId in new[] { turn.CoordinatorChatId, turn.ExecutorChatId }.OfType<Guid>().Distinct())
                    {
                        using var connection = await transport.ConnectChatAsync(chatId, token);
                        if (await native.IsSessionWaitingAsync(connection.NativeSessionId, path, token)) return false;
                    }
                }
            }
        }
        return true;
    }
}
