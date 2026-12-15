using Microsoft.EntityFrameworkCore;
using TodoGraph.Infrastructure.Persistence;

namespace TodoGraph.Api.TaskSupplements;

public sealed class TaskSupplementWorker(IServiceScopeFactory scopes, TaskSupplementCoordinator coordinator,
    ILogger<TaskSupplementWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken token)
    {
        var active = new Dictionary<Guid, Task>();
        try
        {
            while (!token.IsCancellationRequested)
            {
                foreach (var id in active.Where(item => item.Value.IsCompleted).Select(item => item.Key).ToArray())
                {
                    try { await active[id]; }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                    catch (Exception error) { logger.LogError(error, "Task supplement coordination failed for {TaskId}.", id); }
                    active.Remove(id);
                }
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
                    var ids = await db.TaskSupplements.AsNoTracking().Where(item =>
                            (item.Status == "Pending" || item.Status == "Reviewing" || item.Status == "Applying") &&
                            !db.TaskSupplements.Any(other => other.TaskId == item.TaskId && other.Status == "Failed" && other.BlocksExecution &&
                                db.ProcessRuns.Any(run => run.Id == other.TargetRunId && run.Status != TodoGraph.Domain.Processes.ProcessRunStatus.Superseded)))
                        .GroupBy(item => item.TaskId).OrderBy(group => group.Min(item => item.Id)).Take(20).Select(group => group.Key).ToArrayAsync(token);
                    foreach (var id in ids)
                        if (!active.ContainsKey(id) && active.Count < 4)
                        {
                            var pluginDialogue = await db.TaskSupplements.AsNoTracking().Where(item => item.TaskId == id &&
                                (item.Status == "Pending" || item.Status == "Reviewing" || item.Status == "Applying")).OrderBy(item => item.Id)
                                .Select(item => item.DialogueModel != null).FirstAsync(token);
                            active[id] = pluginDialogue && scope.ServiceProvider.GetService<TodoGraph.Api.Development.DevelopmentDialogCoordinator>() is { } dialogue
                                ? dialogue.CoordinateAsync(id, token) : coordinator.CoordinateAsync(id, token);
                        }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception error) { logger.LogError(error, "Task supplement scan failed; durable work will be retried."); }
                await Task.Delay(750, token);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            try { await Task.WhenAll(active.Values); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        }
    }
}
