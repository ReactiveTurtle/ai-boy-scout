using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Api.Materials;

namespace TodoGraph.Api.OpenCode;

public sealed class OpenCodeSessionCleanupWorker(IServiceScopeFactory scopes,
    ProcessRunCancellation changes, ILogger<OpenCodeSessionCleanupWorker> logger) : BackgroundService
{
    private readonly HashSet<Guid> cleanedRuns = [];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await CleanCompletedTasksAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception exception) { logger.LogWarning(exception, "Completed-task session cleanup will be retried."); }
            try { await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }

    public async Task CleanCompletedTasksAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
        var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
        foreach (var project in await projects.ListAsync(cancellationToken))
        {
            var tasks = await projects.ListTasksAsync(project.Id, cancellationToken);
            if (tasks is null) continue;
            foreach (var task in tasks)
            {
                var selected = await runs.GetForProjectTaskAsync(task.Id, cancellationToken);
                if (selected?.Status != ProcessRunStatus.Completed || cleanedRuns.Contains(selected.Id)) continue;
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    timeout.CancelAfter(TimeSpan.FromSeconds(30));
                    if (!await scope.ServiceProvider.GetRequiredService<MaterialArchiveCoordinator>()
                            .EnsureArchivedAsync(project.Id, task.Id, selected.Id, timeout.Token)) continue;
                    await changes.ChangeAsync(task.Id, async () =>
                    {
                        var current = await runs.GetForProjectTaskAsync(task.Id, timeout.Token);
                        if (current?.Id != selected.Id || current.Status != ProcessRunStatus.Completed) return false;
                        using var archiveLease = await scope.ServiceProvider.GetRequiredService<MaterialSnapshotStore>().LockCleanupAsync(timeout.Token);
                        var sessions = await scope.ServiceProvider.GetRequiredService<MaterialArchiveCoordinator>()
                            .CleanupSessionsAsync(project.Id, task.Id, current.Id, timeout.Token);
                        if (sessions is null) return false;
                        var cleaner = scope.ServiceProvider.GetRequiredService<ArchivedSessionCleaner>();
                        foreach (var session in sessions)
                        {
                            await cleaner.DeleteAsync(session, timeout.Token);
                            foreach (var link in session.Links.Where(l => l.ExecutionId is not null && l.SessionId == session.SessionId))
                                await runs.ClearDeletedOpenCodeChatAsync(current.Id, link.ExecutionId!.Value, session.SessionId, timeout.Token);
                        }
                        cleanedRuns.Add(current.Id);
                        logger.LogInformation("Cleaned OpenCode sessions for completed task {TaskId}.", task.Id);
                        return true;
                    }, timeout.Token);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
                catch (Exception exception)
                {
                    logger.LogWarning(exception, "OpenCode session cleanup failed for task {TaskId}; it will be retried.", task.Id);
                }
            }
        }
    }
}
