using System.Net;
using System.Net.Http.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.RuleReviews;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Domain.RuleReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.RuleReviews;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
var root = Directory.CreateDirectory(Path.Combine("artifacts", "run-project-stage-rules", Guid.NewGuid().ToString("N"))).FullName;
var repo = Directory.CreateDirectory(Path.Combine(root, "repo")).FullName; Directory.CreateDirectory(Path.Combine(repo, "src"));
const string rootText = "Не публиковать результат без отдельного согласия человека.";
const string nestedText = "Проверять длинные русские подписи в этой области проекта.";
await File.WriteAllTextAsync(Path.Combine(repo, "AGENTS.md"), rootText); await File.WriteAllTextAsync(Path.Combine(repo, "src", "AGENTS.md"), nestedText);
var database = Path.Combine(root, "test.db");
var fixture = await Fixture.StartAsync(database); var json = RuleReviewJson.Options;
Guid projectId, otherProjectId, processId, targetId;
await using (var scope = fixture.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); await db.Database.MigrateAsync(); Check(!db.Database.HasPendingModelChanges(), "Migration/model drift.");
    var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
    var project = Project.Create("Capture A", repo); projectId = project.Id; await projects.AddAsync(project, default);
    var other = Project.Create("Capture B sharing the process", repo); otherProjectId = other.Id; await projects.AddAsync(other, default);
    var definitions = scope.ServiceProvider.GetRequiredService<IProcessRepository>();
    var process = TodoGraph.Domain.Processes.Process.Create("Captured process", "Implement only agreed scope"); process.SetOpenCodeProfile("fixture/model", "Fixture prompt", null);
    process.Blocks[0].SetStageRules(process.Blocks[0].Stages[0].Id, [new("OWN", "Own obligation, not the project's rule with the same ID.")]);
    process.Blocks[0].AddStage("Verify", "Check supplied evidence"); processId = process.Id; await definitions.AddAsync(process, default);
    var target = TodoGraph.Domain.Processes.Process.Create("Switch target", "Other process"); target.SetOpenCodeProfile("fixture/model", "Fixture", null);
    targetId = target.Id; await definitions.AddAsync(target, default);
}
string RunUrl(Guid project, Guid task) => $"/api/projects/{project}/tasks/{task}/process-run";
async Task<Guid> NewTask(Guid project)
{
    await using var scope = fixture.Services.CreateAsyncScope(); var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
    var owner = (await projects.GetByIdAsync(project, default))!; var task = owner.CreateTask("Pinned rule fixture " + Guid.NewGuid().ToString("N"), []); await projects.SaveChangesAsync(default); return task.Id;
}
async Task<ProcessRunDto> Start(Guid project, Guid task, Guid process)
{
    using var response = await fixture.Http.PostAsJsonAsync(RunUrl(project, task), new StartProcessRunRequest(process), json);
    Check(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync()); return (await response.Content.ReadFromJsonAsync<ProcessRunDto>(json))!;
}
async Task<ProcessRunDto> Read(Guid project, Guid task) => (await fixture.Http.GetFromJsonAsync<ProcessRunDto>(RunUrl(project, task), json))!;
async Task<ProjectStageRuleVersionView> Publish(Guid project, Guid process, int label, bool empty = false)
{
    var definition = (await fixture.Http.GetFromJsonAsync<ProcessDto>($"/api/processes/{process}", json))!;
    var stages = definition.Blocks.SelectMany(block => block.Stages).ToArray(); var prefix = $"/api/projects/{project}/rule-collections";
    var sources = await RuleReviewInputs.SourcesAsync(repo, ["AGENTS.md", "src/AGENTS.md"], default);
    using var requested = await fixture.Http.PostAsJsonAsync(prefix, new RequestRuleCollection(Guid.NewGuid(), process, definition.DefinitionRevision,
        sources.Select(source => new ExpectedRuleSource(source.Path, source.Sha256)).ToArray(), "fixture/collector", null), json); requested.EnsureSuccessStatusCode();
    var summary = (await requested.Content.ReadFromJsonAsync<RuleCollectionSummary>(json))!;
    var rules = new[] {
        new CollectedProjectRule("OWN", "Project obligation " + label, RuleVerificationKind.Execution, ".", [new("AGENTS.md", 0, rootText.Length, rootText)], [new(stages[0].Id, "First stage applicability")], null),
        new CollectedProjectRule("ONLY-SECOND", "Scoped rule " + label, RuleVerificationKind.Source, "src", [new("src/AGENTS.md", 0, nestedText.Length, nestedText)], [new(stages[^1].Id, "Verification stage")], null) };
    // Controlled collector outcome; publication still uses the production validation/approval API.
    await using (var scope = fixture.Services.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        var draft = new RuleCollectionDraft(summary.Id, rules, sources.Select(source => new RuleCollectionSourceReview(source.Path, "RulesExtracted", "Controlled source accounting")).ToArray(), []);
        await db.ProjectRuleCollections.Where(row => row.Id == summary.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.Status, "Draft")
            .SetProperty(row => row.DraftJson, RuleReviewJson.Write(draft)).SetProperty(row => row.Revision, 3));
    }
    var binding = (await fixture.Http.GetFromJsonAsync<ProjectStageRuleBindingView>(prefix + $"/bindings/{process}", json))!;
    var approval = new RuleCollectionApproval(Guid.NewGuid(), 3, binding.Revision, rules.Select(rule => new CollectedRuleDecision(rule.Id, !empty, "Explicit human decision", empty ? [] : rule.Stages)).ToArray(), [], empty);
    using var response = await fixture.Http.PostAsJsonAsync(prefix + $"/{summary.Id}/approve", approval, json); Check(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    return (await response.Content.ReadFromJsonAsync<ProjectStageRuleVersionView>(json))!;
}
async Task Stop(Guid project, Guid task)
{
    using var response = await fixture.Http.PostAsync(RunUrl(project, task) + "/stop", null); response.EnsureSuccessStatusCode();
    Check((await Read(project, task)).Status == ProcessRunStatus.Stopped, "Stop did not finish.");
}
async Task RejectStart(Guid task)
{
    using var response = await fixture.Http.PostAsJsonAsync(RunUrl(projectId, task), new StartProcessRunRequest(processId), json);
    Check(response.StatusCode == HttpStatusCode.Conflict && (await response.Content.ReadAsStringAsync()).Contains("новый сбор", StringComparison.OrdinalIgnoreCase), "Stale rules did not explicitly block start.");
    await using var scope = fixture.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    Check(!await db.ProcessRuns.AnyAsync(row => row.ProjectTaskId == task) && !await db.ProcessRunHistory.AnyAsync(row => row.ProjectTaskId == task), "Failed start left partial run/history.");
}

