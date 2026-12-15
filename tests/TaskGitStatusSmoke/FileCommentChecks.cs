using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GitWorkspaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.GitWorkspaces;
using TodoGraph.Api.FileComments;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

internal static class FileCommentChecks
{
    public static async Task RunAsync(HttpClient http, string path, Func<Task<GitDiffSnapshot>> diff, IServiceProvider services,
        string repository, string worktree, string output, Guid projectId, Guid taskId, CancellationToken token)
    {
        var api = path + "/comments";
        var original = await diff();
        var textFile = original.Files.Single(file => file.Path == "новый & файл.txt");
        Guid runId;
        await using (var scope = services.CreateAsyncScope())
            runId = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(taskId, token))!.Id;
        var workflowBefore = await Workflow();
        var request = new SubmitTaskFileComment(Guid.NewGuid(), runId, textFile.Id, textFile.Version!, "  Замечание ко всему файлу  ");
        async Task<TaskFileCommentDetail> Post(SubmitTaskFileComment body, string? target = null)
        {
            using var response = await http.PostAsJsonAsync(target ?? api, body, token);
            Check(response.StatusCode == HttpStatusCode.OK && response.Headers.CacheControl?.NoStore == true,
                "Saved comment HTTP response: " + await response.Content.ReadAsStringAsync(token));
            return (await response.Content.ReadFromJsonAsync<TaskFileCommentDetail>(cancellationToken: token))!;
        }
        async Task Reject(SubmitTaskFileComment body, HttpStatusCode expected = HttpStatusCode.Conflict, string? target = null)
        {
            using var response = await http.PostAsJsonAsync(target ?? api, body, token);
            Check(response.StatusCode == expected, $"Expected {expected}, got {response.StatusCode}");
        }
        async Task<TaskFileCommentDetail> Detail(Guid id)
        {
            using var response = await http.GetAsync(api + "/" + id, token);
            Check(response.IsSuccessStatusCode && response.Headers.CacheControl?.NoStore == true, "Detail GET is no-store");
            return (await response.Content.ReadFromJsonAsync<TaskFileCommentDetail>(cancellationToken: token))!;
        }
        var saved = await Post(request);
        Check(saved.Id != Guid.Empty && saved.Text == request.Text.Trim() && saved.Target.RunId == runId && saved.Patch == textFile.Patch &&
            saved.Target.FileVersion == textFile.Version && saved.Target.BaseCommit == original.BaseCommit && saved.Target.Path == textFile.Path,
            "Only server-verified target and exact shown patch are stored");
        Check(await Post(request) == saved && await Detail(saved.Id) == saved, "Identical replay and detail preserve the immutable original");
        var inlineRequest = request with { RequestId = Guid.NewGuid(), Text = "Inline original source", Line = new("New", 1) };
        var inline = await Post(inlineRequest);
        Check(inline.Target.Line == new TaskFileCommentLineContext("New", 1, "<img src=x onerror=\"globalThis.__diffXss=1\">") && inline.Patch == textFile.Patch,
            "Inline line text is read from the server patch, not supplied by the client");
        Check(await Post(inlineRequest) == inline && await Detail(inline.Id) == inline, "Inline replay/detail retain exact source identity");
        await Reject(inlineRequest with { Line = null }); await Reject(inlineRequest with { Line = new("New", 2) });
        await Reject(request with { Line = new("New", 1) });
        foreach (var invalid in new[] { new TaskFileCommentLine("Old", 1), new("New", 3), new("New", 0), new("New", -1), new("Both", 1) })
            await Reject(inlineRequest with { RequestId = Guid.NewGuid(), Line = invalid }, HttpStatusCode.BadRequest);
        using (var forgedLine = await http.PostAsJsonAsync(api, new { requestId = Guid.NewGuid(), request.ExpectedRunId, request.FileId, request.ExpectedVersion,
            text = "Forged snippet", line = new { side = "New", number = 1, text = "invented source" } }, token))
            Check(forgedLine.StatusCode == HttpStatusCode.BadRequest, "Nested line text/unknown fields cannot forge authoritative context");
        var lineObservations = new List<TaskFileCommentDetail> { inline };
        foreach (var (filePath, side, number, source) in new[] { ("shared.txt", "Old", 1, "remote change"), ("shared.txt", "New", 1, "task change"),
            ("deleted.txt", "Old", 1, "deleted content"), ("no-newline.txt", "New", 1, "no newline") })
        {
            var file = original.Files.Single(item => item.Path == filePath);
            var item = await Post(inlineRequest with { RequestId = Guid.NewGuid(), FileId = file.Id, ExpectedVersion = file.Version!, Line = new(side, number) });
            Check(item.Target.Line == new TaskFileCommentLineContext(side, number, source), "Correct original file-side coordinate: " + filePath + "/" + side);
            lineObservations.Add(item);
        }
        foreach (var filePath in new[] { "binary.bin", "большой.txt", "пустой.txt", "переименованный & файл.txt" })
        {
            var file = original.Files.Single(item => item.Path == filePath);
            await Reject(inlineRequest with { RequestId = Guid.NewGuid(), FileId = file.Id, ExpectedVersion = file.Version! }, HttpStatusCode.BadRequest);
        }
        var eof = original.Files.Single(item => item.Path == "no-newline.txt");
        await Reject(inlineRequest with { RequestId = Guid.NewGuid(), FileId = eof.Id, ExpectedVersion = eof.Version!, Line = new("New", 2) }, HttpStatusCode.BadRequest);
        await Reject(request with { Text = "Different content" });
        await Reject(request with { ExpectedRunId = Guid.NewGuid() });
        await Reject(request with { RequestId = Guid.NewGuid(), ExpectedRunId = Guid.NewGuid() });
        await Reject(request with { RequestId = Guid.Empty }, HttpStatusCode.BadRequest);
        await Reject(request with { RequestId = Guid.NewGuid(), Text = "   " }, HttpStatusCode.BadRequest);
        await Reject(request with { RequestId = Guid.NewGuid(), Text = new string('a', 8001) }, HttpStatusCode.BadRequest);
        await Reject(request with { RequestId = Guid.NewGuid(), FileId = "../../outside" });
        await Reject(request with { RequestId = Guid.NewGuid(), ExpectedVersion = textFile.Version! with { Kind = "MetadataOnly" } });
        await Reject(request with { RequestId = Guid.NewGuid(), ExpectedVersion = new("HEAD", "ContentFingerprint") }, HttpStatusCode.BadRequest);
        await Reject(request, HttpStatusCode.NotFound, $"/api/projects/{Guid.NewGuid()}/tasks/{taskId}/git/comments");
        using (var unknown = await http.PostAsJsonAsync(api, new { request.RequestId, request.ExpectedRunId, request.FileId,
            request.ExpectedVersion, request.Text, path = "../../outside", patch = "forged" }, token))
            Check(unknown.StatusCode == HttpStatusCode.BadRequest, "Client cannot supply authoritative path/patch via unknown properties");
        using (var crossOrigin = new HttpRequestMessage(HttpMethod.Post, api) { Content = JsonContent.Create(request) })
        {
            crossOrigin.Headers.Add("Origin", "https://untrusted.example");
            Check((await http.SendAsync(crossOrigin, token)).StatusCode == HttpStatusCode.Forbidden, "Cross-origin notes are rejected before mutation");
        }
        var bytes = await File.ReadAllBytesAsync(Path.Combine(worktree, textFile.Path), token);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(worktree, textFile.Path), "another working edition\n", token);
            await Reject(request with { RequestId = Guid.NewGuid() });
            await Reject(inlineRequest with { RequestId = Guid.NewGuid() });
            Check(await Post(inlineRequest) == inline && await Detail(inline.Id) == inline, "Inline old source survives a real edit and exact replay");
            Check(await Detail(saved.Id) == saved && await Post(request) == saved, "Edit cannot retarget original history or replay");
            File.Delete(Path.Combine(worktree, textFile.Path));
            await Reject(request with { RequestId = Guid.NewGuid() });
            Check(await Detail(saved.Id) == saved, "Comment remains readable when the file leaves Diff");
        }
        finally { await File.WriteAllBytesAsync(Path.Combine(worktree, textFile.Path), bytes, token); }
        var moved = Path.Combine(output, "temporarily-missing-comment-worktree");
        await MoveFixtureDirectory(worktree, moved);
        try { Check(await Detail(saved.Id) == saved && await Post(request) == saved, "History/replay do not require a reachable worktree or Git"); }
        finally { await MoveFixtureDirectory(moved, worktree); }

        var observations = new List<TaskFileCommentDetail> { saved };
        foreach (var filePath in new[] { "binary.bin", "большой.txt", "пустой.txt", "deleted.txt", "переименованный & файл.txt" })
        {
            var file = (await diff()).Files.Single(item => item.Path == filePath);
            var item = await Post(request with { RequestId = Guid.NewGuid(), FileId = file.Id, ExpectedVersion = file.Version!, Text = "Заметка: " + filePath });
            Check(item.Patch == file.Patch && item.Target.FileKind == file.Kind && item.Target.FileVersion == file.Version && item.Target.OldPath == file.OldPath,
                "Metadata/limitations/old path remain authoritative for " + filePath);
            if (filePath == "большой.txt") Check(item.Target.FileVersion.Kind == "MetadataOnly" && item.Patch is null && item.Target.Limitation is not null,
                "A note on unread content never upgrades metadata-only observation to exact content identity");
            observations.Add(item);
        }
        var concurrentRequest = request with { RequestId = Guid.NewGuid(), Text = "Конкурентная отправка" };
        var concurrent = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Post(concurrentRequest)));
        Check(concurrent.All(item => item == concurrent[0]), "Concurrent equal requests append exactly once");
        Check(await Workflow() == workflowBefore, "Passive comments do not alter run, logs, artifacts, pending responses or review feedback");

        // Real current-run guard races: native Diff completes, then another DB connection changes task/run
        // before the service's short INSERT transaction. These are controlled mutations of this fixture only.
        foreach (var archive in new[] { true, false })
        {
            await using var scope = services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var reader = new AfterRead(scope.ServiceProvider.GetRequiredService<IGitDiffReader>(), async () =>
            {
                await using var other = services.CreateAsyncScope();
                var storage = other.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
                if (archive) await storage.Database.ExecuteSqlInterpolatedAsync($"UPDATE project_tasks SET IsArchived = 1 WHERE Id = {taskId}", token);
                else await storage.Database.ExecuteSqlInterpolatedAsync($"UPDATE process_runs SET Status = 'Superseded' WHERE Id = {runId}", token);
            });
            var service = new TaskFileCommentService(db, scope.ServiceProvider.GetRequiredService<IProjectRepository>(), scope.ServiceProvider.GetRequiredService<IProcessRunRepository>(), reader);
            var raceId = Guid.NewGuid();
            try
            {
                try { await service.AddAsync(projectId, taskId, request with { RequestId = raceId }, token); throw new Exception("Racing task/run state was accepted."); }
                catch (InvalidOperationException error) when (error.Message.Contains("Комментарий не сохранён", StringComparison.Ordinal)) { }
                Check(!await db.TaskFileComments.AnyAsync(row => row.TaskId == taskId && row.RequestId == raceId, token), "Atomic guard leaves no comment after the state race");
            }
            finally
            {
                if (archive) await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE project_tasks SET IsArchived = 0 WHERE Id = {taskId}", token);
                else await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE process_runs SET Status = 'Running' WHERE Id = {runId}", token);
            }
        }

        Guid noRunTaskId;
        await using (var scope = services.CreateAsyncScope())
        {
            var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
            var project = (await projects.GetByIdAsync(projectId, token))!;
            var task = project.CreateTask("Файловая заметка без процесса", []); noRunTaskId = task.Id;
            task.SetTaskContext(null, "feature/base"); task.SetWorktree(worktree, "task/actual");
            await projects.SaveChangesAsync(token);
        }
        var otherApi = $"/api/projects/{projectId}/tasks/{noRunTaskId}/git/comments";
        var noRun = await Post(request with { ExpectedRunId = null }, otherApi);
        Check(noRun.Id != saved.Id && noRun.Target.RunId is null, "Request namespace belongs to the task; a process is not required for passive notes");
        Check((await http.GetAsync(otherApi + "/" + saved.Id, token)).StatusCode == HttpStatusCode.NotFound, "Another task cannot read a known Comment ID");

        // A genuine domain/repository refresh, not just a guessed title or changed foreign key.
        Guid replacementId;
        await using (var scope = services.CreateAsyncScope())
        {
            var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>(); var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
            var project = (await projects.GetByIdAsync(projectId, token))!; var task = project.Tasks.Single(item => item.Id == taskId);
            var previous = (await runs.GetForProjectTaskAsync(taskId, token))!;
            previous.RequestStop(); previous.RecordStopResult(null); await runs.SaveAsync(taskId, previous, token);
            task.RestoreProcessRun(previous); task.RestartProcess(previous.Snapshot, previous.CurrentStageId!.Value, "Fixture history survives refresh");
            replacementId = task.CurrentProcessRun!.Id;
            await runs.ReplaceAsync(taskId, previous.Id, task.CurrentProcessRun, token);
        }
        Check(await Detail(saved.Id) == saved && await Post(request) == saved, "Task history and idempotent replay survive a genuine process replacement");
        await Reject(request with { RequestId = Guid.NewGuid() });
        var afterRefresh = await Post(request with { RequestId = Guid.NewGuid(), ExpectedRunId = replacementId, Text = "Заметка нового запуска" });
        Check(afterRefresh.Target.RunId == replacementId && saved.Target.RunId == runId, "Original and replacement context are distinct, without rewriting history");
        await using (var restarted = new ServiceCollection().AddLogging().AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(output, "test.db"))
            .AddGitWorkspaces().AddScoped<TaskFileCommentService>().BuildServiceProvider())
        {
            await using var scope = restarted.CreateAsyncScope();
            var service = scope.ServiceProvider.GetRequiredService<TaskFileCommentService>();
            Check(await service.ReadOneAsync(projectId, taskId, saved.Id, token) == saved && await service.AddAsync(projectId, taskId, request, token) == saved,
                "Independent provider restart preserves original detail/replay");
        }
        await using (var scope = services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var row = await db.TaskFileComments.AsNoTracking().SingleAsync(row => row.Id == saved.Id, token);
            db.TaskFileComments.AddRange(Enumerable.Range(0, 51).Select(i => new TaskFileCommentRecord { Id = Guid.NewGuid(), RequestId = Guid.NewGuid(),
                ProjectId = projectId, TaskId = taskId, Text = "Fixture paging " + i, TargetJson = row.TargetJson, CreatedAt = row.CreatedAt }));
            await db.SaveChangesAsync(token);
        }
        var ids = new List<Guid>(); long? before = null;
        do
        {
            using var response = await http.GetAsync(api + (before is { } cursor ? "?before=" + cursor : ""), token);
            Check(response.IsSuccessStatusCode && response.Headers.CacheControl?.NoStore == true, "History is task-scoped/no-store");
            var json = await response.Content.ReadAsStringAsync(token);
            Check(!json.Contains("\"patch\":", StringComparison.Ordinal), "History does not transfer potentially large patches until detail is requested");
            var page = JsonSerializer.Deserialize<TaskFileCommentPage>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            Check(page.Items.Count <= 50, "History page bound"); ids.AddRange(page.Items.Select(item => item.Id)); before = page.NextBefore;
        } while (before is not null);
        await using (var scope = services.CreateAsyncScope())
            Check(ids.Count == ids.Distinct().Count() && ids.Count == await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().TaskFileComments.CountAsync(row => row.TaskId == taskId, token),
                "Sequence cursor handles tied timestamps without duplicate/missing history");
        Check((await http.GetAsync(api + "?before=-1", token)).StatusCode == HttpStatusCode.BadRequest, "Invalid history cursor rejected");
        await MigrationRoundTrip();
        await File.WriteAllTextAsync(Path.Combine(output, "file-comments-result.json"), JsonSerializer.Serialize(new { saved, observations, lineObservations,
            concurrentId = concurrent[0].Id, noRun, replacementId, afterRefresh, historyCount = ids.Count, passiveWorkflowUnchanged = true,
            atomicArchiveAndRunGuards = true, currentModelAndMigrationRoundTrip = true }, new JsonSerializerOptions { WriteIndented = true }), token);
        Console.WriteLine("PASS whole-file comment API: real Git/server version+patch, immutable task history, stale rejection, replay/concurrency/restart, process refresh/no-run, metadata limits, atomic run/archive guards, ownership/CSRF/paging and migration up/down; no automatic agent/review actions.");
        Console.WriteLine("PASS inline comment API: real added/modified/deleted/EOF old/new coordinates and server-read markup source; stale/replay/history, selector identity, invalid side/range/empty/binary/metadata/rename and forged line text rejected.");

        async Task<string> Workflow()
        {
            await using var scope = services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var run = await db.ProcessRuns.AsNoTracking().SingleAsync(row => row.Id == runId, token);
            var logs = await db.ProcessRunLogEntries.AsNoTracking().Where(row => row.ProcessRunId == runId).OrderBy(row => row.Sequence).ToArrayAsync(token);
            var artifacts = await db.ProcessArtifacts.AsNoTracking().Where(row => row.ProcessRunId == runId).OrderBy(row => row.Id).ToArrayAsync(token);
            return JsonSerializer.Serialize(new { run, logs, artifacts });
        }
        async Task MigrationRoundTrip()
        {
            await using var db = new TodoGraphDbContext(new DbContextOptionsBuilder<TodoGraphDbContext>().UseSqlite("Data Source=" + Path.Combine(output, "file-comment-migration.db")).Options);
            Check(!db.Database.HasPendingModelChanges(), "Current snapshot matches the ordinary runtime model");
            var migrations = db.Database.GetMigrations().ToArray();
            var previous = migrations.TakeWhile(id => !id.EndsWith("_AddTaskFileComments", StringComparison.Ordinal)).Last();
            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync(previous, token);
            var marker = TodoGraph.Domain.Projects.Project.Create("Migration marker", repository); db.Projects.Add(marker); await db.SaveChangesAsync(token);
            await migrator.MigrateAsync(cancellationToken: token);
            Check(await db.TaskFileComments.CountAsync(token) == 0 && await db.Projects.AsNoTracking().AnyAsync(row => row.Id == marker.Id, token), "Upgrade adds only the empty comment history and preserves project data");
            await migrator.MigrateAsync(previous, token);
            Check(await db.Projects.AsNoTracking().AnyAsync(row => row.Id == marker.Id, token), "Own down migration preserves unrelated data");
            await migrator.MigrateAsync(cancellationToken: token);
            Check(await db.TaskFileComments.CountAsync(token) == 0, "Own up/down/up remains replayable");
        }
        async Task MoveFixtureDirectory(string source, string destination)
        {
            // Windows scanners can briefly retain the newly renamed fixture directory. No production
            // retry policy is involved; preserve both paths and fail after a bounded cleanup budget.
            var budget = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                try { Directory.Move(source, destination); return; }
                catch (IOException) when (budget.Elapsed < TimeSpan.FromSeconds(8) && Directory.Exists(source) && !Directory.Exists(destination))
                { await Task.Delay(50, token); }
            }
        }
    }

    private sealed class AfterRead(IGitDiffReader inner, Func<Task> callback) : IGitDiffReader
    {
        public async Task<GitDiffSnapshot> ReadAsync(string repositoryPath, string? directory, string? parentBranch, bool fetchOrigin, CancellationToken token)
        { var result = await inner.ReadAsync(repositoryPath, directory, parentBranch, fetchOrigin, token); await callback(); return result; }
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
