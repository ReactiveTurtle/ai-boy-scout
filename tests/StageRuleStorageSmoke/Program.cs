using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using TodoGraph.Api.Endpoints;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using Definition = TodoGraph.Domain.Processes.Process;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
var root = Directory.CreateDirectory(Path.Combine("artifacts", "stage-rule-storage", Guid.NewGuid().ToString("N"))).FullName;
var dbPath = Path.Combine(root, "test.db");
var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(dbPath);
await using var app = builder.Build(); app.MapProcessEndpoints();
Guid projectId, taskId, processId, stageId, secondId;
string legacyHash;
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    await db.GetService<IMigrator>().MigrateAsync("20261117100616_RecordRuleReviewGateReceipts");
    var definition = Definition.Create("Stage rules fixture", "Implement assigned change"); definition.SetOpenCodeProfile("fixture/model", "Fixture prompt", null);
    stageId = definition.Blocks[0].Stages[0].Id; secondId = definition.Blocks[0].AddStage("Accept", "Inspect exact result").Id;
    var historical = definition.CaptureSnapshot().StageSnapshots.Single(s => s.Title == "Этап 1"); legacyHash = historical.Hash;
    await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO process_stage_snapshots (Hash, Model, Title, BasePrompt, Instructions, Role) VALUES ({historical.Hash}, {historical.Model}, {historical.Title}, {historical.BasePrompt}, {historical.Instructions}, {"Standard"})");
    await db.Database.MigrateAsync();
    Check((await db.ProcessStageSnapshots.AsNoTracking().SingleAsync(s => s.Hash == legacyHash)).RulesJson is null, "Upgrade rewrote legacy snapshot contents.");
    var project = Project.Create("Stage rules fixture", root); projectId = project.Id; taskId = project.CreateTask("Keep frozen rules", []).Id;
    await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(definition, default); processId = definition.Id;
    await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
    await scope.ServiceProvider.GetRequiredService<ProcessRunHandler>().StartAsync(projectId, taskId, processId, default);
    Check(!db.Database.HasPendingModelChanges(), "Model snapshot mismatch.");
}
await app.StartAsync(); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(20) };
async Task<ProcessDto> Get() => (await http.GetFromJsonAsync<ProcessDto>($"/api/processes/{processId}"))!;
async Task<ProcessDto> Save(ProcessDefinition definition, int revision)
{
    var response = await http.PutAsJsonAsync($"/api/processes/{processId}/source", new ApplyProcessTextRequest(revision, ProcessTextCodec.Write(definition), "Fixture rule edit"));
    Check(response.IsSuccessStatusCode, "Source save failed: " + await response.Content.ReadAsStringAsync());
    return (await response.Content.ReadFromJsonAsync<ProcessDto>())!;
}
var original = await Get();
Check(original.Blocks.SelectMany(b => b.Stages).All(s => s.Rules.Count == 0), "Upgrade invented stage rules.");
var source = ProcessTextCodec.Read(original.SourceText);
var definitions = source.Blocks[0].Stages.Select(stage => stage with { Rules = stage.Id == stageId
    ? new[] { new ProcessStageRule("NO-PUSH", "Do not publish without a separate human approval."), new ProcessStageRule("VERIFY", "Verify the affected scenario before claiming completion.") }
    : new[] { new ProcessStageRule("VERIFY", "Check that supplied evidence covers the exact accepted result.") } }).ToArray();