// Distinguish newly pinned absence from a historical run which never made a selection.
var absentTask = await NewTask(projectId); var absent = await Start(projectId, absentTask, processId);
Check(absent.ProjectStageRules is { Version: null, Rules.Count: 0 } && absent.CurrentStageRules.Single().Id == "OWN", "No-publication selection lost own rules or became legacy unknown.");
var legacyTask = await NewTask(projectId); var legacy = await Start(projectId, legacyTask, processId);
await using (var scope = fixture.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    await db.RunProjectStageRules.Where(row => row.ProcessRunId == legacy.Id).ExecuteDeleteAsync();
    await db.ProcessRuns.Where(row => row.Id == legacy.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.ProjectStageRulesSha256, (string?)null));
}
Check((await Read(projectId, legacyTask)).ProjectStageRules is null, "Legacy run was retrofitted.");
var v1 = await Publish(projectId, processId, 1);
var firstTask = await NewTask(projectId); var first = await Start(projectId, firstTask, processId); var frozen = RuleReviewJson.Write(first.ProjectStageRules);
var firstPlanHash = await RulePlans.VerifyFirstAsync(fixture.Http, projectId, firstTask, first);
Check(first.ProjectStageRules!.Version!.Id == v1.Version.Id && first.ProjectStageRules.Rules.Count == 2 && first.CurrentStageRules.Single().Instruction.StartsWith("Own obligation", StringComparison.Ordinal), "Wrong version/own rules pinned.");
Check(first.ProjectStageRules.Rules.Single(rule => rule.Id == "ONLY-SECOND").ScopePath == "src" && first.ProjectStageRules.Sources.Single(source => source.Path == "src/AGENTS.md").Sha256 == RuleReviewInputs.Hash(nestedText), "Scope/citations/source edition lost.");
var otherTask = await NewTask(otherProjectId); var otherRun = await Start(otherProjectId, otherTask, processId);
Check(otherRun.ProjectStageRules!.Version is null && otherRun.ProjectStageRules.Rules.Count == 0, "Project B inherited A's publication.");
var v2 = await Publish(projectId, processId, 2); var secondTask = await NewTask(projectId); var second = await Start(projectId, secondTask, processId);
Check(second.ProjectStageRules!.Version!.Id == v2.Version.Id && RuleReviewJson.Write((await Read(projectId, firstTask)).ProjectStageRules) == frozen, "Late publication changed the first run.");
var secondInitial = second;
await using (var scope = fixture.Services.CreateAsyncScope())
    second = (await scope.ServiceProvider.GetRequiredService<ProcessRunHandler>().SubmitStageResultAsync(projectId, secondTask, new(null, null, null, "First stage completed; plan is not a gate", null), default))!;
