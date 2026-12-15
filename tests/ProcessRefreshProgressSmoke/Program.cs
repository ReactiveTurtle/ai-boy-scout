using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using TodoGraph.Application.Processes;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Repositories;
using TodoGraph.Domain.Projects;
using Definition = TodoGraph.Domain.Processes.Process;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")))
    throw new InvalidOperationException("Run through scripts/invoke-verify.ps1.");

await using var connection = new SqliteConnection("Data Source=:memory:");
await connection.OpenAsync();
var options = new DbContextOptionsBuilder<TodoGraphDbContext>().UseSqlite(connection).Options;
var runId = Guid.NewGuid();
var taskId = Guid.NewGuid();
var projectId = Guid.NewGuid();
const string previous = "20261111160000_AddProcessRunCompletedAt";
await using (var old = new TodoGraphDbContext(options))
{
    await old.GetService<IMigrator>().MigrateAsync(previous);
    await old.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO process_runs (Id, ProjectTaskId, ProcessId, ProcessName, Status) VALUES ({runId}, {taskId}, {Guid.NewGuid()}, {"Preserved run"}, {"Stopped"})");
    await old.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO process_refresh_operations (ProjectId, ProjectTaskId, RunId, Status, SessionId, ChatUrl, StartedAt, ResumeCount) VALUES ({projectId}, {taskId}, {runId}, {"Interrupted"}, {"ses_saved"}, {"http://localhost/session/ses_saved"}, {DateTimeOffset.UtcNow}, {2})");
    await old.Database.MigrateAsync();
    Check(!old.Database.HasPendingModelChanges(), "Runtime model/snapshot mismatch.");
    var legacy = (await new EfProcessRefreshRepository(old).GetLatestAsync(taskId, default))!;
    Check(legacy.Progress is null && legacy.SessionId == "ses_saved" && legacy.CanContinue && legacy.Mode == ProcessRefreshMode.Ai,
        "Upgrade changed an existing operation/mode or invented progress.");
    await old.ProcessRefreshOperations.Where(row => row.Id == legacy.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.Status, "Assessing"));
    await new EfProcessRefreshRepository(old).SaveProgressAsync(legacy.Id, new("Source", 0, false, true,
        [new("part-a", "Source", 0, "ses_part", true, false), new("part-b", "Source", 0, null, false, false)]), default);
}
await using (var reopened = new TodoGraphDbContext(options))
{
    var store = new EfProcessRefreshRepository(reopened);
    Check((await store.GetLatestAsync(taskId, default))?.Progress is { CompletedSubagents: 1, PlannedSubagents: 2, CreatedSessions: 2, PlannedSessions: 3 },
        "A new DbContext lost or double-counted persisted progress.");
    await reopened.GetService<IMigrator>().MigrateAsync(previous);
    await using (var command = connection.CreateCommand())
    {
        command.CommandText = "SELECT COUNT(*) FROM process_refresh_operations WHERE SessionId = 'ses_saved' AND ResumeCount = 2";
        Check(Convert.ToInt32(await command.ExecuteScalarAsync()) == 1, "Downgrade damaged the original operation.");
    }
    await reopened.Database.MigrateAsync();
    Check((await store.GetLatestAsync(taskId, default)) is { Progress: null, SessionId: "ses_saved" }, "Re-upgrade damaged legacy state.");
}
Console.WriteLine("PASS: populated pre-progress DB upgrade, null legacy counters, durable checkpoint across contexts, native SQLite downgrade/re-upgrade preserve the original operation.");

