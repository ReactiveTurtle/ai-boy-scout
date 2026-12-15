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
using TodoGraph.Domain.Projects;
using TodoGraph.Domain.RuleReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;
using TodoGraph.Infrastructure.RuleReviews;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
var root = Directory.CreateDirectory(Path.Combine("artifacts", "stage-rule-jobs", Guid.NewGuid().ToString("N"))).FullName;
var repo = Directory.CreateDirectory(Path.Combine(root, "repo")).FullName; const string sourceText = "Проверять каждое правило отдельно; ничего не пропускать.";
await File.WriteAllTextAsync(Path.Combine(repo, "AGENTS.md"), sourceText); var database = Path.Combine(root, "test.db");
var fixture = await Fixture.StartAsync(database); var json = RuleReviewJson.Options;
Guid projectId, otherProjectId, processId, emptyProcessId;
await using (var scope = fixture.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); await db.Database.MigrateAsync(); Check(!db.Database.HasPendingModelChanges(), "Model/migration drift.");
    var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
    var project = Project.Create("Jobs A", repo); projectId = project.Id; await projects.AddAsync(project, default);
    var other = Project.Create("Jobs B", repo); otherProjectId = other.Id; await projects.AddAsync(other, default);
    var definitions = scope.ServiceProvider.GetRequiredService<IProcessRepository>();
    var process = TodoGraph.Domain.Processes.Process.Create("Rule assignment fixture", "Implement"); process.SetOpenCodeProfile("fixture/model", "Fixture prompt", null);
    var block = process.Blocks[0]; block.SetStageRules(block.Stages[0].Id, [new("A", "Own obligation A")]); var second = block.AddStage("Verify", "Inspect").Id;
    block.SetStageRules(second, [new("B", "Own obligation B")]); block.SetBackwardLink(second, block.Stages[0].Id, 1);
    processId = process.Id; await definitions.AddAsync(process, default);
    var empty = TodoGraph.Domain.Processes.Process.Create("Empty plan fixture", "No declared rules"); empty.SetOpenCodeProfile("fixture/model", "Fixture", null);
    emptyProcessId = empty.Id; await definitions.AddAsync(empty, default);
}
string RunUrl(Guid task) => $"/api/projects/{projectId}/tasks/{task}/process-run";
string PlanUrl(Guid task, ProcessRunDto run) => $"/api/projects/{projectId}/tasks/{task}/process-runs/{run.Id}/stage-executions/{run.CurrentStageExecutionId}/rule-plan";
string JobUrl(Guid task, ProcessRunDto run) => PlanUrl(task, run).Replace("/rule-plan", "/rule-checks", StringComparison.Ordinal);
async Task<Guid> TaskId(Guid? project = null)
{
    await using var scope = fixture.Services.CreateAsyncScope(); var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
    var owner = (await projects.GetByIdAsync(project ?? projectId, default))!; var task = owner.CreateTask("Job fixture " + Guid.NewGuid().ToString("N"), []); await projects.SaveChangesAsync(default); return task.Id;
}
async Task<ProcessRunDto> Start(Guid task, Guid? process = null)
{
    using var response = await fixture.Http.PostAsJsonAsync(RunUrl(task), new StartProcessRunRequest(process ?? processId), json); Check(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    return (await response.Content.ReadFromJsonAsync<ProcessRunDto>(json))!;
}
async Task<ProcessRunDto> ReadRun(Guid task) => (await fixture.Http.GetFromJsonAsync<ProcessRunDto>(RunUrl(task), json))!;
async Task<string> PlanHash(Guid task, ProcessRunDto run) => (await fixture.Http.GetFromJsonAsync<JsonElement>(PlanUrl(task, run))).GetProperty("hash").GetString()!;
async Task<string> Body(HttpResponseMessage response)
{
    using (response)
    {
        var body = await response.Content.ReadAsStringAsync(); Check(response.IsSuccessStatusCode, $"{response.StatusCode}: {body}");
        Check(response.Headers.CacheControl?.NoStore == true, "Assignments are cacheable."); return body;
    }
}
async Task<string> Create(Guid task, ProcessRunDto run, string hash) => await Body(await fixture.Http.PostAsJsonAsync(JobUrl(task, run), new CreateStageRuleChecksRequest(hash), json));
async Task Status(HttpResponseMessage response, HttpStatusCode status)
{
    using (response) Check(response.StatusCode == status, $"Expected {status}, got {response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
}
async Task Stop(Guid task)
{
    using var response = await fixture.Http.PostAsync(RunUrl(task) + "/stop", null); response.EnsureSuccessStatusCode(); Check((await ReadRun(task)).Status == ProcessRunStatus.Stopped, "Stop failed.");
}
async Task<ProcessRunDto> Complete(Guid task, string? repeat = null)
{
    await using var scope = fixture.Services.CreateAsyncScope(); return (await scope.ServiceProvider.GetRequiredService<ProcessRunHandler>()
        .SubmitStageResultAsync(projectId, task, new(null, null, null, "Fixture established outcome", repeat), default))!;
}
async Task<ProjectStageRuleVersionView> Publish(Guid process, bool empty = false)
{
    var definition = (await fixture.Http.GetFromJsonAsync<ProcessDto>($"/api/processes/{process}", json))!; var stages = definition.Blocks.SelectMany(block => block.Stages).ToArray();
    var prefix = $"/api/projects/{projectId}/rule-collections";
    using var requested = await fixture.Http.PostAsJsonAsync(prefix, new RequestRuleCollection(Guid.NewGuid(), process, definition.DefinitionRevision, [new("AGENTS.md", RuleReviewInputs.Hash(sourceText))], "fixture/collector", null), json); requested.EnsureSuccessStatusCode();
    var collection = (await requested.Content.ReadFromJsonAsync<RuleCollectionSummary>(json))!;
    var rules = new[] {
        new CollectedProjectRule("A", "Project obligation A", RuleVerificationKind.Execution, ".", [new("AGENTS.md", 0, sourceText.Length, sourceText)], stages.Select(stage => new RuleCollectionStageBinding(stage.Id, "Human stage applicability")).ToArray(), null),
        new CollectedProjectRule("SECOND", "Only the last stage", RuleVerificationKind.Behavior, ".", [new("AGENTS.md", 0, sourceText.Length, sourceText)], [new(stages[^1].Id, "Last stage")], null) };
    // Controlled collector draft, production approval/validation. No model or native collector starts.
    await using (var scope = fixture.Services.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); var draft = new RuleCollectionDraft(collection.Id, rules, [new("AGENTS.md", "RulesExtracted", "Controlled")], []);
        await db.ProjectRuleCollections.Where(row => row.Id == collection.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.Status, "Draft")
            .SetProperty(row => row.Revision, 3).SetProperty(row => row.DraftJson, RuleReviewJson.Write(draft)));
    }
    var binding = (await fixture.Http.GetFromJsonAsync<ProjectStageRuleBindingView>(prefix + $"/bindings/{process}", json))!;
    using var approved = await fixture.Http.PostAsJsonAsync(prefix + $"/{collection.Id}/approve", new RuleCollectionApproval(Guid.NewGuid(), 3, binding.Revision,
        rules.Select(rule => new CollectedRuleDecision(rule.Id, !empty, "Human decision", empty ? [] : rule.Stages)).ToArray(), [], empty), json);
    Check(approved.IsSuccessStatusCode, await approved.Content.ReadAsStringAsync()); return (await approved.Content.ReadFromJsonAsync<ProjectStageRuleVersionView>(json))!;
}
Guid BatchId(string body) { using var document = JsonDocument.Parse(body); return document.RootElement.GetProperty("id").GetGuid(); }
Guid[] CheckIds(string body) { using var document = JsonDocument.Parse(body); return document.RootElement.GetProperty("checks").EnumerateArray().Select(item => item.GetProperty("checkId").GetGuid()).ToArray(); }
async Task AssertAbsent(Guid execution)
{
    await using var scope = fixture.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    Check(!await db.StageRuleCheckBatches.AnyAsync(batch => batch.ExecutionId == execution), "Failed creation left a batch.");
    Check(!await db.StageRuleCheckJobs.AnyAsync(job => !db.StageRuleCheckBatches.Any(batch => batch.Id == job.BatchId)), "Orphan job survived.");
}