var changed = source with { Blocks = [source.Blocks[0] with { Stages = definitions }] };
var configured = await Save(changed, original.DefinitionRevision);
Check(configured.Blocks[0].Stages[0].Rules.Count == 2 && configured.Blocks[0].Stages[1].Rules.Count == 1, "Rules were mixed between stages.");
Check(configured.Blocks[0].Stages[1].Rules[0].Instruction.StartsWith("Check that"), "Same rule ID in another stage was incorrectly merged.");
Check(ProcessTextCodec.Write(ProcessTextCodec.Read(configured.SourceText)) == configured.SourceText, "Lossless rules source roundtrip failed.");
var graphInput = Path.Combine(root, "graph-input.json"); var graphOutput = Path.Combine(root, "graph-output.md");
await File.WriteAllTextAsync(graphInput, System.Text.Json.JsonSerializer.Serialize(configured, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web)));
var graphCommand = new System.Diagnostics.ProcessStartInfo("node") { UseShellExecute = false };
graphCommand.ArgumentList.Add(Path.GetFullPath("tests/StageRuleStorageSmoke/graph-source.cjs")); graphCommand.ArgumentList.Add(graphInput); graphCommand.ArgumentList.Add(graphOutput);
using (var graph = System.Diagnostics.Process.Start(graphCommand)!) { await graph.WaitForExitAsync(); Check(graph.ExitCode == 0, "Graph source author lost rules."); }
configured = await Save(ProcessTextCodec.Read(await File.ReadAllTextAsync(graphOutput)), configured.DefinitionRevision);
Check(configured.Blocks[0].Stages[0].Title.EndsWith("graph edit") && configured.Blocks[0].Stages[0].Rules.Count == 2, "Actual graph-authored source did not preserve rules through REST.");
foreach (var invalidSource in new[] {
    configured.SourceText.Replace("\"id\":\"NO-PUSH\",\"instruction\"", "\"id\":\"NO-PUSH\",\"unexpected\":true,\"instruction\"", StringComparison.Ordinal),
    configured.SourceText.Replace("Do not publish without a separate human approval.", new string('a', 14000), StringComparison.Ordinal)
        .Replace("Verify the affected scenario before claiming completion.", new string('b', 14000), StringComparison.Ordinal) })
{
    Check(invalidSource != configured.SourceText, "Invalid fixture did not alter the serialized rule.");
    using var response = await http.PutAsJsonAsync($"/api/processes/{processId}/source", new ApplyProcessTextRequest(configured.DefinitionRevision, invalidSource, "Reject malformed or over-budget rules"));
    Check(response.StatusCode == HttpStatusCode.BadRequest, "Unknown rule fields or aggregate stage budget accepted.");
}
using (var stale = await http.PutAsJsonAsync($"/api/processes/{processId}/source", new ApplyProcessTextRequest(original.DefinitionRevision, configured.SourceText, "Stale edit")))
    Check(stale.StatusCode == HttpStatusCode.Conflict, "Stale rule edit was accepted.");
