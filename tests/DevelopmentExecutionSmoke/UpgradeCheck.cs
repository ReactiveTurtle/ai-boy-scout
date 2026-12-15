using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using TodoGraph.Domain.Processes;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

internal static class UpgradeCheck
{
    public static async Task RunAsync(string root, CancellationToken token)
    {
        await using var db = new TodoGraphDbContext(new DbContextOptionsBuilder<TodoGraphDbContext>()
            .UseSqlite("Data Source=" + Path.Combine(root, "execution-upgrade.db")).Options);
        var migrations = db.Database.GetMigrations().ToArray();
        var index = Array.FindIndex(migrations, id => id.EndsWith("_AddDevelopmentAssignmentExecution", StringComparison.Ordinal));
        Program.Check(index > 0, "Execution migration follows the recorded-assignment schema");
        await db.GetService<IMigrator>().MigrateAsync(migrations[index - 1], token);
        var taskId = Guid.NewGuid(); var projectId = Guid.NewGuid(); var runId = Guid.NewGuid();
        db.ProcessRuns.Add(new ProcessRunRecord { Id = runId, ProjectTaskId = taskId, ProcessId = Guid.NewGuid(), ProcessName = "Historical fixture", Status = ProcessRunStatus.Running });
        await db.SaveChangesAsync(token);
        // Seed the historical schema, not the current EF entity (which has columns introduced by later migrations).
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO task_supplements (Id,ProjectId,TaskId,RunId,RequestId,Text,Source,CreatedAt,Status,TurnId,ThroughId,BlocksExecution)
            VALUES ({1L},{projectId},{taskId},{runId},{Guid.NewGuid()},{"Original historical dialogue"},{"TaskChat"},{DateTimeOffset.UtcNow},{"Recorded"},{Guid.NewGuid()},{0L},{false})
            """, token);
        var requestId = Guid.NewGuid(); var time = DateTimeOffset.UtcNow;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO development_assignments (RequestId,ProjectId,TaskId,SourceSupplementId,Kind,Instruction,CreatedAt)
            VALUES ({requestId},{projectId},{taskId},{1L},{"Standalone"},{"Recorded, not authorized for execution"},{time})
            """, token);
        await db.Database.MigrateAsync(token);
        var row = await db.DevelopmentAssignments.AsNoTracking().SingleAsync(token);
        Program.Check(row.RequestId == requestId && row.Instruction == "Recorded, not authorized for execution" && row.State == "Recorded" &&
            row.DispatchRequestId is null && row.ExecutorChatId is null && !row.ChatCreationStarted && !row.SubmissionStarted,
            "Execution upgrade preserves earlier assignments as Recorded, with no implicit queue, chat or send");
        Program.Check((await db.TaskSupplements.AsNoTracking().SingleAsync(token)).Text == "Original historical dialogue" && !db.Database.HasPendingModelChanges(),
            "Upgrade preserves dialogue and reaches a consistent execution model");
    }
}