var publication = await Publish(processId); var taskId = await TaskId(); var run = await Start(taskId); var hash = await PlanHash(taskId, run); var route = JobUrl(taskId, run);
await Status(await fixture.Http.GetAsync(route), HttpStatusCode.NotFound);
await Status(await fixture.Http.PostAsJsonAsync(route, new { }), HttpStatusCode.BadRequest);
await Status(await fixture.Http.PostAsJsonAsync(route, new { expectedPlanHash = " " }), HttpStatusCode.BadRequest);
await Status(await fixture.Http.PostAsJsonAsync(route, new { expectedPlanHash = new string('a', 64) }), HttpStatusCode.Conflict);
await Status(await fixture.Http.PostAsJsonAsync(route, new { expectedPlanHash = hash, checks = Array.Empty<object>() }), HttpStatusCode.BadRequest);
await AssertAbsent(run.CurrentStageExecutionId!.Value);
var initialLogCount = run.TaskLog.Count;
// Two independent hosts/DI containers share only SQLite, not an in-memory semaphore.
await using (var otherHost = await Fixture.StartAsync(database))
{
    var concurrent = await Task.WhenAll(fixture.Http.PostAsJsonAsync(route, new CreateStageRuleChecksRequest(hash), json), otherHost.Http.PostAsJsonAsync(route, new CreateStageRuleChecksRequest(hash), json));
    var left = await Body(concurrent[0]); var right = await Body(concurrent[1]); Check(left == right, "Competing hosts allocated different job identities.");
}
var saved = await Create(taskId, run, hash); var savedBatchId = BatchId(saved); var ids = CheckIds(saved); Check(ids.Length == 2 && ids.Distinct().Count() == 2, "One job per namespaced requirement was not preserved.");
using (var document = JsonDocument.Parse(saved)) Check(document.RootElement.GetProperty("checks").EnumerateArray().Select(item => item.GetProperty("requirementKey").GetString()).SequenceEqual(["stage:A", "project:A"]), "Job keys differ from exact plan.");
Check(await Body(await fixture.Http.GetAsync(route)) == saved && await Create(taskId, run, hash) == saved, "Read/replay changed the batch.");
await Status(await fixture.Http.PostAsJsonAsync(route, new CreateStageRuleChecksRequest("foreign-plan"), json), HttpStatusCode.Conflict);
Check((await ReadRun(taskId)).TaskLog.Count == initialLogCount, "Creating assignments altered task log.");
foreach (var foreign in new[] { route.Replace(projectId.ToString(), otherProjectId.ToString(), StringComparison.Ordinal), route.Replace(taskId.ToString(), Guid.NewGuid().ToString(), StringComparison.Ordinal),
    route.Replace(run.Id.ToString(), Guid.NewGuid().ToString(), StringComparison.Ordinal), route.Replace(run.CurrentStageExecutionId.Value.ToString(), Guid.NewGuid().ToString(), StringComparison.Ordinal) })
{
    await Status(await fixture.Http.GetAsync(foreign), HttpStatusCode.NotFound); await Status(await fixture.Http.PostAsJsonAsync(foreign, new CreateStageRuleChecksRequest(hash), json), HttpStatusCode.NotFound);
}
await Integrity.VerifyAsync(fixture.Services, fixture.Http, route, hash, saved);

