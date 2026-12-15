using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using GitWorkspaces;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.GitWorkspaces;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.FileComments;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;
using Definition = TodoGraph.Domain.Processes.Process;

if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
var output = Path.GetFullPath(Path.Combine("artifacts", "task-file-review", Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(output);
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(4)); var token = deadline.Token;
var repository = Path.Combine(output, "repo"); var worktree = Path.Combine(output, "worktree"); Directory.CreateDirectory(repository);
await Git(repository, "init", "--initial-branch=main"); await Git(repository, "config", "user.name", "Review fixture");
await Git(repository, "config", "user.email", "fixture@example.invalid");
await File.WriteAllTextAsync(Path.Combine(repository, "code.txt"), "base\n", token);
await Git(repository, "add", "."); await Git(repository, "commit", "-m", "base");
await Git(repository, "update-ref", "refs/remotes/origin/main", await Git(repository, "rev-parse", "HEAD"));
await Git(repository, "-c", "branch.autoSetupMerge=false", "worktree", "add", "-b", "task/review", worktree, "main");
await File.WriteAllTextAsync(Path.Combine(worktree, "code.txt"), "original dirty code\n", token);
await File.WriteAllTextAsync(Path.Combine(worktree, "large.txt"), new string('x', 2 * 1024 * 1024 + 10), token);
var head = await Git(worktree, "rev-parse", "HEAD");
var gitdir = await Git(worktree, "rev-parse", "--absolute-git-dir"); var index = await File.ReadAllBytesAsync(Path.Combine(gitdir, "index"), token);
var database = Path.Combine(output, "test.db");
var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Error);
builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(database).AddGitWorkspaces();
builder.Services.AddSingleton<ProcessRunCancellation>(); builder.Services.AddScoped<TaskFileCommentService>().AddScoped<TaskFileReviewService>();
await using var app = builder.Build();
app.Use(async (context, next) =>
{
    if (context.Request.Headers["X-Fixture-Lose-Reply"] != "1") { await next(context); return; }
    var original = context.Response.Body; await using var sink = new MemoryStream(); context.Response.Body = sink;
    try { await next(context); }
    finally { context.Abort(); context.Response.Body = original; }
});
app.MapTaskFileCommentEndpoints(); app.MapTaskGitEndpoints();
Guid projectId; Guid processId;
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); await db.Database.MigrateAsync(token);
    Check(!db.Database.HasPendingModelChanges(), "Runtime/snapshot drift");
    var definition = CreateDefinition(); processId = definition.Id;
    await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(definition, token);
    var project = Project.Create("File review fixture", repository); projectId = project.Id;
    await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, token);
}
await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
string Api(Guid task) => $"/api/projects/{projectId}/tasks/{task}/git/comments";
async Task<Guid> NewTask(bool start = true, bool review = true)
{
    await using var scope = app.Services.CreateAsyncScope();
    var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>(); var project = (await projects.GetByIdAsync(projectId, token))!;
    var task = project.CreateTask("Review a saved original file note", []); task.SetTaskContext(null, "main"); task.SetWorktree(worktree, "task/review");
    if (start)
    {
        task.StartProcess((await scope.ServiceProvider.GetRequiredService<IProcessRepository>().GetByIdAsync(processId, token))!);
        if (review) EnterReview(task);
        else task.CompleteCurrentProcessStage(new(null, null, "A development question, not review", "Need input", null));
    }
    await projects.SaveChangesAsync(token);
    if (start) await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, task.CurrentProcessRun!, token);
    return task.Id;
}
async Task<ProcessRun> Run(Guid task)
{
    await using var scope = app.Services.CreateAsyncScope(); return (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(task, token))!;
}
async Task<TaskFileCommentDetail> Note(Guid task, string text, string path = "code.txt", Guid? expectedRun = null, TaskFileCommentLine? line = null)
{
    await using var scope = app.Services.CreateAsyncScope();
    var diff = await scope.ServiceProvider.GetRequiredService<IGitDiffReader>().ReadAsync(repository, worktree, "main", false, token);
    var file = diff.Files.Single(item => item.Path == path);
    var run = await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(task, token);
    using var response = await http.PostAsJsonAsync(Api(task), new SubmitTaskFileComment(Guid.NewGuid(), expectedRun ?? run?.Id, file.Id, file.Version!, text, line), token);
    Check(response.IsSuccessStatusCode, "Note: " + await response.Content.ReadAsStringAsync(token));
    return (await response.Content.ReadFromJsonAsync<TaskFileCommentDetail>(cancellationToken: token))!;
}
async Task<SubmitTaskFileReview> Request(Guid task, params Guid[] ids)
{
    var run = await Run(task); return new(Guid.NewGuid(), run.Id, run.CurrentStageExecutionId!.Value, run.PendingInteractionId!.Value, ids);
}
async Task<TaskFileReviewReceipt> Post(Guid task, SubmitTaskFileReview request)
{
    using var response = await http.PostAsJsonAsync(Api(task) + "/review-submissions", request, token);
    Check(response.StatusCode == HttpStatusCode.OK && response.Headers.CacheControl?.NoStore == true, "Submit: " + await response.Content.ReadAsStringAsync(token));
    return (await response.Content.ReadFromJsonAsync<TaskFileReviewReceipt>(cancellationToken: token))!;
}
async Task Reject(Guid task, SubmitTaskFileReview request, HttpStatusCode status = HttpStatusCode.Conflict)
{
    var before = Fingerprint(await Run(task));
    using var response = await http.PostAsJsonAsync(Api(task) + "/review-submissions", request, token);
    Check(response.StatusCode == status, $"Expected {status}, got {response.StatusCode}: {await response.Content.ReadAsStringAsync(token)}");
    Check(Fingerprint(await Run(task)) == before, "Rejected request changed the run");
}
var taskId = await NewTask();
var selected = await Note(taskId, "Selected exact original <script>fixture only</script>", line: new("New", 1));
var unselected = await Note(taskId, "UNSUBMITTED-SECRET-NOTE");
var weak = await Note(taskId, "Metadata limitation", "large.txt");
var req = await Request(taskId, selected.Id, weak.Id); var before = await Run(taskId);
await Reject(taskId, req with { InteractionId = Guid.NewGuid() });
await Reject(taskId, req with { ExpectedRunId = Guid.NewGuid() });
await Reject(taskId, req with { StageExecutionId = Guid.NewGuid() });
await Reject(taskId, req with { CommentIds = [] }, HttpStatusCode.BadRequest);
await Reject(taskId, req with { CommentIds = [selected.Id, selected.Id] }, HttpStatusCode.BadRequest);
await Reject(taskId, req with { CommentIds = [Guid.NewGuid()] }, HttpStatusCode.BadRequest);
await Reject(taskId, req with { RequestId = Guid.Empty }, HttpStatusCode.BadRequest);
using (var forged = await http.PostAsJsonAsync(Api(taskId) + "/review-submissions", new { req.RequestId, req.ExpectedRunId, req.StageExecutionId, req.InteractionId, req.CommentIds, patch = "forged" }, token))
    Check(forged.StatusCode == HttpStatusCode.BadRequest, "Unknown context field accepted");
