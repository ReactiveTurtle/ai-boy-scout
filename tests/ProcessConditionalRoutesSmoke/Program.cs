using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TodoGraph.Api.Endpoints;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Domain.RuleReviews;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.RuleReviews;
using Definition = TodoGraph.Domain.Processes.Process;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
var output = Directory.CreateDirectory(Path.GetFullPath(Path.Combine("artifacts", "process-conditional-routes", Guid.NewGuid().ToString("N")))).FullName;
if (!args.Contains("--model-diff")) ContractChecks.Run(output);
if (args.Contains("--domain")) return;
if (args.Contains("--model-diff"))
{
    await using var db = new TodoGraphDbContext(new DbContextOptionsBuilder<TodoGraphDbContext>().UseSqlite("Data Source=:memory:").Options);
    var snapshot = db.GetService<IModelRuntimeInitializer>().Initialize(db.GetService<IMigrationsAssembly>().ModelSnapshot!.Model, designTime: true);
    var current = db.GetService<IDesignTimeModel>().Model;
    foreach (var operation in db.GetService<IMigrationsModelDiffer>().GetDifferences(snapshot.GetRelationalModel(), current.GetRelationalModel()))
        Console.WriteLine(JsonSerializer.Serialize(new { type = operation.GetType().Name,
            name = operation.GetType().GetProperty("Name")?.GetValue(operation)?.ToString(),
            table = operation.GetType().GetProperty("Table")?.GetValue(operation)?.ToString(),
            columns = operation is Microsoft.EntityFrameworkCore.Migrations.Operations.CreateTableOperation created
                ? created.Columns.Select(column => new { column.Name, column.ColumnType, column.IsNullable }).ToArray() : null }));
    return;
}
await WorkerChecks.RunAsync(output);
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { WebRootPath = Path.GetFullPath("src/TodoGraph.Api/wwwroot") });
builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Error);
builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(output, "test.db"));
await using var app = builder.Build(); app.UseDefaultFiles(); app.UseStaticFiles(); app.MapProcessEndpoints();
app.MapGet("/api/opencode/models", () => Array.Empty<object>());
app.MapGet("/api/inbox/entries", () => new { items = Array.Empty<object>(), sourceErrors = Array.Empty<string>(), nextNotificationsBefore = (int?)null });
app.MapFallbackToFile("index.html");
Guid projectId, processId, firstId, secondId, oldTaskId; string oldSnapshot, legacyJson;
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); await db.Database.MigrateAsync();
    Check(!db.Database.HasPendingModelChanges(), "Model drift.");
    var process = Definition.Create("Independent route contract", "Prepare exact current evidence"); processId = process.Id;
    process.SetOpenCodeProfile("fixture/model", "Use configured routes", null);
    var first = process.Blocks[0].Stages[0]; firstId = first.Id;
    secondId = process.Blocks[0].AddStage("Legacy follow-up", "Keep existing sequential semantics").Id;
    var old = new ProcessStageWorkflow([new("release", "Release", secondId, true), new("revise", "Revise", firstId, false)], [], [new("approve", "Approve", true)], true);
    legacyJson = old.ToJson();
    var expected = $"{{\"transitions\":[{{\"id\":\"release\",\"label\":\"Release\",\"targetStageId\":\"{secondId}\",\"requiresCompletion\":true}},{{\"id\":\"revise\",\"label\":\"Revise\",\"targetStageId\":\"{firstId}\",\"requiresCompletion\":false}}],\"fields\":[],\"actions\":[{{\"id\":\"approve\",\"label\":\"Approve\",\"isApproval\":true}}],\"requiresApproval\":true}}";
    Check(legacyJson == expected && ProcessStageWorkflow.FromJson(legacyJson)!.ToJson() == expected, "Legacy JSON changed.");
    process.Blocks[0].ConfigureStageBehavior(firstId, "Legacy global criterion", old);
    await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(process, default);
    var project = Project.Create("Conditional fixture", output); projectId = project.Id;
    await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
    var task = project.CreateTask("Existing legacy run", []); oldTaskId = task.Id;
    await scope.ServiceProvider.GetRequiredService<IProjectRepository>().SaveChangesAsync(default);
    task.StartProcess(process); await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, task.CurrentProcessRun!, default);
    oldSnapshot = JsonSerializer.Serialize(task.CurrentProcessRun!.Snapshot, json);
}
await app.StartAsync();
try
{
    using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
    var path = $"/api/processes/{processId}";
    var before = (await http.GetFromJsonAsync<ProcessDto>(path, json))!;
    var original = ProcessTextCodec.Read(before.SourceText);
    StageTransition Route(string id, string condition, bool approval, Guid? target) => new(id, id == "release" ? "Publish reviewed result" : id == "archive" ? "Archive accepted result" : "Continue implementation", target)
        { Condition = condition, RequiresApproval = approval };
    var conditional = new ProcessStageWorkflow([
        Route("release", "Reviewed result is ready to publish", true, secondId),
        Route("archive", "User requests archival instead of publication", true, null),
        Route("implement", "Implementation evidence is still incomplete", false, firstId)], [],
        [new("approve-release", "Approve publication of current documents", true) { ApprovalTransitionId = "release" },
         new("approve-archive", "Approve archival of current documents", true) { ApprovalTransitionId = "archive" },
         new("ask", "Clarify requirements", false)], null, StageRouting.Conditions);
    var workflowJson = conditional.ToJson();
    Check(!workflowJson.Contains("requiresCompletion") && JsonDocument.Parse(workflowJson).RootElement.GetProperty("routing").GetString() == "Conditions", "New format retained polarity.");
    Check(!JsonDocument.Parse(workflowJson).RootElement.TryGetProperty("requiresApproval", out _), "New workflow retained stage-wide approval.");
    Reject(() => new ProcessStageWorkflow(conditional.Transitions, [], conditional.Actions, false, StageRouting.Conditions));
    Reject(() => new ProcessStageWorkflow(conditional.Transitions, [], conditional.Actions, null));
    Reject(() => new ProcessStageWorkflow(conditional.Transitions.Select(route => route with { RequiresCompletion = true }).ToArray(), [], conditional.Actions, null, StageRouting.Conditions));
    Reject(() => new ProcessStageWorkflow(conditional.Transitions.Select(route => route with { Condition = " " }).ToArray(), [], conditional.Actions, null, StageRouting.Conditions));
    Reject(() => new ProcessStageWorkflow(conditional.Transitions, [], [new("approve", "Forged generic approval", true)], null, StageRouting.Conditions));
    Reject(() => new ProcessStageWorkflow(conditional.Transitions, [], conditional.Actions, null, (StageRouting)99));
    var definition = original with { Blocks = original.Blocks.Select(block => block with { Stages = block.Stages.Select(stage => stage.Id == firstId
        ? stage with { Workflow = conditional, CompletionCriteria = null } : stage).ToArray() }).ToArray() };
    var source = ProcessTextCodec.Write(definition);
    (await http.PostAsJsonAsync(path + "/source/validate", new ValidateProcessTextRequest(before.DefinitionRevision, source), json)).EnsureSuccessStatusCode();
    Check((await http.GetFromJsonAsync<ProcessDto>(path, json))!.SourceText == before.SourceText, "Read-only validation changed definition.");
    var response = await http.PutAsJsonAsync(path + "/source", new ApplyProcessTextRequest(before.DefinitionRevision, source, "Explicitly convert one Stage only"), json);
    response.EnsureSuccessStatusCode();
    var after = (await http.GetFromJsonAsync<ProcessDto>(path, json))!;
    Check(after.DefinitionRevision == before.DefinitionRevision + 1 && after.Blocks[0].Stages[0].Workflow!.ToJson() == workflowJson && after.Blocks[0].Stages[1].Workflow is null, "One-Stage atomic conversion lost format or changed its neighbor.");
    using (var stale = await http.PutAsJsonAsync(path + "/source", new ApplyProcessTextRequest(before.DefinitionRevision, before.SourceText, "Stale legacy overwrite"), json))
        Check(stale.StatusCode == HttpStatusCode.Conflict, "Stale source overwrote conditional definition.");
    var invalidSource = source.Replace("\"condition\":\"Reviewed result is ready to publish\"", "\"condition\":\"\"", StringComparison.Ordinal);
    Check(invalidSource != source, "Invalid fixture was not changed.");
    using (var invalid = await http.PutAsJsonAsync(path + "/source", new ApplyProcessTextRequest(after.DefinitionRevision, invalidSource, "Invalid condition"), json))
        Check(invalid.StatusCode == HttpStatusCode.BadRequest, "Invalid condition was saved.");
    Check((await http.GetFromJsonAsync<ProcessDto>(path, json))!.SourceText == after.SourceText, "Invalid source partially saved.");

    async Task<ProcessRun> Load(Guid taskId)
    {
        await using var scope = app.Services.CreateAsyncScope();
        return (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(taskId, default))!;
    }
    Check(JsonSerializer.Serialize((await Load(oldTaskId)).Snapshot, json) == oldSnapshot, "Existing run snapshot/hash changed.");
    Check((await Load(oldTaskId)).CurrentStageSnapshot!.Workflow!.ToJson() == legacyJson, "Legacy workflow was reinterpreted.");
    async Task<Guid> Start()
    {
        await using var scope = app.Services.CreateAsyncScope();
        var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>(); var project = (await projects.GetByIdAsync(projectId, default))!;
        var task = project.CreateTask("New conditional execution", []); await projects.SaveChangesAsync(default);
        await scope.ServiceProvider.GetRequiredService<ProcessRunHandler>().StartAsync(projectId, task.Id, processId, default);
        return task.Id;
    }
    async Task Result(Guid id, ProcessStageResult result)
    {
        await using var scope = app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ProcessRunHandler>().SubmitStageResultAsync(projectId, id, result, default);
    }
    ProcessStageResult Move(string route, bool? passed = null) => new(null, null, null, "Actual fixture evidence for the selected condition", null)
        { Decision = new(passed, "Evidence supports the exact selected condition", route) };
    async Task Fails(Func<Task> action)
    {
        try { await action(); } catch (ArgumentException) { return; } catch (InvalidOperationException) { return; }
        throw new Exception("Expected rejected execution/action.");
    }
    var taskId = await Start(); var run = await Load(taskId); var frozenNew = JsonSerializer.Serialize(run.Snapshot, json);
    await Fails(() => Result(taskId, Move("release"))); // no approval
    await Fails(() => Result(taskId, Move("implement", true))); // no hidden polarity, even on an unprotected route
    await Fails(() => Result(taskId, Move("absent")));
    await Result(taskId, Move("implement"));
    Check((await Load(taskId)).CurrentStageId == firstId && (await Load(taskId)).StageExecutions.Count == 2, "Independent unapproved route did not run.");
    Check((await Load(taskId)).TaskLog.Any(entry => entry.Kind == ProcessRunLogEntryKind.StageAssessment && entry.Text.Contains("Implementation evidence is still incomplete") && !entry.Text.Contains("Пройдено:")), "Conditional history retained global passed classification.");
    async Task Ask(Guid id, ProcessArtifactResult? document = null) => await Result(id, new(null, null, "Review the exact current result and choose its configured action.", "Work ready for human decision", null)
        { Decision = new(null, "Waiting for actual route approval", null), Artifacts = document is null ? [] : [document] });
    async Task Approve(Guid id, string action, IReadOnlyList<Guid>? ids = null)
    {
        var current = await Load(id);
        await using var scope = app.Services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<ProcessRunHandler>().ContinueAsync(projectId, id, current.Id,
            current.CurrentStageExecutionId!.Value, current.PendingInteractionId!.Value, action, new Dictionary<string, string>(), ids ?? current.LatestMarkdownArtifactIds(), default);
    }
    await Ask(taskId, new("Result.md", "# Exact reviewed edition") { DocumentType = ArtifactDocumentType.EngineeringDecisions });
    await Fails(() => Approve(taskId, "approve-release", [Guid.NewGuid()]));
    await Approve(taskId, "approve-archive");
    await Fails(() => Result(taskId, Move("release"))); // another route's true approval does not transfer
    await Ask(taskId); await Approve(taskId, "ask");
    await Fails(() => Result(taskId, Move("release"))); // ordinary question/action is not approval
    await Ask(taskId); await Approve(taskId, "approve-release");
    var approved = await Load(taskId);
    await Fails(() => Result(taskId, Move("release") with { Artifacts = [new("Result.md", "# Revised after approval") { ReplacesArtifactId = approved.LatestMarkdownArtifactIds().Single() }] }));
    await Result(taskId, Move("release"));
    run = await Load(taskId); Check(run.CurrentStageId == secondId && run.CurrentStageSnapshot!.Workflow is null, "Route approval did not release exactly the configured target.");
    Check(JsonSerializer.Serialize(run.Snapshot, json) == frozenNew, "Execution mutated the new snapshot.");
    await Result(taskId, new(null, null, null, "Legacy sequential neighbor still works", null));
    Check((await Load(taskId)).Status == ProcessRunStatus.Completed, "Mixed process did not retain legacy neighbor behavior.");

    var finishTask = await Start(); await Ask(finishTask); await Approve(finishTask, "approve-release");
    await Fails(() => Result(finishTask, Move("archive")));
    await Ask(finishTask); await Approve(finishTask, "approve-archive"); await Result(finishTask, Move("archive"));
    Check((await Load(finishTask)).Status == ProcessRunStatus.Completed, "Conditional null target did not finish.");
    var currentSnapshot = run.Snapshot;
    Reject(() => RuleReviewProcessBoundary.Bind(currentSnapshot, firstId));
    var denied = new RuleReviewGateResult([new("Pending", null, "Checks still pending")], false);
    var binding = RuleReviewProcessBoundary.BindExplicit(currentSnapshot, firstId, [secondId]);
    RuleReviewProcessBoundary.Demand(binding, currentSnapshot, denied, firstId, true);
    try { RuleReviewProcessBoundary.Demand(binding, currentSnapshot, denied, secondId, false); throw new Exception("Protected route bypassed review."); } catch (RuleReviewPendingException) { }
    try { RuleReviewProcessBoundary.Demand(binding, currentSnapshot, denied, null, false); throw new Exception("Terminal route bypassed review."); } catch (RuleReviewPendingException) { }
    // The persisted old execution still requires the old passed contract and stage approval.
    await Fails(() => Result(oldTaskId, Move("revise")));
    await Result(oldTaskId, Move("revise", false));
    Check((await Load(oldTaskId)).CurrentStageId == firstId, "Legacy revision stopped working.");
    await File.WriteAllTextAsync(Path.Combine(output, "conditional-source.md"), after.SourceText);
    await File.WriteAllTextAsync(Path.Combine(output, "legacy-snapshot.json"), oldSnapshot);
    Console.WriteLine("PASS: real source HTTP/SQLite; explicit per-Stage format, independent conditions/no polarity, atomic/stale/invalid guards, immutable legacy/new snapshots; route-addressed exact-version approval, unrelated action/approval and revised artifacts rejected; unapproved route and approved completion; explicit mandatory-review binding.");
    if (args.Contains("--browser"))
    {
        var start = new System.Diagnostics.ProcessStartInfo("node") { UseShellExecute = false };
        foreach (var argument in new[] { "tests/ProcessConditionalRoutesSmoke/browser.cjs", app.Urls.Single(), processId.ToString(), firstId.ToString(), output }) start.ArgumentList.Add(argument);
        var ui = args.FirstOrDefault(argument => argument.StartsWith("http://")); if (ui is not null) start.ArgumentList.Add(ui);
        using var browser = System.Diagnostics.Process.Start(start)!; await browser.WaitForExitAsync(); Check(browser.ExitCode == 0, "Conditional compatibility browser failed.");
    }
    if (args.Contains("--editor-browser")) await CanvasEditingChecks.RunAsync(app.Services, app.Urls.Single(), output,
        args.FirstOrDefault(argument => argument.StartsWith("http://")));
    Console.WriteLine("Evidence: " + output);
}
finally { await app.StopAsync(); }

static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
static void Reject(Action action) { try { action(); } catch (ArgumentException) { return; } throw new Exception("Expected invalid contract rejection."); }