var secondStagePlan = await RulePlans.ReadAsync(fixture.Http, projectId, secondTask, second);
var secondItems = secondStagePlan.GetProperty("requirements").EnumerateArray().ToArray();
Check(secondItems.Length == 1 && secondItems[0].GetProperty("key").GetString() == "project:ONLY-SECOND" && secondItems[0].GetProperty("scopePath").GetString() == "src" &&
    secondItems[0].GetProperty("verificationKind").GetString() == "Source", "HTTP next-stage plan mixed requirements or lost scope/kind.");
Check((await RulePlans.ReadAsync(fixture.Http, projectId, secondTask, secondInitial)).GetProperty("requirements").GetArrayLength() == 2, "Earlier execution plan changed after advancing stage.");
Check((await Read(projectId, absentTask)).ProjectStageRules!.Version is null && (await Read(projectId, legacyTask)).ProjectStageRules is null, "Late publication retrofitted absent/legacy selection.");
Check((await RulePlans.ReadAsync(fixture.Http, projectId, legacyTask, legacy)).GetProperty("projectSelection").GetString() == "LegacyUnknown" &&
    (await RulePlans.ReadAsync(fixture.Http, projectId, absentTask, absent)).GetProperty("projectSelection").GetString() == "NotPublished", "HTTP plan confused legacy/absent coverage.");

await File.AppendAllTextAsync(Path.Combine(repo, "AGENTS.md"), "\nchanged source"); await RejectStart(await NewTask(projectId));
// Same RunId retains its choice across local model change and retry, even while current sources are stale.
await using (var scope = fixture.Services.CreateAsyncScope())
{
    var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>(); var run = (await runs.GetForProjectTaskAsync(firstTask, default))!;
    run.SetOpenCodeChat(run.CurrentStageExecutionId!.Value, "ses_capture_fixture", "http://fixture/session"); run.BlockCurrentStage(ProcessRun.OpenCodeStageModelUnavailableError);
    await runs.SaveAsync(firstTask, run, default);
    await scope.ServiceProvider.GetRequiredService<ProcessRunHandler>().ChangeStageModelAsync(projectId, firstTask, run.Id, run.CurrentStageExecutionId.Value, run.CurrentStageResumeLogSequence, "fixture/replacement", "high", default);
}
Check(RuleReviewJson.Write((await Read(projectId, firstTask)).ProjectStageRules) == frozen, "Model selection replaced project rules.");
await using (var scope = fixture.Services.CreateAsyncScope())
{
    var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>(); var run = (await runs.GetForProjectTaskAsync(firstTask, default))!;
    run.BlockCurrentStage("Fixture blocked stage"); await runs.SaveAsync(firstTask, run, default);
}
(await fixture.Http.PostAsync(RunUrl(projectId, firstTask) + "/retry", null)).EnsureSuccessStatusCode();
await Stop(projectId, firstTask); var stopped = await Read(projectId, firstTask);
(await fixture.Http.PostAsJsonAsync(RunUrl(projectId, firstTask) + "/resume", new ResumeProcessRunRequest(stopped.Id, stopped.TaskLog.Count), json)).EnsureSuccessStatusCode();
Check(RuleReviewJson.Write((await Read(projectId, firstTask)).ProjectStageRules) == frozen, "Retry/stop/resume changed the pinned version.");
Check((await RulePlans.ReadAsync(fixture.Http, projectId, firstTask, first)).GetProperty("hash").GetString() == firstPlanHash, "Model/retry/resume or late publication changed the HTTP plan.");
await File.WriteAllTextAsync(Path.Combine(repo, "AGENTS.md"), rootText);
File.Move(Path.Combine(repo, "AGENTS.md"), Path.Combine(repo, "unavailable.fixture"));
try { await RejectStart(await NewTask(projectId)); } finally { File.Move(Path.Combine(repo, "unavailable.fixture"), Path.Combine(repo, "AGENTS.md")); }
var differentDirectory = Directory.CreateDirectory(Path.Combine(root, "different-project-root")).FullName;
await using (var scope = fixture.Services.CreateAsyncScope())
    await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Projects.Where(project => project.Id == projectId).ExecuteUpdateAsync(update => update.SetProperty(project => project.FullPath, differentDirectory));
try { await RejectStart(await NewTask(projectId)); }
finally
{
    await using var scope = fixture.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Projects.Where(project => project.Id == projectId).ExecuteUpdateAsync(update => update.SetProperty(project => project.FullPath, repo));
}