using (var cross = new HttpRequestMessage(HttpMethod.Post, Api(taskId) + "/review-submissions") { Content = JsonContent.Create(req) })
{
    cross.Headers.Add("Origin", "https://untrusted.example"); Check((await http.SendAsync(cross, token)).StatusCode == HttpStatusCode.Forbidden, "CSRF guard");
}
using (var foreign = await http.PostAsJsonAsync($"/api/projects/{Guid.NewGuid()}/tasks/{taskId}/git/comments/review-submissions", req, token))
    Check(foreign.StatusCode == HttpStatusCode.NotFound, "Project ownership");
var otherTask = await NewTask(); var foreignNote = await Note(otherTask, "Other task");
await Reject(taskId, req with { CommentIds = [foreignNote.Id] }, HttpStatusCode.BadRequest);

var lostTask = await NewTask(); var lostNote = await Note(lostTask, "Real committed submission with lost HTTP reply"); var lostRequest = await Request(lostTask, lostNote.Id);
using (var lost = new HttpRequestMessage(HttpMethod.Post, Api(lostTask) + "/review-submissions") { Content = JsonContent.Create(lostRequest) })
{
    lost.Headers.Add("X-Fixture-Lose-Reply", "1");
    try { using var unexpected = await http.SendAsync(lost, token); throw new Exception("Fixture did not lose the reply"); }
    catch (HttpRequestException) { }
}
await using (var scope = app.Services.CreateAsyncScope())
    Check(await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().TaskFileReviewSubmissions.AnyAsync(row => row.TaskId == lostTask && row.RequestId == lostRequest.RequestId, token),
        "Lost-response request was not actually committed");