// Stop never dispatches/cancels work here. Existing identities remain readable; new batches are forbidden.
await Stop(taskId); Check(await Create(taskId, run, hash) == saved && (await ReadRun(taskId)).Status == ProcessRunStatus.Stopped, "Replay reactivated stopped work.");
var stoppedTask = await TaskId(); var stoppedRun = await Start(stoppedTask); var stoppedHash = await PlanHash(stoppedTask, stoppedRun); await Stop(stoppedTask);
await Status(await fixture.Http.PostAsJsonAsync(JobUrl(stoppedTask, stoppedRun), new CreateStageRuleChecksRequest(stoppedHash), json), HttpStatusCode.Conflict); await AssertAbsent(stoppedRun.CurrentStageExecutionId!.Value);
var stopState = await ReadRun(taskId); (await fixture.Http.PostAsJsonAsync(RunUrl(taskId) + "/resume", new ResumeProcessRunRequest(stopState.Id, stopState.TaskLog.Count), json)).EnsureSuccessStatusCode();
var next = await Complete(taskId); Check(await Create(taskId, run, hash) == saved, "Previous execution replay changed identities.");
var nextHash = await PlanHash(taskId, next); var nextBatch = await Create(taskId, next, nextHash); Check(CheckIds(nextBatch).Length == 3, "Next stage did not receive its own complete set.");
var repeated = await Complete(taskId, "One repeat for fixture"); var repeatedHash = await PlanHash(taskId, repeated); var repeatedBatch = await Create(taskId, repeated, repeatedHash);
Check(repeated.CurrentStageId == run.CurrentStageId && repeated.CurrentStageExecutionId != run.CurrentStageExecutionId && BatchId(repeatedBatch) != BatchId(saved) && !CheckIds(repeatedBatch).Intersect(ids).Any(), "Repeated execution reused old checks.");

