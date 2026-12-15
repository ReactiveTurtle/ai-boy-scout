using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Domain.Processes;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Api.TaskAnalysis;

public sealed class TaskAnalysisScheduler(TodoGraphDbContext db, TaskAnalysisQueue queue)
{
    public async Task ScheduleAsync(CancellationToken token)
    {
        var schedule = await db.TaskAnalysisSchedule.AsNoTracking().SingleOrDefaultAsync(item => item.Id == 1, token);
        if (schedule is null)
        {
            schedule = new() { Id = 1, EnabledAt = DateTimeOffset.UtcNow };
            db.TaskAnalysisSchedule.Add(schedule);
            try { await db.SaveChangesAsync(token); }
            catch (DbUpdateException error) when (error.InnerException is SqliteException { SqliteErrorCode: 19 })
            {
                db.Entry(schedule).State = EntityState.Detached;
                schedule = await db.TaskAnalysisSchedule.AsNoTracking().SingleAsync(item => item.Id == 1, token);
            }
        }
        // DateTimeOffset comparisons aren't ordered natively by SQLite. Filter the projected timestamps in memory.
        var completed = await (from run in db.ProcessRuns.AsNoTracking()
            from project in db.Projects.AsNoTracking()
            from task in project.Tasks
            where task.Id == run.ProjectTaskId && run.Status == ProcessRunStatus.Completed && run.CompletedAt != null &&
                !db.TaskAnalyses.Any(item => item.AutomaticCompletionRunId == run.Id || item.ActiveTaskId == task.Id)
            select new { ProjectId = project.Id, TaskId = task.Id, RunId = run.Id, run.CompletedAt }).ToArrayAsync(token);
        foreach (var candidate in completed.Where(item => item.CompletedAt >= schedule.EnabledAt)
                     .OrderBy(item => item.CompletedAt).Take(20))
            await queue.EnqueueAsync(candidate.ProjectId, candidate.TaskId, Guid.NewGuid(), candidate.RunId, null, token);
    }
}

public sealed class TaskAnalysisSchedulerWorker(IServiceScopeFactory scopes, ILogger<TaskAnalysisSchedulerWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<TaskAnalysisScheduler>().ScheduleAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogWarning(error, "Task analysis completion scheduler failed; saved requests remain intact."); }
            try { await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
}