var recovered = await Post(lostTask, lostRequest);
Check((await Run(lostTask)).Artifacts.Count(item => item.DocumentType == ArtifactDocumentType.ReviewFeedback) == 1 && recovered.RequestId == lostRequest.RequestId,
    "Lost-response replay duplicated a submission");

// Real file disappearance: historical original remains the submitted target, not a new binding.
File.Delete(Path.Combine(worktree, "code.txt"));
var receipt = await Post(taskId, req); var after = await Run(taskId);
var feedback = after.Artifacts.Single(item => item.Id == receipt.FeedbackArtifactId);
Check(after.Status == ProcessRunStatus.Running && after.CurrentStageExecutionId == before.CurrentStageExecutionId && after.LastUserAction is null &&
    after.Artifacts.Count == before.Artifacts.Count + 1 && feedback.DocumentType == ArtifactDocumentType.ReviewFeedback &&
    feedback.ReviewDetails!.CommentIds.ToHashSet().SetEquals(req.CommentIds), "Host feedback/resume/IDs");
Check(!feedback.Content.Contains(unselected.Text) && feedback.Content.Contains("NotChecked") && feedback.Content.Contains("MetadataOnly"), "Selection/limitations");
var jsonLine = feedback.Content.Split('\n').First(line => line.StartsWith('{'));
using (var parsed = JsonDocument.Parse(jsonLine))
{
    var original = parsed.RootElement.GetProperty("original");
    Check(parsed.RootElement.GetProperty("targetKind").GetString() == "DiffLine" &&
        original.GetProperty("target").GetProperty("line").GetProperty("text").GetString() == selected.Target.Line!.Text &&
        original.GetProperty("target").GetProperty("line").GetProperty("number").GetInt32() == 1, "Inline target/source is retained through explicit submission after file disappearance");
    Check(original.GetProperty("patch").GetString() == selected.Patch && original.GetProperty("text").GetString() == selected.Text &&
        original.GetProperty("target").GetProperty("fileVersion").GetProperty("id").GetString() == selected.Target.FileVersion.Id, "Original exact data");
}
var afterFingerprint = Fingerprint(after);
var parallel = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => Post(taskId, req)));
Check(parallel.All(value => JsonSerializer.Serialize(value) == JsonSerializer.Serialize(receipt)) && Fingerprint(await Run(taskId)) == afterFingerprint,
    "Concurrent replay creates no feedback/log/turn duplicates");
await Reject(taskId, req with { CommentIds = [selected.Id] });
await Reject(taskId, req with { RequestId = Guid.NewGuid() });
using (var get = await http.GetAsync(Api(taskId) + "/review-submissions/" + req.RequestId, token))
    Check(get.IsSuccessStatusCode && get.Headers.CacheControl?.NoStore == true, "Receipt GET");
using (var get = await http.GetAsync(Api(otherTask) + "/review-submissions/" + req.RequestId, token)) Check(get.StatusCode == HttpStatusCode.NotFound, "Task receipt scope");
await using (var restarted = new ServiceCollection().AddLogging().AddTodoGraphApplication().AddTodoGraphInfrastructure(database).AddScoped<TaskFileReviewService>().BuildServiceProvider())
{
    await using var scope = restarted.CreateAsyncScope();
    Check(JsonSerializer.Serialize(await scope.ServiceProvider.GetRequiredService<TaskFileReviewService>().SubmitAsync(projectId, taskId, req, token)) == JsonSerializer.Serialize(receipt), "Provider restart replay");
}
await File.WriteAllTextAsync(Path.Combine(worktree, "code.txt"), "original dirty code\n", token);