var lateTask = await TaskId(); var late = await Start(lateTask); var lateHash = await PlanHash(lateTask, late); await Complete(lateTask);
await Status(await fixture.Http.PostAsJsonAsync(JobUrl(lateTask, late), new CreateStageRuleChecksRequest(lateHash), json), HttpStatusCode.Conflict); await AssertAbsent(late.CurrentStageExecutionId!.Value);
var archivedTask = await TaskId(); var archived = await Start(archivedTask); var archivedHash = await PlanHash(archivedTask, archived);
await using (var scope = fixture.Services.CreateAsyncScope())
{
    var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>(); (await projects.GetByIdAsync(projectId, default))!.Tasks.Single(task => task.Id == archivedTask).Archive(); await projects.SaveChangesAsync(default);
}
await Status(await fixture.Http.PostAsJsonAsync(JobUrl(archivedTask, archived), new CreateStageRuleChecksRequest(archivedHash), json), HttpStatusCode.Conflict); await AssertAbsent(archived.CurrentStageExecutionId!.Value);
var completedTask = await TaskId(); var completed = await Start(completedTask); await Complete(completedTask); var last = await ReadRun(completedTask); var lastHash = await PlanHash(completedTask, last); await Complete(completedTask);
await Status(await fixture.Http.PostAsJsonAsync(JobUrl(completedTask, last), new CreateStageRuleChecksRequest(lastHash), json), HttpStatusCode.Conflict); await AssertAbsent(last.CurrentStageExecutionId!.Value);

// SQL failures after the header or a disappearing child cannot commit a partial batch.
foreach (var trigger in new[] {
    "CREATE TRIGGER fixture_job_failure BEFORE INSERT ON stage_rule_check_jobs BEGIN SELECT RAISE(ABORT, 'fixture job insert failure'); END;",
    "CREATE TRIGGER fixture_job_failure AFTER INSERT ON stage_rule_check_jobs WHEN NEW.RequirementKey = 'project:A' BEGIN DELETE FROM stage_rule_check_jobs WHERE Id = NEW.Id; END;" })
{
    var failedTask = await TaskId(); var failedRun = await Start(failedTask); var failedHash = await PlanHash(failedTask, failedRun);
    await using (var scope = fixture.Services.CreateAsyncScope()) await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.ExecuteSqlRawAsync(trigger);
    try { await Status(await fixture.Http.PostAsJsonAsync(JobUrl(failedTask, failedRun), new CreateStageRuleChecksRequest(failedHash), json), HttpStatusCode.Conflict); await AssertAbsent(failedRun.CurrentStageExecutionId!.Value); }
    finally { await using var scope = fixture.Services.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.ExecuteSqlRawAsync("DROP TRIGGER fixture_job_failure;"); }
    Check(CheckIds(await Create(failedTask, failedRun, failedHash)).Length == 2, "Retry after rollback did not create the complete set.");
}