await using (var db = new TodoGraphDbContext(options))
{
    var project = Project.Create("Refresh timeline fixture", Path.GetFullPath("."));
    var task = project.CreateTask("All assessment attempts belong in chronology", []);
    var definition = Definition.Create("Timed process", "Keep existing task evidence");
    definition.SetOpenCodeProfile("fixture/model", "Common instructions", null);
    definition.Blocks[0].AddStage("Next stage", "Resume task work after the failed update");
    task.StartProcess(definition);
    db.Processes.Add(definition);
    db.Projects.Add(project);
    await db.SaveChangesAsync();
    await new EfProcessRunRepository(db).SaveAsync(task.Id, task.CurrentProcessRun!, default);
    var store = new EfProcessRefreshRepository(db);
    var run = task.CurrentProcessRun!;
    var first = await store.EnqueueAsync(project.Id, task.Id, run.Id, ProcessRefreshMode.Ai, default);
    await Backdate(first.Id, 5);
    Check(await store.TryBeginAsync(first.Id, default) && !await store.TryBeginAsync(first.Id, default), "Duplicate begin changed the timing interval.");
    await Backdate(first.Id, 2);
    await store.InterruptAsync(first.Id, "Connection lost", default);
    var paused = (await store.GetLatestAsync(task.Id, default))!;
    var pausedTiming = paused.Timing ?? throw new InvalidOperationException("No paused timing checkpoint.");
    Check(paused.Timing is { State: TodoGraph.Domain.Processes.ProcessStageTimingState.Paused } &&
        paused.Timing.ProcessingMilliseconds >= 2000 && paused.Timing.WaitingMilliseconds >= 5000, "Active/queue intervals were not measured.");
    await Backdate(first.Id, 10800);
    await store.ContinueAsync(first.Id, task.Id, run.Id, default);
    var continued = (await store.GetLatestAsync(task.Id, default))!;
    Check(continued.Id == first.Id && continued.Timing!.ProcessingMilliseconds == pausedTiming.ProcessingMilliseconds &&
        continued.Timing.WaitingMilliseconds == pausedTiming.WaitingMilliseconds, "Three paused hours were billed as work/wait or continuation created another attempt.");
    await Backdate(first.Id, 1);
    Check(await store.TryBeginAsync(first.Id, default), "Cannot resume assessment.");
    await Backdate(first.Id, 3);
    await store.FinishAsync(first.Id, null, default);
    var finished = (await store.GetLatestAsync(task.Id, default))!;
    var frozen = finished.Timing!;
    await store.FinishAsync(first.Id, null, default);
    Check((await store.GetLatestAsync(task.Id, default))!.Timing == frozen, "Idempotent completion moved the end timestamp.");
    var failed = await store.EnqueueAsync(project.Id, task.Id, run.Id, ProcessRefreshMode.Ai, default);
    Check(failed.Timing is { ProcessingMilliseconds: 0, WaitingMilliseconds: 0 }, "Fresh attempt inherited previous time.");
    Check(await store.TryBeginAsync(failed.Id, default), "Cannot start failed attempt.");
    await Backdate(failed.Id, 4);
    await store.FinishAsync(failed.Id, "Invalid model response", default);
    task.CompleteCurrentProcessStage(new(null, null, null, "Continued old process after failed update", null));
    await new EfProcessRunRepository(db).SaveAsync(task.Id, run, default);
    var active = await store.EnqueueAsync(project.Id, task.Id, run.Id, ProcessRefreshMode.MatchingStage, default);
    await using (var newContext = new TodoGraphDbContext(options))
    {
        var queued = await new EfProcessRefreshRepository(newContext).ListQueuedAsync(default);
        Check(queued.Single(item => item.Id == active.Id).Mode == ProcessRefreshMode.MatchingStage,
            "Reopened worker queue replaced the selected matching mode with AI.");
    }
    var reader = new EfTaskTimelineReader(db);
    var page = (await reader.ReadPageAsync(project.Id, task.Id, null, 1, default))!;
    Check(page.Items.Single().Refresh is { Status: "Queued", Mode: ProcessRefreshMode.MatchingStage } && page.Items.Single().Refresh!.Id == active.Id,
        "Newest active refresh or its selected mode is missing from chronology.");
    Check(page.Timing.MeasuredRefreshes == 3 && page.Timing.ProcessingMilliseconds >= 9000 && page.Timing.ProcessingMilliseconds < 20000 &&
        page.Timing.WaitingMilliseconds >= 6000 && page.Timing.WaitingMilliseconds < 20000, "Refresh time missing/duplicated in chronology totals.");
    await store.FinishAsync(active.Id, "Stopped before assessment", default);
    var inserted = await store.EnqueueAsync(project.Id, task.Id, run.Id, ProcessRefreshMode.Ai, default);
    var entries = page.Items.ToList();
    var cursor = page.NextCursor;
    while (cursor is not null)
    {
        var next = (await reader.ReadPageAsync(project.Id, task.Id, cursor, 1, default))!;
        entries.AddRange(next.Items);
        cursor = next.NextCursor;
    }
    Check(entries.Select(entry => entry.Id).Distinct().Count() == entries.Count &&
        entries.Count(entry => entry.Kind == "ProcessRefresh") == 3 && entries.All(entry => entry.Refresh?.Id != inserted.Id),
        "New writes shifted a paginated chronology, duplicated attempts or omitted a failed attempt.");
    Check(entries.Single(entry => entry.Refresh?.Id == first.Id).Refresh!.Timing == frozen, "Historical completed attempt lost its exact time.");
    Check(entries.FindIndex(entry => entry.Execution?.Sequence == 2) < entries.FindIndex(entry => entry.Refresh?.Id == failed.Id),
        "Resumed task work was ordered before an older failed assessment.");
    var context = await reader.ReadContextAsync(task.Id, default);
    Check(context.Events.First().Kind == "ProcessStarted" && context.Events.Last().Refresh?.Id == inserted.Id &&
        context.Events.Count(entry => entry.Kind == "ProcessRefresh") == 4, "Full agent chronology omits/misorders refresh attempts.");
    Check((await reader.ReadPageAsync(project.Id, task.Id, $"{page.Items[0].RunSequence}:1", 50, default))!.Items.All(entry => entry.Kind != "ProcessRefresh"),
        "Previously issued two-part cursor no longer works.");
    Console.WriteLine("PASS: queue/work/pause/continue/failure clocks, idempotent frozen finish, independent attempts, refresh totals, stable page-size-1 chronology under new writes and complete agent history.");

    async Task Backdate(long id, int seconds) => await db.ProcessRefreshOperations.Where(row => row.Id == id)
        .ExecuteUpdateAsync(update => update.SetProperty(row => row.TimingUpdatedAt, DateTimeOffset.UtcNow.AddSeconds(-seconds)));
}

static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