// Domain knows submitted IDs independent of the storage type; mixed file + Markdown replies evolve together.
var markdownId = Guid.NewGuid(); after.RecordReviewFeedback(after.CurrentStageExecutionId!.Value, "Fixture Markdown feedback", [markdownId]);
var allIds = req.CommentIds.Append(markdownId).ToArray();
ProcessArtifactResult Resolution(Guid? previous, IEnumerable<Guid> ids, ReviewCommentOutcome outcome) => new("Review.md", "# Actual fixture response", previous)
    { DocumentType = ArtifactDocumentType.ReviewResolution, ReviewResponses = ids.Select(id => new ReviewCommentResponse(id, outcome, "Fixture applicability analysis", "Fixture source inspected", "Fixture regression specified")).ToArray() };
RejectDomain(() => after.PublishWorkArtifact(after.CurrentStageExecutionId!.Value, Resolution(null, [unselected.Id], ReviewCommentOutcome.Planned)));
var report = after.PublishWorkArtifact(after.CurrentStageExecutionId!.Value, Resolution(null, allIds, ReviewCommentOutcome.Planned));
RejectDomain(() => after.PublishWorkArtifact(after.CurrentStageExecutionId!.Value, Resolution(report.Id, [markdownId], ReviewCommentOutcome.Rejected)));
var revised = after.PublishWorkArtifact(after.CurrentStageExecutionId!.Value, Resolution(report.Id, allIds, ReviewCommentOutcome.Rejected));
Check(revised.ReviewDetails!.CommentIds.ToHashSet().SetEquals(allIds) && revised.SourceArtifactId == report.Id, "Mixed ID resolution revisions");

// Force the LAST receipt insert to fail: the already-saved feedback/run must roll back too.
var rollbackTask = await NewTask(); var rollbackNote = await Note(rollbackTask, "Rollback"); var rollbackRequest = await Request(rollbackTask, rollbackNote.Id);
var rollbackBefore = Fingerprint(await Run(rollbackTask));
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER fail_review_receipt BEFORE INSERT ON task_file_review_submissions BEGIN SELECT RAISE(ABORT, 'fixture receipt failure'); END;", token);
    try
    {
        using var failed = await http.PostAsJsonAsync(Api(rollbackTask) + "/review-submissions", rollbackRequest, token);
        Check(failed.StatusCode == HttpStatusCode.ServiceUnavailable, "Expected receipt storage failure");
    }
    finally { await db.Database.ExecuteSqlRawAsync("DROP TRIGGER fail_review_receipt", token); }
    Check(!await db.TaskFileReviewSubmissions.AnyAsync(row => row.TaskId == rollbackTask, token), "Rolled-back receipt exists");
}
Check(Fingerprint(await Run(rollbackTask)) == rollbackBefore, "Receipt failure left resumed run/feedback/log");
await Post(rollbackTask, rollbackRequest);

// Different providers have no shared in-process ChangeAsync mutex. SQLite still commits one exact receipt/turn.
var crossHostTask = await NewTask(); var crossHostNote = await Note(crossHostTask, "Independent providers"); var crossHostRequest = await Request(crossHostTask, crossHostNote.Id);
await using (var left = new ServiceCollection().AddLogging().AddTodoGraphApplication().AddTodoGraphInfrastructure(database).AddScoped<TaskFileReviewService>().BuildServiceProvider())
await using (var right = new ServiceCollection().AddLogging().AddTodoGraphApplication().AddTodoGraphInfrastructure(database).AddScoped<TaskFileReviewService>().BuildServiceProvider())
{
    var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    Task<TaskFileReviewReceipt> Send(ServiceProvider provider) => Task.Run(async () =>
    {
        await start.Task; await using var scope = provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<TaskFileReviewService>().SubmitAsync(projectId, crossHostTask, crossHostRequest, token);
    }, token);
    var a = Send(left); var b = Send(right); start.SetResult();
    var receipts = await Task.WhenAll(a, b);
    Check(JsonSerializer.Serialize(receipts[0]) == JsonSerializer.Serialize(receipts[1]) &&
        (await Run(crossHostTask)).Artifacts.Count(item => item.DocumentType == ArtifactDocumentType.ReviewFeedback) == 1, "Cross-provider receipt/feedback duplicates");
}