var noRulesTask = await TaskId(); var noRulesRun = await Start(noRulesTask, emptyProcessId); var emptyBatch = await Create(noRulesTask, noRulesRun, await PlanHash(noRulesTask, noRulesRun));
Check(CheckIds(emptyBatch).Length == 0, "Empty plan created fake jobs.");
using (var document = JsonDocument.Parse(emptyBatch)) Check(document.RootElement.GetProperty("plan").GetProperty("projectSelection").GetString() == "NotPublished", "Absent publication lost.");
await Publish(emptyProcessId, true); var explicitEmptyTask = await TaskId(); var explicitEmpty = await Start(explicitEmptyTask, emptyProcessId);
var explicitEmptyBatch = await Create(explicitEmptyTask, explicitEmpty, await PlanHash(explicitEmptyTask, explicitEmpty));
using (var document = JsonDocument.Parse(explicitEmptyBatch)) Check(CheckIds(explicitEmptyBatch).Length == 0 && document.RootElement.GetProperty("plan").GetProperty("projectSetExplicitlyEmpty").GetBoolean(), "Explicit empty publication confused with absent.");
(await fixture.Http.PostAsJsonAsync(RunUrl(stoppedTask) + "/switch", new SwitchProcessRunRequest(stoppedRun.Id, emptyProcessId), json)).EnsureSuccessStatusCode();
await Status(await fixture.Http.PostAsJsonAsync(JobUrl(stoppedTask, stoppedRun), new CreateStageRuleChecksRequest(stoppedHash), json), HttpStatusCode.Conflict);
await AssertAbsent(stoppedRun.CurrentStageExecutionId!.Value);
var legacyTask = await TaskId(); var legacy = await Start(legacyTask);
await using (var scope = fixture.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); await db.RunProjectStageRules.Where(row => row.ProcessRunId == legacy.Id).ExecuteDeleteAsync();
    await db.ProcessRuns.Where(row => row.Id == legacy.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.ProjectStageRulesSha256, (string?)null));
}
var legacyBatch = await Create(legacyTask, legacy, await PlanHash(legacyTask, legacy));
using (var document = JsonDocument.Parse(legacyBatch)) Check(CheckIds(legacyBatch).Length == 1 && document.RootElement.GetProperty("plan").GetProperty("projectSelection").GetString() == "LegacyUnknown", "Known legacy subset was falsely published/complete.");

await Publish(processId); Check(await Create(taskId, run, hash) == saved, "New publication changed old jobs.");
await using (var scope = fixture.Services.CreateAsyncScope())
{
    var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>(); var current = (await runs.GetForProjectTaskAsync(taskId, default))!;
    current.SetOpenCodeChat(current.CurrentStageExecutionId!.Value, "ses_assignment_model", "http://fixture/session"); current.BlockCurrentStage(ProcessRun.OpenCodeStageModelUnavailableError); await runs.SaveAsync(taskId, current, default);
    await scope.ServiceProvider.GetRequiredService<ProcessRunHandler>().ChangeStageModelAsync(projectId, taskId, current.Id, current.CurrentStageExecutionId.Value, current.CurrentStageResumeLogSequence, "fixture/other", "high", default);
}
Check(await Create(taskId, repeated, repeatedHash) == repeatedBatch, "Model change replaced durable jobs.");
await Stop(taskId); var beforeSwitch = await ReadRun(taskId);
(await fixture.Http.PostAsJsonAsync(RunUrl(taskId) + "/switch", new SwitchProcessRunRequest(beforeSwitch.Id, emptyProcessId), json)).EnsureSuccessStatusCode();
Check(await Body(await fixture.Http.GetAsync(route)) == saved && await Create(taskId, run, hash) == saved, "Historical read/replay changed old batch.");
await using (var scope = fixture.Services.CreateAsyncScope())
    await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleCheckBatches.Where(row => row.Id == savedBatchId).ExecuteUpdateAsync(update => update.SetProperty(row => row.RunId, noRulesRun.Id));
try
{
    await Status(await fixture.Http.GetAsync(route), HttpStatusCode.Conflict);
    await Status(await fixture.Http.PostAsJsonAsync(route, new CreateStageRuleChecksRequest(hash), json), HttpStatusCode.Conflict);
}
finally
{
    await using var scope = fixture.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleCheckBatches.Where(row => row.Id == savedBatchId).ExecuteUpdateAsync(update => update.SetProperty(row => row.RunId, run.Id));
}

await using (var scope = fixture.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    Check(!await db.RuleReviewAttempts.AnyAsync() && !await db.ProjectRuleCollections.AnyAsync(row => row.ChatId != null), "Assignment storage started an agent.");
}
await File.WriteAllTextAsync(Path.Combine(root, "before-restart.json"), saved); await fixture.DisposeAsync(); fixture = await Fixture.StartAsync(database);
var restored = await Body(await fixture.Http.GetAsync(route)); Check(restored == saved && await Create(taskId, run, hash) == saved, "HTTP host restart changed stable assignments.");
await File.WriteAllTextAsync(Path.Combine(root, "after-restart.json"), restored); await fixture.DisposeAsync();
Console.WriteLine("PASS: atomic exact stage jobs HTTP/SQLite; ID collision preserved; two-host idempotency; input/ownership restrictions; stop/advance/repeat/archive/completed guards; SQL error and disappearing-child rollback; no silent repair; empty/legacy states; publication/model/history/restart identity; no agents. Evidence: " + root);
static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
