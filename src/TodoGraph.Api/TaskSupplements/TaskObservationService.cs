using Microsoft.EntityFrameworkCore;
using TodoGraph.Application.Projects;
using TodoGraph.Application.Processes;
using TodoGraph.Infrastructure.Persistence;

namespace TodoGraph.Api.TaskSupplements;

public sealed record TaskObservationView(long Id, string Title, string StageTitle, DateTimeOffset ObservedAt,
    DateTimeOffset? CompletedAt, string Status, string? Reply, string? Error)
{
    public bool CanRetry { get; init; }
}
public sealed record TaskObservationPage(IReadOnlyList<TaskObservationView> Items, long? NextCursor);

public sealed class TaskObservationService(TodoGraphDbContext db, IProjectRepository projects,
    IProcessRunRepository runs, TaskObservationGate workGate, TaskSupplementGate inputGate)
{
    public async Task<TaskObservationPage> ReadAsync(Guid projectId, Guid taskId, long? before, CancellationToken token)
    {
        var active = await DemandAsync(projectId, taskId, false, token);
        var rows = await db.TaskObservations.AsNoTracking().Where(item => item.ProjectId == projectId && item.TaskId == taskId && item.Status != "Superseded" && (!before.HasValue || item.Id < before))
            .OrderByDescending(item => item.Id).Take(21).Select(item => new TaskObservationView(item.Id, item.Title, item.StageTitle, item.ObservedAt, item.CompletedAt, item.Status, item.Reply, item.Error)
                { CanRetry = active && item.Status == "Failed" && item.ContextJson != "" }).ToArrayAsync(token);
        return new(rows.Take(20).ToArray(), rows.Length > 20 ? rows[19].Id : null);
    }
    public async Task RetryAsync(Guid projectId, Guid taskId, long id, CancellationToken token)
    {
        using var work = await workGate.EnterAsync(taskId, token);
        using var input = await inputGate.EnterAsync(taskId, token);
        await DemandAsync(projectId, taskId, true, token);
        var row = await db.TaskObservations.SingleOrDefaultAsync(item => item.Id == id && item.TaskId == taskId && item.ProjectId == projectId, token) ?? throw new KeyNotFoundException();
        if (row.Status != "Failed" || string.IsNullOrEmpty(row.ContextJson)) throw new InvalidOperationException("Наблюдение нельзя повторить в этом состоянии.");
        var run = await runs.GetForProjectTaskAsync(taskId, token);
        var through = await db.TaskSupplements.Where(item => item.TaskId == taskId).MaxAsync(item => (long?)item.Id, token) ?? 0;
        if (run?.Id != row.RunId || run.RecoveryStateRevision() != row.StateRevision || through != row.ThroughSupplementId)
        {
            row.Status = "Superseded";
            await db.SaveChangesAsync(token);
            throw new InvalidOperationException("Состояние задачи изменилось; устаревшее наблюдение не повторяется.");
        }
        row.Status = "Pending"; row.Error = null; row.TurnId = Guid.NewGuid();
        await db.SaveChangesAsync(token);
    }
    private async Task<bool> DemandAsync(Guid projectId, Guid taskId, bool write, CancellationToken token)
    {
        var project = await projects.GetByIdAsync(projectId, token);
        if (project?.Tasks.Any(item => item.Id == taskId && (!write || !item.IsArchived)) != true) throw new KeyNotFoundException();
        return !project.Tasks.Single(item => item.Id == taskId).IsArchived;
    }
}
