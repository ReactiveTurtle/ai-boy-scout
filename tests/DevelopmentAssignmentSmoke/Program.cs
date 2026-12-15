using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TodoGraph.Api.Development;
using TodoGraph.Api.TaskSupplements;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")))
    throw new InvalidOperationException("Use scripts/invoke-verify.ps1 with a unique SessionId.");
var root = Path.GetFullPath(Path.Combine("artifacts", "development-assignments", Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(root);
using var budget = new CancellationTokenSource(TimeSpan.FromMinutes(3));
var token = budget.Token;
Guid projectId, taskId, otherTaskId, waitingId, stoppedId, archivedId, runId, executionId;
long sourceId, foreignSourceId, waitingSourceId, stoppedSourceId, archivedSourceId, agentSourceId, unknownSourceId;
string originalRevision;
DevelopmentAssignmentView stage, independent;
var requestId = Guid.NewGuid();

await using (var services = Services())
{
    await using (var scope = services.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        var migrations = db.Database.GetMigrations().ToArray();
        var index = Array.FindIndex(migrations, id => id.EndsWith("_AddDevelopmentAssignments", StringComparison.Ordinal));
        Check(index > 0, "Assignment migration exists after the existing schema");
        await db.GetService<IMigrator>().MigrateAsync(migrations[index - 1], token);
        var process = TodoGraph.Domain.Processes.Process.Create("Development assignment fixture", "Respect the current Stage and actual human decisions.");
        process.SetOpenCodeProfile("fixture/model", "No native agents in this storage check.", null);
        await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(process, token);
        var project = Project.Create("Assignment fixture", root); projectId = project.Id;
        taskId = project.CreateTask("User dialogue, not a native chat transcript.", []).Id;
        otherTaskId = project.CreateTask("Another task.", []).Id;
        waitingId = project.CreateTask("A real human question.", []).Id;
        stoppedId = project.CreateTask("A manual Stop must be preserved.", []).Id;
        archivedId = project.CreateTask("An archived dialogue remains readable.", []).Id;
        foreach (var task in project.Tasks) task.StartProcess(process);
        var waiting = project.Tasks.Single(item => item.Id == waitingId);
        waiting.CompleteCurrentProcessStage(new(null, null, "Выберите настоящее действие согласования.", "Результат требует ответа человека.", null));
        var stopped = project.Tasks.Single(item => item.Id == stoppedId).CurrentProcessRun!;
        stopped.RequestStop(); stopped.RecordStopResult(null);
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, token);
        foreach (var task in project.Tasks)
            await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, task.CurrentProcessRun!, token);
        var mainRun = project.Tasks.Single(item => item.Id == taskId).CurrentProcessRun!;
        runId = mainRun.Id; executionId = mainRun.CurrentStageExecutionId!.Value;
        originalRevision = mainRun.RecoveryStateRevision();

        TaskSupplementRecord Source(Guid id, string source = "TaskChat") => new()
        {
            ProjectId = projectId, TaskId = id, RunId = project.Tasks.Single(item => item.Id == id).CurrentProcessRun!.Id,
            RequestId = Guid.NewGuid(), Text = "Fixture user input: поручить исполнителю проверку без согласования этапа.",
            Source = source, CreatedAt = DateTimeOffset.UtcNow
        };
        var main = Source(taskId); var foreign = Source(otherTaskId); var waitSource = Source(waitingId);
        var stopSource = Source(stoppedId); var archiveSource = Source(archivedId);
        var agent = Source(taskId, "Agent"); var unknown = Source(taskId, "Unknown");
        var historical = new[] { main, foreign, waitSource, stopSource, archiveSource, agent, unknown };
        for (var i = 0; i < historical.Length; i++)
        {
            var source = historical[i]; source.Id = i + 1;
            // This database deliberately predates the new columns: seed its historical SQL contract, not the current EF model.
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO task_supplements (Id,ProjectId,TaskId,RunId,RequestId,Text,Source,CreatedAt,Status,TurnId,ThroughId,BlocksExecution)
                VALUES ({source.Id},{source.ProjectId},{source.TaskId},{source.RunId},{source.RequestId},{source.Text},{source.Source},{source.CreatedAt},{source.Status},{source.TurnId},{source.ThroughId},{source.BlocksExecution})
                """, token);
        }
        sourceId = main.Id; foreignSourceId = foreign.Id; waitingSourceId = waitSource.Id;
        stoppedSourceId = stopSource.Id; archivedSourceId = archiveSource.Id; agentSourceId = agent.Id; unknownSourceId = unknown.Id;

        await db.Database.MigrateAsync(token);
        Check(!db.Database.HasPendingModelChanges(), "Runtime model and migration snapshot agree");
        Check(await db.DevelopmentAssignments.CountAsync(token) == 0 &&
            (await db.TaskSupplements.AsNoTracking().SingleAsync(item => item.Id == sourceId, token)).Text == main.Text,
            "Upgrade preserves existing dialogue without manufacturing assignments or copying messages");
    }

    var request = new RecordDevelopmentAssignment(requestId, sourceId, "Stage", "Исполнить текущий этап.", runId, executionId);
    stage = await Record(taskId, request);
    independent = await Record(taskId, new(Guid.NewGuid(), sourceId, "Standalone", "Проверить отдельную гипотезу."));
    Check(stage.Kind == "Stage" && stage.RunId == runId && stage.ExecutionId == executionId &&
        independent.Kind == "Standalone" && independent.RunId is null && independent.ExecutionId is null,
        "Stage assignment binds exact execution; standalone assignment has no implicit Stage binding");
    Check(stage.Status == "Recorded" && !stage.ExecutionAvailable && !independent.ExecutionAvailable,
        "Storage does not claim dispatch, execution or successful development");
    Check(await Record(taskId, request) == stage, "Exact RequestId retry returns the saved assignment");
    await Reject(() => Record(taskId, request with { Instruction = "Другое поручение." }), "Changed request cannot overwrite saved instruction");
    await Reject(() => Record(taskId, request with { SourceSupplementId = foreignSourceId }), "Changed retry cannot replace provenance");
    await Reject(() => Record(taskId, new(Guid.NewGuid(), foreignSourceId, "Standalone", "Чужой источник.")), "Another task's source is rejected");
    await Reject(() => Record(taskId, new(Guid.NewGuid(), agentSourceId, "Standalone", "Не приписывать агентский пересказ человеку.")), "Agent text is not relabelled as a user assignment");
    await Reject(() => Record(taskId, new(Guid.NewGuid(), unknownSourceId, "Standalone", "Не угадывать источник.")), "Unknown provenance is not guessed");
    await Reject(() => Record(taskId, request with { RequestId = Guid.NewGuid(), ExpectedRunId = Guid.NewGuid() }), "Foreign RunId rejected");
    await Reject(() => Record(taskId, request with { RequestId = Guid.NewGuid(), ExpectedExecutionId = Guid.NewGuid() }), "Foreign execution rejected");
    await Reject(() => Record(taskId, new(Guid.NewGuid(), sourceId, "Standalone", "Не скрывать привязку.", runId, executionId)), "Standalone assignment cannot smuggle a Stage binding");
    await Reject(() => Record(taskId, new(Guid.NewGuid(), sourceId, "Stage", "Нет точной привязки.")), "Stage requires exact binding");
    await Reject(() => Record(taskId, new(Guid.Empty, sourceId, "Standalone", "Нет RequestId.")), "Empty RequestId rejected");
    await Reject(() => Record(taskId, new(Guid.NewGuid(), sourceId, "Approval", "Не поддерживается.")), "Unknown assignment kind rejected");
    await Reject(() => Record(taskId, new(Guid.NewGuid(), sourceId, "Standalone", new string('x', 8001))), "Oversized instruction rejected instead of truncated");

    await using (var scope = services.CreateAsyncScope())
    {
        var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
        var run = (await runs.GetForProjectTaskAsync(taskId, token))!;
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        Check(run.RecoveryStateRevision() == originalRevision && await db.DevelopmentAssignments.CountAsync(token) == 2,
            "Recording and rejected/retried commands leave ProcessRun unchanged with exactly two assignments");
        Check((await db.DevelopmentAssignments.AsNoTracking().SingleAsync(item => item.Id == stage.Id, token)).SourceRevision == originalRevision,
            "Exact Stage revision is retained for later admission checks, not used as permission");
        run.RequestStop(); run.RecordStopResult(null); await runs.SaveAsync(taskId, run, token);
    }
    Check(await Record(taskId, request) == stage, "Saved receipt may be reconciled after manual Stop without replay");
    await Reject(() => Record(taskId, request with { RequestId = Guid.NewGuid() }), "Manual Stop rejects a fresh Stage assignment");
    foreach (var pair in new[] { (waitingId, waitingSourceId), (stoppedId, stoppedSourceId) })
    {
        await using var scope = services.CreateAsyncScope();
        var run = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(pair.Item1, token))!;
        var before = run.RecoveryStateRevision();
        await Reject(() => Record(pair.Item1, new(Guid.NewGuid(), pair.Item2, "Stage", "Не обходить ожидание/Stop.", run.Id, run.CurrentStageExecutionId)),
            "Human wait/Stop cannot become a new Stage assignment");
        await Record(pair.Item1, new(Guid.NewGuid(), pair.Item2, "Standalone", "Только записать отдельное поручение, не запускать."));
        await using var checkScope = services.CreateAsyncScope();
        Check((await checkScope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(pair.Item1, token))!.RecoveryStateRevision() == before,
            "Standalone recording neither resumes a stopped Stage nor answers a human question");
    }

    var archiveRecord = await Record(archivedId, new(Guid.NewGuid(), archivedSourceId, "Standalone", "История должна остаться."));
    await using (var scope = services.CreateAsyncScope())
    {
        var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
        (await projects.GetByIdAsync(projectId, token))!.Tasks.Single(item => item.Id == archivedId).Archive();
        await projects.SaveChangesAsync(token);
    }
    await Reject(() => Record(archivedId, new(Guid.NewGuid(), archivedSourceId, "Standalone", "Новое поручение в архиве.")), "Archive rejects new assignments");
    Check((await Read(archivedId, null)).Items.Single().Id == archiveRecord.Id, "Archive retains readable assignment history");
    for (var index = 0; index < 22; index++)
        await Record(taskId, new(Guid.NewGuid(), sourceId, "Standalone", "Fixture pagination " + index));
    var first = await Read(taskId, null); var second = await Read(taskId, first.NextCursor);
    Check(first.Items.Count == 20 && second.Items.Count == 4 && second.NextCursor is null &&
        first.Items.Select(item => item.Id).Concat(second.Items.Select(item => item.Id)).Distinct().Count() == 24 &&
        first.Items[^1].Id > second.Items[0].Id, "Numeric cursor pages preserve deterministic order without duplicates or timestamp sorting");
    await Reject(async () => { await using var scope = services.CreateAsyncScope(); return await scope.ServiceProvider.GetRequiredService<DevelopmentAssignmentStore>()
        .ReadAsync(Guid.NewGuid(), taskId, null, token); }, "Foreign project cannot read assignments");
    Check((await Read(otherTaskId, null)).Items.Count == 0, "Another task receives no assignments from the current dialogue");
    await Reject(() => Read(taskId, 0), "Invalid cursor rejected");

    async Task<DevelopmentAssignmentView> Record(Guid task, RecordDevelopmentAssignment request)
    {
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<DevelopmentAssignmentStore>().RecordAsync(projectId, task, request, token);
    }
    async Task<DevelopmentAssignmentPage> Read(Guid task, long? cursor)
    {
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<DevelopmentAssignmentStore>().ReadAsync(projectId, task, cursor, token);
    }
}

// A fresh service provider/DbContext has no in-memory receipts, chat client or worker to fall back to.
await using (var restarted = Services())
{
    await using var scope = restarted.CreateAsyncScope();
    var store = scope.ServiceProvider.GetRequiredService<DevelopmentAssignmentStore>();
    var replay = await store.RecordAsync(projectId, taskId, new(requestId, sourceId, "Stage", "Исполнить текущий этап.", runId, executionId), token);
    Check(replay == stage, "Assignment and idempotent receipt survive a full provider restart");
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    Check(await db.TaskSupplements.CountAsync(token) == 7 && !await db.ToolWorkTurns.AnyAsync(token),
        "No invented dialogue messages, native sessions or tool-work execution created by storage");
}
Console.WriteLine("PASS: recorded Stage/Standalone assignments, SQLite upgrade/restart, provenance, idempotency, scoped history and no workflow/execution effects.");
Console.WriteLine(root);

ServiceProvider Services() => new ServiceCollection().AddLogging(log => log.SetMinimumLevel(LogLevel.Error))
    .AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "test.db"))
    .AddSingleton<TaskSupplementGate>().AddScoped<DevelopmentAssignmentStore>().BuildServiceProvider();
static void Check(bool condition, string message) { if (!condition) throw new Exception(message); Console.WriteLine("PASS: " + message); }
static async Task Reject<T>(Func<Task<T>> action, string message)
{
    try { await action(); }
    catch (Exception error) when (error is ArgumentException or InvalidOperationException or KeyNotFoundException) { Check(true, message); return; }
    throw new Exception("Expected rejection: " + message);
}
