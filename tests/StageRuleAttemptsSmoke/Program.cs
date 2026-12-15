using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.RuleReviews;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.RuleReviews;
using static Flow;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
var root = Directory.CreateDirectory(Path.Combine("artifacts", "stage-rule-attempts", Guid.NewGuid().ToString("N"))).FullName;
var flow = new Flow(root, await Fixture.StartAsync(Path.Combine(root, "test.db"))); await flow.InitAsync();
var target = await flow.NewAsync(); await flow.SeedArtifactAsync(target);
var filePath = Path.Combine(flow.DirectoryPath, "evidence.txt"); await File.WriteAllTextAsync(filePath, "Original file edition");
var request = await flow.RequestAsync(target, new StageRuleSelectedFile("evidence.txt", RuleReviewInputs.Hash("Original file edition")));
await StatusAsync(await flow.PostAsync(target, request with { ExpectedStateHash = new string('f', 64) }), HttpStatusCode.Conflict);
await StatusAsync(await flow.PostAsync(target, request with { ExpectedPlanHash = new string('f', 64) }), HttpStatusCode.Conflict);
await StatusAsync(await flow.PostAsync(target, request with { Files = [new("evidence.txt", new string('0', 64))] }), HttpStatusCode.Conflict);
await flow.AbsentAsync(request.RequestId);
await using (var otherHost = await Fixture.StartAsync(flow.Database))
{
    var responses = await Task.WhenAll(flow.PostAsync(target, request), otherHost.Http.PostAsJsonAsync(target.Route + "/attempts", request, Json));
    Check(await BodyAsync(responses[0]) == await BodyAsync(responses[1]), "Two hosts created different attempts.");
}
var saved = await flow.CreateAsync(target, request); var roundId = Id(saved); var attempts = AttemptIds(saved);
Check(attempts.Length == 2 && attempts.Distinct().Count() == 2, "Exact attempt coverage failed.");
using (var doc = JsonDocument.Parse(saved))
{
    var data = doc.RootElement.GetProperty("inputs"); var materials = data.GetProperty("materials");
    Check(data.GetProperty("files")[0].GetProperty("content").GetString() == "Original file edition", "File edition not saved.");
    Check(materials.GetProperty("artifacts")[0].GetProperty("content").GetString() == "# Original evidence", "Artifact content missing.");
    Check(materials.GetProperty("comments")[0].GetProperty("text").GetString() == "Original comment", "Comment missing.");
    Check(materials.GetProperty("task").GetProperty("images")[0].GetProperty("content").GetBytesFromBase64().SequenceEqual(new byte[] { 1, 2, 3 }), "Image bytes missing.");
    Check(data.GetProperty("model").GetString() == "fixture/checker" && data.GetProperty("variant").GetString() == "high", "Profile changed.");
}
Check(await BodyAsync(await flow.Fixture.Http.GetAsync(target.Route + "/attempts/" + roundId)) == saved, "Read differs from capture.");
await StatusAsync(await flow.PostAsync(target, request with { Model = "fixture/other" }), HttpStatusCode.Conflict);
await StatusAsync(await flow.PostAsync(target, request with { Variant = null }), HttpStatusCode.Conflict);
await StatusAsync(await flow.PostAsync(target, request with { Files = [] }), HttpStatusCode.Conflict);
await flow.EditTaskAsync(target); await File.WriteAllTextAsync(filePath, "New file edition");
Check(await flow.CreateAsync(target, request) == saved, "Replay recaptured mutated DB/file inputs.");
await StatusAsync(await flow.PostAsync(target, request with { RequestId = Guid.NewGuid() }), HttpStatusCode.Conflict);
var fresh = await flow.RequestAsync(target, new StageRuleSelectedFile("evidence.txt", RuleReviewInputs.Hash("New file edition")));
var newer = await flow.CreateAsync(target, fresh); Check(!AttemptIds(newer).Intersect(attempts).Any(), "Explicit new attempt reused identity.");
await File.WriteAllTextAsync(Path.Combine(flow.DirectoryPath, "unselected.txt"), "Not in the approved package");
var dbOnly = await flow.CreateAsync(target, await flow.RequestAsync(target));
using (var doc = JsonDocument.Parse(dbOnly)) Check(doc.RootElement.GetProperty("inputs").GetProperty("files").GetArrayLength() == 0, "Empty file choice scanned the directory.");

await Negatives.RunAsync(flow, target);
await Integrity.RunAsync(flow, target, roundId, saved, request);

// DB editions, not just log length, form the freshness guard. Timer-only updates do not invalidate inputs.
var stateBeforeTiming = await flow.RequestAsync(target);
await using (var scope = flow.Fixture.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    await db.ProcessRunStageExecutions.Where(row => row.Id == target.Run.CurrentStageExecutionId).ExecuteUpdateAsync(update => update.SetProperty(row => row.ProcessingMilliseconds, 789L).SetProperty(row => row.TimingVersion, 10L));
}
Check((await flow.RequestAsync(target)).ExpectedStateHash == stateBeforeTiming.ExpectedStateHash, "Running timer polluted material hash.");
await using (var scope = flow.Fixture.Services.CreateAsyncScope())
    await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().ArtifactComments.Where(row => row.ProcessRunId == target.Run.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.Text, "Changed comment"));
await StatusAsync(await flow.PostAsync(target, stateBeforeTiming), HttpStatusCode.Conflict); await flow.AbsentAsync(stateBeforeTiming.RequestId);
var stateBeforeArtifact = await flow.RequestAsync(target);
await using (var scope = flow.Fixture.Services.CreateAsyncScope())
    await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().ProcessArtifacts.Where(row => row.ProcessRunId == target.Run.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.Content, "# Changed artifact"));