var toolTask = await NewTask(); var toolNote = await Note(toolTask, "Unsupported tool mode"); var toolRequest = await Request(toolTask, toolNote.Id);
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    db.ToolWorkRuns.Add(new ToolWorkRunRecord { RunId = toolRequest.ExpectedRunId, TaskId = toolTask, RequestId = Guid.NewGuid(), CoordinatorModel = "fixture/model", CreatedAt = DateTimeOffset.UtcNow }); await db.SaveChangesAsync(token);
}
await Reject(toolTask, toolRequest);
var archiveTask = await NewTask(); var archiveNote = await Note(archiveTask, "Archived"); var archiveRequest = await Request(archiveTask, archiveNote.Id);
await using (var scope = app.Services.CreateAsyncScope()) await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.ExecuteSqlInterpolatedAsync($"UPDATE project_tasks SET IsArchived = 1 WHERE Id = {archiveTask}", token);
await Reject(archiveTask, archiveRequest);

var wrongStage = await NewTask(review: false); var wrongStageNote = await Note(wrongStage, "Not a review question");
await Reject(wrongStage, await Request(wrongStage, wrongStageNote.Id));
var historicTask = await NewTask(start: false); var beforeRunNote = await Note(historicTask, "Saved before any process");
Check(beforeRunNote.Target.RunId is null, "No-run source context");
await using (var scope = app.Services.CreateAsyncScope())
{
    var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
    var task = (await projects.GetByIdAsync(projectId, token))!.Tasks.Single(item => item.Id == historicTask);
    task.StartProcess((await scope.ServiceProvider.GetRequiredService<IProcessRepository>().GetByIdAsync(processId, token))!); EnterReview(task);
    await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, task.CurrentProcessRun!, token);
}
var historicReceipt = await Post(historicTask, await Request(historicTask, beforeRunNote.Id));
var historicFeedback = (await Run(historicTask)).Artifacts.Single(item => item.Id == historicReceipt.FeedbackArtifactId);
using (var historical = JsonDocument.Parse(historicFeedback.Content.Split('\n').First(line => line.StartsWith('{'))))
    Check(historical.RootElement.GetProperty("original").GetProperty("target").GetProperty("runId").ValueKind == JsonValueKind.Null,
        "Submission silently rebound a no-run note to receiving run");

var oversizedTask = await NewTask(); var oversizedNote = await Note(oversizedTask, "Too large original patch");
await using (var scope = app.Services.CreateAsyncScope())
    await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().TaskFileComments.Where(row => row.Id == oversizedNote.Id)
        .ExecuteUpdateAsync(update => update.SetProperty(row => row.Patch, new string('x', 1024 * 1024 + 1)), token);
await Reject(oversizedTask, await Request(oversizedTask, oversizedNote.Id), HttpStatusCode.BadRequest);
// Controlled oversized stored fixture tests the envelope bound, not an assertion about native Git generating this patch.

// A previously successful request remains a receipt even after real process replacement/archive.
await using (var scope = app.Services.CreateAsyncScope())
{
    var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>(); var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
    var task = (await projects.GetByIdAsync(projectId, token))!.Tasks.Single(item => item.Id == taskId);
    var current = (await runs.GetForProjectTaskAsync(taskId, token))!; current.RequestStop(); current.RecordStopResult(null); await runs.SaveAsync(taskId, current, token);
    task.RestoreProcessRun(current); task.RestartProcess(current.Snapshot, current.CurrentStageId!.Value, "Fixture replacement");
    await runs.ReplaceAsync(taskId, current.Id, task.CurrentProcessRun!, token);
    await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.ExecuteSqlInterpolatedAsync($"UPDATE project_tasks SET IsArchived = 1 WHERE Id = {taskId}", token);
}
Check(JsonSerializer.Serialize(await Post(taskId, req)) == JsonSerializer.Serialize(receipt), "Replay after replacement/archive");