var empty = await Publish(projectId, processId, 3, true); var emptyTask = await NewTask(projectId); var emptyRun = await Start(projectId, emptyTask, processId);
Check(emptyRun.ProjectStageRules!.Version!.Id == empty.Version.Id && emptyRun.ProjectStageRules.Rules.Count == 0 && emptyRun.CurrentStageRules.Count == 1, "Explicit empty selection was confused with absent/own rules.");
Check((await RulePlans.ReadAsync(fixture.Http, projectId, emptyTask, emptyRun)).GetProperty("projectSetExplicitlyEmpty").GetBoolean(), "HTTP plan lost explicit empty selection.");

// The run row, history and capture row must roll back together if capture insertion fails.
await using (var scope = fixture.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    await db.Database.ExecuteSqlRawAsync("CREATE TRIGGER fixture_capture_failure BEFORE INSERT ON process_run_project_stage_rules BEGIN SELECT RAISE(ABORT, 'fixture capture failure'); END;");
}
var failedTask = await NewTask(projectId);
using (var failed = await fixture.Http.PostAsJsonAsync(RunUrl(projectId, failedTask), new StartProcessRunRequest(processId), json)) Check(failed.StatusCode == HttpStatusCode.InternalServerError, "Fault-injected start did not fail.");
await using (var scope = fixture.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    Check(!await db.ProcessRuns.AnyAsync(row => row.ProjectTaskId == failedTask) && !await db.ProcessRunHistory.AnyAsync(row => row.ProjectTaskId == failedTask), "Failed capture left partial state.");
    await db.Database.ExecuteSqlRawAsync("DROP TRIGGER fixture_capture_failure;");
}

// Stale process blocks creation; failed replacement must leave the original stopped run, not Superseded.
await Stop(projectId, secondTask);
await using (var scope = fixture.Services.CreateAsyncScope())
{
    var definitions = scope.ServiceProvider.GetRequiredService<IProcessRepository>(); var process = (await definitions.GetByIdAsync(processId, default))!;
    process.Rename("Process changed after publication"); await definitions.SaveChangesAsync(default);
}
await RejectStart(await NewTask(projectId));
await using (var scope = fixture.Services.CreateAsyncScope())
{
    var handler = scope.ServiceProvider.GetRequiredService<ProcessRunHandler>(); var target = (await handler.GetRefreshSnapshotAsync(projectId, secondTask, second.Id, default))!;
    var rejected = false;
    try { await handler.RefreshAsync(projectId, secondTask, second.Id, (await Read(projectId, secondTask)).TaskLog.Count, target, target.Blocks[0].Stages[0].StageId, "Fixture refresh", default); }
    catch (InvalidOperationException) { rejected = true; }
    Check(rejected, "Refresh bypassed stale publication.");
}
Check((await Read(projectId, secondTask)).Id == second.Id && (await Read(projectId, secondTask)).Status == ProcessRunStatus.Stopped, "Failed replacement left old run superseded.");
var v4 = await Publish(projectId, processId, 4);
// Hold capture after selecting v4. Its write transaction must exclude a competing publication.
var racingTask = await NewTask(projectId); var heldCapture = fixture.Gate.Arm();
var starting = fixture.Http.PostAsJsonAsync(RunUrl(projectId, racingTask), new StartProcessRunRequest(processId), json);
await heldCapture.Started.Task.WaitAsync(TimeSpan.FromSeconds(15));
Task<HttpResponseMessage> publishing;
try
{
    // Microsoft.Data.Sqlite defines 0 as NO timeout, including BeginTransaction's internal command.
    using var competingWriter = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = database, DefaultTimeout = 1 }.ToString()); await competingWriter.OpenAsync();
    var locked = false; try { using var forbidden = competingWriter.BeginTransaction(); } catch (SqliteException error) when (error.SqliteErrorCode == 5) { locked = true; }
    Check(locked, "Run capture did not hold the shared SQLite write transaction.");
    publishing = fixture.Http.PostAsJsonAsync($"/api/projects/{projectId}/rule-collections/{v4.Version.CollectionId}/approve",
        v4.Approval with { RequestId = Guid.NewGuid(), ExpectedBindingRevision = v4.Version.Number }, json);
}
finally { heldCapture.Release.TrySetResult(); }
using (var response = await starting)
{
    response.EnsureSuccessStatusCode(); var raced = (await response.Content.ReadFromJsonAsync<ProcessRunDto>(json))!;
    Check(raced.ProjectStageRules!.Version!.Id == v4.Version.Id, "Competing publication replaced the captured choice.");
}
using (var response = await publishing) response.EnsureSuccessStatusCode();