await StatusAsync(await flow.PostAsync(target, stateBeforeArtifact), HttpStatusCode.Conflict);

// File mutation after first read and actual SQL insert is detected before commit and rolls back the whole round.
var racing = await flow.RequestAsync(target, new StageRuleSelectedFile("evidence.txt", RuleReviewInputs.Hash("New file edition"))); var hold = flow.Fixture.Gate.ArmAttempts();
var racingPost = flow.PostAsync(target, racing);
try { await hold.Started.Task.WaitAsync(TimeSpan.FromSeconds(15)); await File.WriteAllTextAsync(filePath, "Changed during capture"); }
finally { hold.Release.TrySetResult(); }
await StatusAsync(await racingPost, HttpStatusCode.Conflict); await flow.AbsentAsync(racing.RequestId);
foreach (var trigger in new[] {
    "CREATE TRIGGER fixture_attempt_failure BEFORE INSERT ON stage_rule_check_attempts BEGIN SELECT RAISE(ABORT, 'fixture attempt failure'); END;",
    "CREATE TRIGGER fixture_attempt_failure AFTER INSERT ON stage_rule_check_attempts BEGIN DELETE FROM stage_rule_check_attempts WHERE Id = NEW.Id; END;",
    "CREATE TRIGGER fixture_attempt_failure AFTER INSERT ON stage_rule_attempt_rounds BEGIN UPDATE stage_rule_attempt_rounds SET InputsJson = 'corrupt-input' WHERE Id = NEW.Id; END;" })
{
    var rollback = await flow.RequestAsync(target); await flow.SqlAsync(trigger);
    try { await StatusAsync(await flow.PostAsync(target, rollback), HttpStatusCode.Conflict); await flow.AbsentAsync(rollback.RequestId); }
    finally { await flow.SqlAsync("DROP TRIGGER fixture_attempt_failure;"); }
    Check(AttemptIds(await flow.CreateAsync(target, rollback)).Length == 2, "Retry after rollback failed.");
}

var stopped = await flow.NewAsync(); var stoppedRequest = await flow.RequestAsync(stopped); await flow.StopAsync(stopped);
await StatusAsync(await flow.PostAsync(stopped, stoppedRequest), HttpStatusCode.Conflict); await flow.AbsentAsync(stoppedRequest.RequestId);
await flow.StopAsync(target); await File.WriteAllTextAsync(filePath, "File no longer used by replay"); File.Delete(filePath);
Check(await flow.CreateAsync(target, request) == saved, "Stopped replay reads missing live files or reactivates.");
var stopRun = (await flow.Fixture.Http.GetFromJsonAsync<ProcessRunDto>(flow.RunUrl(target.TaskId), Json))!;
(await flow.Fixture.Http.PostAsJsonAsync(flow.RunUrl(target.TaskId) + "/resume", new ResumeProcessRunRequest(stopRun.Id, stopRun.TaskLog.Count), Json)).EnsureSuccessStatusCode();
await using (var scope = flow.Fixture.Services.CreateAsyncScope())
    await scope.ServiceProvider.GetRequiredService<ProcessRunHandler>().SubmitStageResultAsync(flow.ProjectId, target.TaskId, new(null, null, null, "Finished fixture stage", null), default);
await StatusAsync(await flow.PostAsync(target, (await flow.RequestAsync(target)) with { RequestId = Guid.NewGuid() }), HttpStatusCode.Conflict);
Check(await flow.CreateAsync(target, request) == saved, "Advanced replay changed pinned attempt.");
var archived = await flow.NewAsync(); var archiveRequest = await flow.RequestAsync(archived);
await using (var scope = flow.Fixture.Services.CreateAsyncScope())
{
    var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>(); (await projects.GetByIdAsync(flow.ProjectId, default))!.Tasks.Single(task => task.Id == archived.TaskId).Archive(); await projects.SaveChangesAsync(default);
}
await StatusAsync(await flow.PostAsync(archived, archiveRequest), HttpStatusCode.Conflict);
var empty = await flow.NewAsync(flow.OtherProcessId); Check(AttemptIds(await flow.CreateAsync(empty, await flow.RequestAsync(empty))).Length == 0, "Empty plan invented a successful check.");
await flow.StopAsync(target);
(await flow.Fixture.Http.PostAsJsonAsync(flow.RunUrl(target.TaskId) + "/switch", new SwitchProcessRunRequest(target.Run.Id, flow.OtherProcessId), Json)).EnsureSuccessStatusCode();
Check(await flow.CreateAsync(target, request) == saved, "Historical replay changed IDs.");
await using (var scope = flow.Fixture.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); Check(!await db.RuleReviewAttempts.AnyAsync(), "New attempts triggered legacy checker.");
    Check(!await db.ProcessRunStageExecutions.AnyAsync(row => row.OpenCodeSessionId != null), "Snapshot preparation dispatched a chat.");
}
await File.WriteAllTextAsync(Path.Combine(root, "before-restart.json"), saved); await flow.Fixture.DisposeAsync(); flow.Fixture = await Fixture.StartAsync(flow.Database);
var restored = await BodyAsync(await flow.Fixture.Http.GetAsync(target.Route + "/attempts/" + roundId));
Check(restored == saved && await flow.CreateAsync(target, request) == saved, "Restart changed snapshot or attempt identity.");
await File.WriteAllTextAsync(Path.Combine(root, "after-restart.json"), restored); await flow.Fixture.DisposeAsync();
Console.WriteLine("PASS: prepared exact stage attempts with shared DB/file editions; non-Git capture; two-host replay; immutable history/restart/profile; DB/file freshness; race and SQL rollback; corruption/ownership; no dispatch/result/gate. Evidence: " + root);