await using (var scope = app.Services.CreateAsyncScope())
{
    var oldRun = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(taskId, default))!;
    Check(oldRun.CurrentStageSnapshot!.Hash == legacyHash && oldRun.CurrentStageSnapshot.Rules.Count == 0, "Definition edit rewrote historical execution.");
}
Guid newTaskId; string savedHash;
await using (var scope = app.Services.CreateAsyncScope())
{
    var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>(); var project = (await projects.GetByIdAsync(projectId, default))!;
    newTaskId = project.CreateTask("Capture configured stage rules", []).Id; await projects.SaveChangesAsync(default);
    await scope.ServiceProvider.GetRequiredService<ProcessRunHandler>().StartAsync(projectId, newTaskId, processId, default);
    var run = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(newTaskId, default))!;
    savedHash = run.CurrentStageSnapshot!.Hash;
    Check(savedHash != legacyHash && run.CurrentStageSnapshot.Rules.Count == 2, "Configured stage rules missing from snapshot/hash.");
    var dto = ProcessRunDto.From(newTaskId, project.Tasks.Single(t => t.Id == newTaskId), run);
    Check(dto.CurrentStageRules.Count == 2, "Execution consumer cannot obtain pinned stage rules.");
    run.SetOpenCodeChat(run.CurrentStageExecutionId!.Value, "ses_stage_rule_fixture", "http://fixture/chat"); run.BlockCurrentStage(ProcessRun.OpenCodeStageModelUnavailableError);
    run.ChangeStageModel(run.CurrentStageExecutionId.Value, run.CurrentStageResumeLogSequence, "fixture/other-model", "high");
    await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(newTaskId, run, default);
}
await using (var scope = app.Services.CreateAsyncScope())
{
    var run = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(newTaskId, default))!;
    var snapshot = run.CurrentStageSnapshot!;
    Check(snapshot.Model == "fixture/other-model" && snapshot.Rules.Count == 2 && snapshot.Rules[0].Id == "NO-PUSH", "Model change or restart lost rules.");
    try
    {
        ProcessStageSnapshot.Rehydrate(snapshot.Hash, snapshot.Model, snapshot.BasePrompt, snapshot.Instructions, snapshot.BackwardLink, snapshot.Role,
            snapshot.Variant, snapshot.Title, snapshot.CompletionCriteria, snapshot.Workflow, [new("NO-PUSH", "Tampered")]);
        throw new Exception("Snapshot accepted substituted rules under an old hash.");
    }
    catch (ArgumentException) { }
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    await db.ProcessStageSnapshots.Where(s => s.Hash == snapshot.Hash).ExecuteUpdateAsync(update => update.SetProperty(s => s.RulesJson, "[{\"id\":\"FORGED\",\"instruction\":\"Substituted persisted obligation\"}]"));
    try
    {
        await using var rejected = app.Services.CreateAsyncScope();
        try { await rejected.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(newTaskId, default); throw new Exception("Repository rehydrated corrupted stored rule content."); }
        catch (ArgumentException) { }
    }
    finally { await db.ProcessStageSnapshots.Where(s => s.Hash == snapshot.Hash).ExecuteUpdateAsync(update => update.SetProperty(s => s.RulesJson, ProcessStageRules.ToJson(snapshot.Rules))); }
}
// Invalid input must not mutate the saved definition or create another revision.
var invalid = configured.SourceText.Replace("\"id\":\"VERIFY\"", "\"id\":\"NO-PUSH\"", StringComparison.Ordinal);
using (var response = await http.PutAsJsonAsync($"/api/processes/{processId}/source", new ApplyProcessTextRequest(configured.DefinitionRevision, invalid, "Reject duplicate IDs")))
    Check(response.StatusCode == HttpStatusCode.BadRequest, "Duplicate stage rule IDs accepted.");
Check((await Get()).SourceText == configured.SourceText, "Invalid source mutated persisted rules.");
var buffer = new[] { new ProcessStageRule("A", "Original") };
var process = Definition.Create("Immutable rules", "Fixture"); process.SetOpenCodeProfile("fixture/model", "prompt", null);
process.Blocks[0].SetStageRules(process.Blocks[0].Stages[0].Id, buffer); buffer[0] = new("B", "Overwritten caller buffer");
Check(process.Blocks[0].Stages[0].Rules[0].Id == "A", "Stage retained caller-owned mutable array.");
foreach (var rules in new[] { new[] { new ProcessStageRule("", "instruction") }, new[] { new ProcessStageRule("A", " ") }, new[] { new ProcessStageRule("A", new string('x', 16001)) } })
{
    try { process.Blocks[0].SetStageRules(process.Blocks[0].Stages[0].Id, rules); throw new Exception("Malformed rule accepted."); } catch (ArgumentException) { }
}
var firstSnapshot = process.CaptureSnapshot();
process.Blocks[0].SetStageRules(process.Blocks[0].Stages[0].Id, [new("A", "Changed instruction for the same stable rule")]);
Check(firstSnapshot.StageSnapshots[0].Hash != process.CaptureSnapshot().StageSnapshots[0].Hash && firstSnapshot.StageSnapshots[0].Rules[0].Instruction == "Original", "Rule edit did not change hash or rewrote the captured snapshot.");
await app.StopAsync();
Console.WriteLine("PASS: legacy SQLite upgrade/hash; production HTTP stage-rule save/read; per-stage ownership; lossless source; immutable snapshots/restart/model change; tamper/duplicates/empty/oversize rejection. Evidence: " + root);
static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
