using Microsoft.EntityFrameworkCore;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence;

namespace TodoGraph.Api.TaskSupplements;

public sealed class TaskObservationWorker(IServiceScopeFactory scopes, TaskObservationCoordinator coordinator,
    ILogger<TaskObservationWorker> logger) : BackgroundService
{
    private sealed record Candidate(Guid ProjectId, Guid TaskId);

    protected override async Task ExecuteAsync(CancellationToken token)
    {
        var active = new Dictionary<Guid, Task>();
        var remaining = new Queue<Candidate>();
        try
        {
            while (!token.IsCancellationRequested)
            {
                foreach (var id in active.Where(item => item.Value.IsCompleted).Select(item => item.Key).ToArray())
                {
                    try { await active[id]; }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                    catch (Exception error) { logger.LogError(error, "Task observation failed for {TaskId}.", id); }
                    active.Remove(id);
                }
                try
                {
                    if (remaining.Count == 0)
                    {
                        await using var scope = scopes.CreateAsyncScope();
                        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
                        var candidates = await (from project in db.Projects.AsNoTracking()
                            from task in project.Tasks
                            where !task.IsArchived && db.ProcessRuns.Any(run => run.ProjectTaskId == task.Id && run.Status != ProcessRunStatus.Superseded)
                                || db.TaskObservations.Any(item => item.TaskId == task.Id && (item.Status == "Pending" || item.Status == "Reviewing"))
                            orderby task.Id
                            select new Candidate(project.Id, task.Id)).ToArrayAsync(token);
                        remaining = new Queue<Candidate>(candidates);
                    }
                    // Finish a whole sweep before reloading: early/slow tasks cannot starve later tasks.
                    while (remaining.TryPeek(out var next) && active.Count < 4)
                    {
                        remaining.Dequeue();
                        if (!active.ContainsKey(next.TaskId)) active[next.TaskId] = coordinator.ObserveAsync(next.ProjectId, next.TaskId, token);
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception error) { logger.LogError(error, "Task observation scan failed; saved events remain available."); }
                await Task.Delay(750, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            try { await Task.WhenAll(active.Values); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception error) { logger.LogError(error, "Task observation shutdown failed; durable turns will be checked on restart."); }
        }
    }
}
