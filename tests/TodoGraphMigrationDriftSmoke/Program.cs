using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using TodoGraph.Domain.Processes;
using TodoGraph.Infrastructure.Persistence;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")))
    throw new InvalidOperationException("Use scripts/invoke-verify.ps1 with a unique SessionId.");
var root = Directory.CreateDirectory(Path.GetFullPath(Path.Combine("artifacts", "migration-drift-" + Guid.NewGuid().ToString("N")))).FullName;
try
{
    await using (var fresh = Open("fresh"))
    {
        Check(!fresh.Database.HasPendingModelChanges(), "Runtime model differs from the current snapshot.");
        await fresh.Database.MigrateAsync();
        Check(!(await fresh.Database.GetPendingMigrationsAsync()).Any(), "A fresh database still has pending migrations.");
        Check(await HasCompletedAt(fresh), "Fresh process_runs lacks CompletedAt.");
        Console.WriteLine("PASS: current model matches snapshot; normal migration of a fresh SQLite DB includes CompletedAt without suppressing EF warnings.");
    }

    var id = Guid.NewGuid();
    var taskId = Guid.NewGuid();
    var processId = Guid.NewGuid();
    var completedAt = DateTimeOffset.UtcNow;
    await using (var old = Open("upgrade"))
    {
        await old.GetService<IMigrator>().MigrateAsync("20261111112921_AddVkInbox");
        Check(!await HasCompletedAt(old), "The pre-CompletedAt fixture already has the column.");
        // Seed with SQL because the current EF model intentionally does not match this historical schema.
        await old.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO process_runs (Id, ProjectTaskId, ProcessId, ProcessName, Status) VALUES ({id}, {taskId}, {processId}, {"Existing completed task"}, {"Completed"})");
        await old.Database.MigrateAsync();
        Check(!old.Database.HasPendingModelChanges() && !(await old.Database.GetPendingMigrationsAsync()).Any(), "Upgrade did not reach a consistent current schema.");
        var row = await old.ProcessRuns.SingleAsync(item => item.Id == id);
        Check(row.ProjectTaskId == taskId && row.ProcessId == processId && row.ProcessName == "Existing completed task" &&
            row.Status == ProcessRunStatus.Completed && row.CompletedAt is null, "Upgrade lost historical data or invented a completion timestamp.");
        row.CompletedAt = completedAt;
        await old.SaveChangesAsync();
    }
    await using (var reopened = Open("upgrade"))
        Check((await reopened.ProcessRuns.AsNoTracking().SingleAsync(item => item.Id == id)).CompletedAt == completedAt,
            "The new nullable completion timestamp did not round-trip in a new DbContext.");
    Console.WriteLine("PASS: upgrade from AddVkInbox preserves an existing completed task with unknown timestamp; CompletedAt round-trips after writing and reopening the DB.");
}
finally
{
    Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    Directory.Delete(root, true);
}

TodoGraphDbContext Open(string name) => new(new DbContextOptionsBuilder<TodoGraphDbContext>()
    .UseSqlite("Data Source=" + Path.Combine(root, name + ".db")).Options);
static async Task<bool> HasCompletedAt(TodoGraphDbContext db)
{
    await db.Database.OpenConnectionAsync();
    await using var command = db.Database.GetDbConnection().CreateCommand();
    command.CommandText = "SELECT COUNT(*) FROM pragma_table_info('process_runs') WHERE name = 'CompletedAt'";
    return Convert.ToInt32(await command.ExecuteScalarAsync()) == 1;
}
static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
