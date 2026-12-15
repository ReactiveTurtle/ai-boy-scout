using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using Definition = TodoGraph.Domain.Processes.Process;

var root = Directory.CreateDirectory(Path.Combine(args[0], $"criteria-storage-{Guid.NewGuid():N}")).FullName;
try
{
    await using var services = new ServiceCollection().AddTodoGraphInfrastructure(Path.Combine(root, "criteria.db"))
        .BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
    var definition = Definition.Create("Criteria storage", "Discuss the task against main");
    definition.SetOpenCodeProfile("test/model", "Return the current Stage result", null);
    var stageId = definition.Blocks[0].Stages[0].Id;
    var project = Project.Create("SQLite criteria smoke", root);
    var legacyTask = project.CreateTask("Original requirements", []);
    legacyTask.StartProcess(definition);
    legacyTask.CompleteCurrentProcessStage(new ProcessStageResult(null, null, "Review this discussion", "Historical discussion", null)
    { Artifacts = [new ProcessArtifactResult("Discussion.md", "# Historical discussion\n\nKeep the original version.")] });
    var legacyRun = legacyTask.CurrentProcessRun!;
    var legacyHash = legacyRun.Snapshot.StageSnapshots.Single().Hash;
    Guid commentId;
    await using (var scope = services.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        await db.Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(definition, CancellationToken.None);
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, CancellationToken.None);
        await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(legacyTask.Id, legacyRun, CancellationToken.None);
        var comment = await scope.ServiceProvider.GetRequiredService<IArtifactCommentRepository>()
            .AddAsync(legacyRun.Id, legacyRun.Artifacts.Single().Id, "Keep this exact historical version", null, CancellationToken.None);
        commentId = comment.Id;
        // Populate using the real repositories, then recreate the exact pre-criteria schema and upgrade it.
        var migrations = (await db.Database.GetAppliedMigrationsAsync()).ToArray();
        var criteriaMigration = Array.FindIndex(migrations, item => item.EndsWith("AddStageCompletionCriteria"));
        Check(criteriaMigration > 0, "Criteria migration was not applied.");
        await db.GetService<IMigrator>().MigrateAsync(migrations[criteriaMigration - 1]);
        db.ChangeTracker.Clear();
        await db.Database.MigrateAsync();
    }

    await using (var scope = services.CreateAsyncScope())
    {
        var saved = (await scope.ServiceProvider.GetRequiredService<IProcessRepository>().GetByIdAsync(definition.Id, CancellationToken.None))!;
        Check(saved.Blocks.Single().Stages.Single().Id == stageId && saved.Blocks[0].Stages[0].CompletionCriteria is null &&
              saved.CaptureSnapshot().StageSnapshots.Single().Hash == legacyHash, "Migration changed an old Stage identity/criterion/hash.");
        var old = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(legacyTask.Id, CancellationToken.None))!;
        var comments = await scope.ServiceProvider.GetRequiredService<IArtifactCommentRepository>().ListAsync(old.Id, CancellationToken.None);
        Check(old.Id == legacyRun.Id && old.Status == ProcessRunStatus.WaitingForUser && old.CurrentUserPrompt == "Review this discussion" &&
              old.Snapshot.StageSnapshots.Single().Hash == legacyHash && old.Snapshot.StageSnapshots.Single().CompletionCriteria is null &&
              old.TaskLog.Single().Text == "Historical discussion" && old.Artifacts.Single().Content.Contains("Keep the original version.") &&
              comments.Single().Id == commentId, "Migration changed an existing run, its snapshot or its historical artifacts/comments.");
    }

    const string firstCriteria = "Пользователь подтвердил актуальные артефакты.\nНет необъяснённых терминов.";
    const string revisedCriteria = "После fetch оценено влияние новых коммитов main.\nПользователь готов продолжать.";
    var first = await StartWithCriteria(firstCriteria, "First criterion-bearing task");
    await using (var scope = services.CreateAsyncScope())
    {
        var definitions = scope.ServiceProvider.GetRequiredService<IProcessRepository>();
        var tracked = (await definitions.GetByIdAsync(definition.Id, CancellationToken.None))!;
        var untracked = (await definitions.ListAsync(CancellationToken.None)).Single();
        Check(tracked.Blocks[0].Stages[0].CompletionCriteria == firstCriteria && untracked.Blocks[0].Stages[0].CompletionCriteria == firstCriteria,
            "Tracking or no-tracking catalog reconstruction lost the backing-field criterion.");
    }
    var firstReload = await ReadRun(first.TaskId);
    Check(firstReload.Id == first.RunId && firstReload.Snapshot.StageSnapshots.Single().CompletionCriteria == firstCriteria,
        "A fresh repository scope lost the run's captured criterion.");
    var same = await StartWithCriteria(firstCriteria, "Shared criterion-bearing snapshot");
    Check(same.Hash == first.Hash, "Identical criteria created different content hashes.");
    var revised = await StartWithCriteria(revisedCriteria, "Revised criterion-bearing task");
    Check(revised.Hash != first.Hash && (await ReadRun(first.TaskId)).Snapshot.StageSnapshots.Single().CompletionCriteria == firstCriteria &&
          (await ReadRun(revised.TaskId)).Snapshot.StageSnapshots.Single().CompletionCriteria == revisedCriteria,
        "Editing the catalog changed an earlier run or failed to persist the new snapshot.");
    var cleared = await StartWithCriteria(null, "No configured criterion");
    Check(cleared.Hash == legacyHash && (await ReadRun(cleared.TaskId)).Snapshot.StageSnapshots.Single().CompletionCriteria is null,
        "Clearing the criterion did not persist null and reuse the original pre-criteria snapshot format.");
    await using (var scope = services.CreateAsyncScope())
    {
        var definitions = scope.ServiceProvider.GetRequiredService<IProcessRepository>();
        var saved = (await definitions.GetByIdAsync(definition.Id, CancellationToken.None))!;
        var snapshots = await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().ProcessStageSnapshots.AsNoTracking().ToArrayAsync();
        Check(saved.Blocks[0].Stages[0].CompletionCriteria is null && snapshots.Length == 3 && snapshots.Count(item => item.Hash == first.Hash) == 1,
            "Catalog clearing was not durable or storage deduplication merged/doubled snapshot content incorrectly.");
    }

    // Replacing a run must preserve the original criterion in the historical run, independently of the current catalog.
    await using (var scope = services.CreateAsyncScope())
    {
        var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
        var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
        var savedProject = (await projects.GetByIdAsync(project.Id, CancellationToken.None))!;
        var task = savedProject.Tasks.Single(item => item.Id == first.TaskId);
        var run = (await runs.GetForProjectTaskAsync(task.Id, CancellationToken.None))!;
        task.RestoreProcessRun(run);
        run.RequestStop();
        run.RecordStopResult(null);
        await runs.SaveAsync(task.Id, run, CancellationToken.None);
        var currentDefinition = (await scope.ServiceProvider.GetRequiredService<IProcessRepository>().GetByIdAsync(definition.Id, CancellationToken.None))!;
        task.RestartProcess(currentDefinition.CaptureSnapshot(), currentDefinition.Blocks[0].Stages[0].Id, "Fixture-selected continuation Stage");
        await runs.ReplaceAsync(task.Id, run.Id, task.CurrentProcessRun!, CancellationToken.None);
    }
    await using (var scope = services.CreateAsyncScope())
    {
        var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
        var history = (await runs.ListSupersededAsync(first.TaskId, CancellationToken.None)).Single();
        var current = (await runs.GetForProjectTaskAsync(first.TaskId, CancellationToken.None))!;
        Check(history.Id == first.RunId && history.Snapshot.StageSnapshots.Single().CompletionCriteria == firstCriteria &&
              current.Id != history.Id && current.Snapshot.StageSnapshots.Single().CompletionCriteria is null,
            "Run replacement/history lost or changed the original completion criterion.");
    }

    // Simulate a missing/corrupt persisted criterion while retaining its valid original hash.
    await using (var scope = services.CreateAsyncScope())
        await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().ProcessStageSnapshots.Where(item => item.Hash == revised.Hash)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.CompletionCriteria, (string?)null));
    await RejectAsync<ArgumentException>(async () => { await ReadRun(revised.TaskId); }, "A missing stored criterion passed snapshot hash validation.");
    Guid rejectedTaskId;
    await using (var scope = services.CreateAsyncScope())
    {
        var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
        var savedProject = (await projects.GetByIdAsync(project.Id, CancellationToken.None))!;
        var task = savedProject.CreateTask("Reject corrupt snapshot reuse", []);
        await projects.SaveChangesAsync(CancellationToken.None);
        rejectedTaskId = task.Id;
        var currentDefinition = (await scope.ServiceProvider.GetRequiredService<IProcessRepository>().GetByIdAsync(definition.Id, CancellationToken.None))!;
        currentDefinition.Blocks[0].UpdateStageCompletionCriteria(stageId, revisedCriteria);
        task.StartProcess(currentDefinition);
        await RejectAsync<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<IProcessRunRepository>()
            .SaveAsync(task.Id, task.CurrentProcessRun!, CancellationToken.None), "A corrupt reused content hash passed the collision guard.",
            "A stage snapshot hash collision was detected in storage.");
    }
    await using (var scope = services.CreateAsyncScope())
    {
        var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
        var currentDefinition = (await scope.ServiceProvider.GetRequiredService<IProcessRepository>().GetByIdAsync(definition.Id, CancellationToken.None))!;
        Check(await runs.GetForProjectTaskAsync(rejectedTaskId, CancellationToken.None) is null &&
              currentDefinition.Blocks[0].Stages[0].CompletionCriteria is null, "A rejected snapshot reuse partially saved its run or catalog changes.");
        await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().ProcessStageSnapshots.Where(item => item.Hash == revised.Hash)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.CompletionCriteria, revisedCriteria));
    }
    Check((await ReadRun(revised.TaskId)).Snapshot.StageSnapshots.Single().CompletionCriteria == revisedCriteria,
        "Restoring valid persisted content did not restore snapshot reconstruction.");
    Console.WriteLine("PASS: real SQLite fresh/populated migrations, tracked/no-tracking backing-field reads, multiline criteria round trips, catalog edit/clear, immutable current/history snapshots, content deduplication, corruption rejection and atomic failed saves.");

    async Task<ProcessRun> ReadRun(Guid taskId)
    {
        await using var scope = services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(taskId, CancellationToken.None))!;
    }

    async Task<(Guid TaskId, Guid RunId, string Hash)> StartWithCriteria(string? criteria, string description)
    {
        await using var scope = services.CreateAsyncScope();
        var definitions = scope.ServiceProvider.GetRequiredService<IProcessRepository>();
        var currentDefinition = (await definitions.GetByIdAsync(definition.Id, CancellationToken.None))!;
        currentDefinition.Blocks[0].UpdateStageCompletionCriteria(stageId, criteria);
        await definitions.SaveChangesAsync(CancellationToken.None);
        var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
        var savedProject = (await projects.GetByIdAsync(project.Id, CancellationToken.None))!;
        var task = savedProject.CreateTask(description, []);
        task.StartProcess(currentDefinition);
        await projects.SaveChangesAsync(CancellationToken.None);
        var run = task.CurrentProcessRun!;
        await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, run, CancellationToken.None);
        return (task.Id, run.Id, run.Snapshot.StageSnapshots.Single().Hash);
    }
}
finally
{
    SqliteConnection.ClearAllPools();
    Directory.Delete(root, true);
}

static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
static async Task RejectAsync<TException>(Func<Task> action, string message, string? expectedMessage = null) where TException : Exception
{
    try { await action(); }
    catch (TException exception) when (expectedMessage is null || exception.Message == expectedMessage) { return; }
    throw new InvalidOperationException(message);
}