// Schema up/down is checked on a disposable copy, preserving original evidence.
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    var migrations = (await db.Database.GetAppliedMigrationsAsync(token)).ToArray(); var migration = Array.FindIndex(migrations, name => name.EndsWith("AddTaskFileReviewSubmissions"));
    Check(migration > 0 && migrations.Count(name => name.EndsWith("AddTaskFileReviewSubmissions", StringComparison.Ordinal)) == 1, "Named submission migration exists exactly once with a predecessor");
    var originalTargets = await db.TaskFileComments.AsNoTracking().OrderBy(row => row.Id).Select(row => new { row.Id, row.TargetJson }).ToArrayAsync(token);
    var backup = Path.Combine(output, "migration.db");
    await db.Database.ExecuteSqlInterpolatedAsync($"VACUUM INTO {backup}", token);
    await using var copied = new TodoGraphDbContext(new DbContextOptionsBuilder<TodoGraphDbContext>().UseSqlite("Data Source=" + backup).Options);
    await copied.GetService<IMigrator>().MigrateAsync(migrations[migration - 1], token);
    await copied.Database.OpenConnectionAsync(token);
    await using (var command = copied.Database.GetDbConnection().CreateCommand())
    {
        command.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='task_file_review_submissions'";
        Check(Convert.ToInt32(await command.ExecuteScalarAsync(token)) == 0, "Named submission table actually disappears on down");
    }
    await copied.Database.MigrateAsync(token);
    Check(!copied.Database.HasPendingModelChanges() && await copied.TaskFileComments.AnyAsync(token), "Migration down/up preserves notes/model");
    var upgradedTargets = await copied.TaskFileComments.AsNoTracking().OrderBy(row => row.Id).Select(row => new { row.Id, row.TargetJson }).ToArrayAsync(token);
    Check(JsonSerializer.Serialize(originalTargets) == JsonSerializer.Serialize(upgradedTargets), "All WholeFile and DiffLine immutable target JSON survives the migration round-trip");
}
var finalIndex = await File.ReadAllBytesAsync(Path.Combine(gitdir, "index"), token);
Check(await Git(worktree, "rev-parse", "HEAD") == head && index.SequenceEqual(finalIndex), "No HEAD/index mutations");
await app.StopAsync(token);
await ReviewTransportChecks.RunAsync(output, repository, worktree, token);
await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { receipt, unselectedId = unselected.Id,
    httpSqlite = "PASS", replayParallelRestartReplacement = "PASS", transactionRollback = "PASS", domainMixedResponses = "PASS", migration = "PASS",
    transport = "PASS", liveModelCalled = false, acceptanceGatesImplemented = false }), token);
Console.WriteLine("PASS file-review HTTP/SQLite/Git submission, ownership/CSRF/wait/mode, immutable selected originals, atomic feedback+resume+receipt, parallel/restart/replacement replay, rollback/migration, mixed exact-ID ReviewResolution and agent transport: " + output);

static Definition CreateDefinition()
{
    var process = Definition.Create("Ordinary file review", "Develop within the accepted scope"); process.SetOpenCodeProfile("fixture/model", "Do not invent acceptance", null);
    var block = process.Blocks[0]; var review = block.AddStage("Internal review", "Assess submitted feedback; ask for human acceptance");
    block.ConfigureStageBehavior(review.Id, "The human accepts the result", new([new("finish", "Accepted", null, true)], [],
        [new("approve", "Accept", true), new("revise", "Revise", false, ArtifactDocumentType.EngineeringDecisions)], true));
    return process;
}
static void EnterReview(ProjectTask task)
{
    task.CompleteCurrentProcessStage(new(null, null, null, "Development prepared", null) { Artifacts = [new("Engineering.md", "# Existing implementation") { DocumentType = ArtifactDocumentType.EngineeringDecisions }] });
    task.CompleteCurrentProcessStage(new(null, null, "Review the result", "Waiting for human review", null) { Decision = new(false, "Review needed", null) });
}
static string Fingerprint(ProcessRun run) => JsonSerializer.Serialize(new { run.Id, run.Status, run.CurrentStageExecutionId, run.PendingInteractionId, run.PendingUserResponse, run.LastUserAction, run.TaskLog, run.Artifacts });
static void Check(bool value, string message) { if (!value) throw new Exception(message); }
static void RejectDomain(Action action) { try { action(); } catch (Exception error) when (error is ArgumentException or InvalidOperationException) { return; } throw new Exception("Unsubmitted/dropped ID accepted"); }
static async Task<string> Git(string directory, params string[] args)
{
    var start = new ProcessStartInfo("git") { WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var arg in args) start.ArgumentList.Add(arg);
    using var process = System.Diagnostics.Process.Start(start)!; var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync();
    await process.WaitForExitAsync(); var text = await stdout; if (process.ExitCode != 0) throw new Exception("Git " + string.Join(' ', args) + ": " + await stderr); return text.Trim();
}