// A file changing after selection but before final commit must still roll the new run back.
var changingTask = await NewTask(projectId); var changingCapture = fixture.Gate.Arm();
var changing = fixture.Http.PostAsJsonAsync(RunUrl(projectId, changingTask), new StartProcessRunRequest(processId), json);
await changingCapture.Started.Task.WaitAsync(TimeSpan.FromSeconds(15));
try
{
    await File.AppendAllTextAsync(Path.Combine(repo, "AGENTS.md"), "\nchanged during capture"); changingCapture.Release.TrySetResult();
    using var response = await changing; Check(response.StatusCode == HttpStatusCode.Conflict, "Capture did not recheck changed sources before commit.");
    await using var scope = fixture.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    Check(!await db.ProcessRuns.AnyAsync(row => row.ProjectTaskId == changingTask) && !await db.ProcessRunHistory.AnyAsync(row => row.ProjectTaskId == changingTask), "Late staleness left a partial run.");
}
finally { changingCapture.Release.TrySetResult(); await File.WriteAllTextAsync(Path.Combine(repo, "AGENTS.md"), rootText); }
// Return current to a distinct v4-like publication for the refresh assertion below.
v4 = await Publish(projectId, processId, 4);
await using (var scope = fixture.Services.CreateAsyncScope())
{
    var handler = scope.ServiceProvider.GetRequiredService<ProcessRunHandler>(); var target = (await handler.GetRefreshSnapshotAsync(projectId, secondTask, second.Id, default))!;
    var replacement = (await handler.RefreshAsync(projectId, secondTask, second.Id, (await Read(projectId, secondTask)).TaskLog.Count, target, target.Blocks[0].Stages[0].StageId, "Fixture refreshed after confirmation", default))!;
    Check(replacement.Id != second.Id && replacement.ProjectStageRules!.Version!.Id == v4.Version.Id, "Refresh failed to capture new version.");
}
var history = (await fixture.Http.GetFromJsonAsync<ProcessRunDto[]>(RunUrl(projectId, secondTask) + "/history", json))!;
Check(history.Single().Id == second.Id && history.Single().ProjectStageRules!.Version!.Id == v2.Version.Id, "History changed old selection.");
Check((await RulePlans.ReadAsync(fixture.Http, projectId, secondTask, history.Single())).GetProperty("projectVersion").GetProperty("id").GetGuid() == v2.Version.Id, "Historical endpoint used current publication.");
await Stop(projectId, emptyTask); var beforeSwitch = await Read(projectId, emptyTask);
using (var switched = await fixture.Http.PostAsJsonAsync(RunUrl(projectId, emptyTask) + "/switch", new SwitchProcessRunRequest(beforeSwitch.Id, targetId), json))
{
    switched.EnsureSuccessStatusCode(); var replacement = (await switched.Content.ReadFromJsonAsync<ProcessRunDto>(json))!;
    Check(replacement.ProcessId == targetId && replacement.ProjectStageRules is { Version: null, Rules.Count: 0 }, "Switch inherited another process's publication.");
}

await Tamper.VerifyAsync(fixture.Services, projectId, firstTask, legacyTask);
var beforeRestart = await Read(projectId, firstTask); await fixture.DisposeAsync(); fixture = await Fixture.StartAsync(database);
Check(RuleReviewJson.Write((await Read(projectId, firstTask)).ProjectStageRules) == frozen && (await Read(projectId, legacyTask)).ProjectStageRules is null, "HTTP restart lost pinned/legacy selection.");
Check((await RulePlans.ReadAsync(fixture.Http, projectId, firstTask, first)).GetProperty("hash").GetString() == firstPlanHash, "HTTP restart changed execution plan.");
Check((await Read(projectId, firstTask)).CurrentStageModel == beforeRestart.CurrentStageModel, "Restart lost stage model.");
await File.WriteAllTextAsync(Path.Combine(root, "result.json"), RuleReviewJson.Write(new { status = "PASS", firstRunId = first.Id, pinnedVersionId = v1.Version.Id, secondVersionId = v2.Version.Id, refreshedVersionId = v4.Version.Id }));
await fixture.DisposeAsync();
Console.WriteLine("PASS: production run HTTP/SQLite start/read/retry/stop-resume/switch/history/restart; A/B isolation; bound/absent/empty/legacy distinction; v1 remains after v2; source/process/directory stale blockers; model change preservation; publication race under write lock; final source recheck; capture/replacement rollback; tamper/ownership/immutability. Evidence: " + root);
static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
