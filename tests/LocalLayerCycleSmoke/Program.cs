using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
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
using static Scenario;
using Definition = TodoGraph.Domain.Processes.Process;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")))
    throw new InvalidOperationException("Run through scripts/invoke-verify.ps1 with a unique SessionId.");
var reviewed = ProcessTextCodec.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "default-development-revision-16.md")));
var reference = ProcessDefinition.From(ProcessTemplateLoader.CreateEditable());
// This historical migration changes only layer gates/commits, not later additions to the process.
// Exercise today's entire graph separately below; do not import unrelated new stages into revision 16.
var currentStages = reference.Blocks.Single().Stages.ToDictionary(stage => LegacyTitle(stage.Title!));
var migrationIds = reviewed.Blocks.Single().Stages.ToDictionary(stage => currentStages[stage.Title!].Id, stage => stage.Id);
var migrationReference = reviewed with { Prompt = reference.Prompt, Blocks = reviewed.Blocks.Select(block => block with
{
    Stages = block.Stages.Select(old => !old.Title!.StartsWith("Согласование результата и следующего шага: ", StringComparison.Ordinal)
        && !old.Title.StartsWith("Локальный коммит после ", StringComparison.Ordinal) ? old : currentStages[old.Title] with
    {
        Id = old.Id, Workflow = currentStages[old.Title].Workflow is not { } workflow ? null : new ProcessStageWorkflow(
            workflow.Transitions.Select(route => route with { TargetStageId = route.TargetStageId is { } target ? migrationIds[target] : null }).ToArray(),
            workflow.Fields, workflow.Actions, workflow.RequiresApproval),
    }).ToArray(),
}).ToArray() };
var update = new CatalogUpdate(migrationReference, reviewed);
var artifacts = Directory.CreateDirectory("artifacts/agent-layer-routing").FullName;
var backup = Path.Combine(artifacts, "catalog-before.json");
using var live = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:5207"), Timeout = TimeSpan.FromSeconds(30) };
if (args.Contains("--capture"))
{
    Check(!File.Exists(backup), "Keep the existing backup; do not overwrite: " + backup);
    var current = (await live.GetFromJsonAsync<ProcessDto[]>("/api/processes"))!.Single(process => process.IsBuiltInDefault);
    Check(current.DefinitionRevision == 16 && current.SourceText.Trim() == File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "default-development-revision-16.md")).Trim(),
        "The reviewed revision 16 changed; reconcile before capture.");
    File.WriteAllText(backup, JsonSerializer.Serialize(current));
    File.WriteAllText(Path.Combine(artifacts, "catalog-before.md"), current.SourceText);
    Console.WriteLine($"Captured revision {current.DefinitionRevision}; no catalog writes."); return;
}

async Task<ProcessDto> Apply(HttpClient client, ProcessDto before)
{
    var source = ProcessTextCodec.Write(update.Correct(ProcessTextCodec.Read(before.SourceText)));
    if (source == before.SourceText) return before;
    using var response = await client.PutAsJsonAsync($"/api/processes/{before.Id}/source", new
    {
        expectedRevision = before.DefinitionRevision, sourceText = source,
        summary = "Пользователь согласует результат или просит доработку; дальнейшую работу и переход между слоями выбирает агент, не кнопка пользователя",
    });
    Check(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    var saved = (await client.GetFromJsonAsync<ProcessDto>($"/api/processes/{before.Id}"))!;
    Check(saved.SourceText == source, "Saved source differs."); return saved;
}

async Task VerifyScenarios(ProcessDefinition definition, string root, IServiceProvider? services)
{
    var stages = definition.Blocks.Single().Stages;
    // CatalogUpdate.VerifyPreserved checks exact migration counts/IDs; current graphs may add unrelated stages.
    foreach (var layer in Layers)
    {
        var gate = stages.Single(stage => stage.Title == Approval(layer));
        Check(gate.Workflow?.RequiresApproval == true, "Local approval is not mandatory.");
        Check(gate.Workflow!.Actions.Select(action => action.Id).SequenceEqual(new[] { "approve", "revise" }), "Only neutral approval/revision actions are allowed.");
        Check(gate.Workflow.Actions[0].IsApproval && !gate.Workflow.Actions[1].IsApproval, "Wrong approval semantics.");
        Check(gate.Workflow.Fields.Single().Label == "Замечания к результату", "The field asks the human to choose a route.");
        Check(!gate.Instructions.Contains("approve-", StringComparison.Ordinal) &&
            !stages.Single(stage => stage.Title == Commit(layer)).Instructions.Contains("approve-", StringComparison.Ordinal), "Route-coded approval remains in instructions.");
        Check(stages.Single(stage => stage.Title == Implementation(layer)).Workflow!.Transitions.All(route => route.TargetStageId == gate.Id),
            "Implementation bypasses its local agreement.");
        Check(stages.Single(stage => stage.Title == Commit(layer)).Workflow!.Transitions.Count(route => route.RequiresCompletion == true) == 6,
            "A committed layer cannot reach every layer/sync.");
    }

    // Every completed-layer pair, including a repeat and a transition backwards.
    foreach (var from in Layers)
    foreach (var to in Layers)
    {
        var scenario = new Scenario(definition, root, services); scenario.StartLayer(from);
        scenario.Move("review", documents: [scenario.Evidence($"# Verified {from}\nNext: {to}")]);
        scenario.Expect(Approval(from)); scenario.Reject(() => scenario.Move("commit"));
        scenario.Wait(); await scenario.RoundTrip();
        foreach (var legacy in Layers.Select(layer => "approve-" + layer.ToLowerInvariant()).Concat(["approve-sync", "approve-implement"]))
            scenario.Reject(() => scenario.Submit(legacy, scenario.Versions));
        scenario.Submit("approve", scenario.Versions); await scenario.RoundTrip();
        scenario.Move("commit"); scenario.Expect(Commit(from)); await scenario.RoundTrip();
        Check(scenario.Run.TaskLog.Any(entry => entry.Text.Contains("approve", StringComparison.Ordinal)), "Neutral approval lost at commit.");
        scenario.Move(to.ToLowerInvariant()); scenario.Expect(Implementation(to));
        Check(scenario.History.TakeLast(4).SequenceEqual(new[] { Implementation(from), Approval(from), Commit(from), Implementation(to) }), "Non-local layer pair path.");
    }

    foreach (var mask in Enumerable.Range(0, 32))
    {
        var selected = Layers.Where((_, index) => (mask & (1 << index)) != 0).ToArray();
        var scenario = new Scenario(definition, root, services); scenario.ReachWorktree();
        scenario.Move(selected.FirstOrDefault()?.ToLowerInvariant() ?? "sync");
        for (var index = 0; index < selected.Length; index++)
            scenario.CompleteLayer(selected[index], selected.ElementAtOrDefault(index + 1)?.ToLowerInvariant() ?? "sync");
        scenario.Expect(Sync); scenario.Move("compatibility"); scenario.Expect(Compatibility);
        scenario.Move(selected.Contains("UI") ? "ui-tests" : "verify");
        if (selected.Contains("UI")) { scenario.Expect(UiTests); scenario.Move("verified"); }
        scenario.Expect(Verify);
        foreach (var layer in Layers)
        foreach (var title in new[] { Implementation(layer), Approval(layer), Commit(layer) })
            Check(scenario.History.Count(item => item == title) == (selected.Contains(layer) ? 1 : 0), "Unexpected layer/gate/commit visit.");
        Check(scenario.History.Count(item => item == Sync) == 1, "Repeated/bypassed common checkpoint.");
        await scenario.RoundTrip();
    }

    // Partial work may hand off only after an explicit local approval, without a false successful implementation/commit.
    foreach (var from in Layers)
    foreach (var to in Layers.Where(layer => layer != from))
    {
        var scenario = new Scenario(definition, root, services); scenario.StartLayer(from);
        scenario.Reject(() => scenario.Move("review", false));
        scenario.Move("coordinate", false, documents: [scenario.Evidence($"# Partial {from}\nPending files and failing check recorded; need {to}; return to {from}. No unverified commit.")]);
        scenario.Expect(Approval(from)); scenario.Reject(() => scenario.Move("handoff-" + to.ToLowerInvariant()));
        scenario.Reject(() => scenario.Move("implement"));
        scenario.Approve("approve"); await scenario.RoundTrip();
        scenario.Move("handoff-" + to.ToLowerInvariant()); scenario.Expect(Implementation(to));
        scenario.CompleteLayer(to, from.ToLowerInvariant()); scenario.Expect(Implementation(from));
        Check(!scenario.History.Contains(Commit(from)), "Partial source was falsely committed.");
        await scenario.RoundTrip();
    }

    var approval = new Scenario(definition, root, services); approval.StartLayer("API");
    approval.Move("review", documents: [approval.Evidence("# API v1\nVerified code and checks.")]);
    approval.Wait(); approval.Comment("Looks fine, but this is only a comment."); approval.Reject(() => approval.Move("commit"));
    approval.Wait(); approval.Submit("revise", approval.Versions); approval.Reject(() => approval.Move("commit"));
    approval.Move("revise", false); approval.Expect(Implementation("API")); approval.Move("review");
    approval.Reject(() => approval.Move("commit")); // A previous approval/interaction cannot authorize another execution.
    var oldVersions = approval.Versions.ToArray();
    approval.Wait([approval.Evidence("# API v2\nChanged local technical decision; needs a new approval.")]);
    File.WriteAllText(Path.Combine(artifacts, "approval-fixture.json"), JsonSerializer.Serialize(approval.UiPayload, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    approval.Reject(() => approval.Submit("approve", oldVersions)); await approval.RoundTrip();
    approval.Submit("approve", approval.Versions);
    approval.Reject(() => approval.Move("commit", documents: [approval.Evidence("# Unapproved v3")]));
    approval.Move("commit"); approval.Move("domain"); approval.Expect(Implementation("Domain"));
    approval.Move("review"); approval.Expect(Approval("Domain")); approval.Reject(() => approval.Move("commit"));
    approval.Approve("approve"); approval.Move("commit"); approval.Move("api"); approval.Move("review");
    approval.Reject(() => approval.Move("commit")); await approval.RoundTrip();

    // Technical verification/review defects enter the specific local gate, never the initial plan/Domain by default.
    foreach (var entry in new[] { Compatibility, Verify, Review })
    foreach (var layer in Layers)
    {
        var scenario = new Scenario(definition, root, services); scenario.ReachWorktree(); scenario.Move("sync");
        scenario.Move("compatibility");
        if (entry != Compatibility) scenario.Move("verify");
        if (entry == Review) scenario.Move("review");
        scenario.Expect(entry); scenario.Move("fix-" + layer.ToLowerInvariant(), false);
        scenario.Expect(Approval(layer)); scenario.Reject(() => scenario.Move("implement"));
        scenario.Approve("approve"); await scenario.RoundTrip();
        scenario.Move("implement"); scenario.Expect(Implementation(layer));
        scenario.CompleteLayer(layer, "sync"); scenario.Move("compatibility"); scenario.Move("verify"); scenario.Move("review");
        scenario.Expect(Review); scenario.Approve("approve"); scenario.Move("mr"); scenario.Expect("Запрос GitLab merge request");
        Check(scenario.History.Count(title => title == Worktree) == 1 && scenario.History.Count(title => title == "План изменений по слоям") == 1,
            "Technical correction replayed initial preparation.");
        Check(scenario.History.Count(title => title == Implementation("Domain")) == (layer == "Domain" ? 1 : 0), "Correction restarted unrelated Domain.");
    }

    var ui = new Scenario(definition, root, services); ui.ReachWorktree(); ui.Move("sync"); ui.Move("compatibility"); ui.Move("ui-tests");
    ui.Wait([new("UiTestPlan.md", "# Agreed UI plan\nTest 1, test 2") { DocumentType = ArtifactDocumentType.Supporting }]);
    var planId = ui.Run.Artifacts.Single(item => item.Name == "UiTestPlan.md").Id;
    ui.Comment("Approve exact UI plan " + planId);
    foreach (var layer in new[] { "API", "UI" })
    {
        ui.Move("fix-" + layer.ToLowerInvariant(), false); ui.Expect(Approval(layer));
        ui.Approve("approve"); ui.Move("implement"); ui.CompleteLayer(layer, "sync");
        ui.Move("compatibility"); ui.Move("ui-tests"); ui.Expect(UiTests); await ui.RoundTrip();
        Check(ui.Versions.Contains(planId), "Unchanged approved UI plan was replaced.");
    }
    ui.Move("verified"); ui.Expect(Verify);
    var requirements = new Scenario(definition, root, services); requirements.StartLayer("UI");
    requirements.Move("coordinate", false); requirements.Move("discuss", false);
    requirements.Expect("Обсуждение требований и решения на базовой ветке");
    Console.WriteLine("PASS: 25 completed layer pairs, 32 subsets, 20 approved partial handoffs with returns, fresh/exact-version approval guards, rejection loop, 15 targeted compatibility/verification/review corrections, UI plan preservation and genuine requirements rediscovery; SQLite round trips.");
}

if (args.Contains("--apply"))
{
    Check(File.Exists(backup), "Capture the catalog once before applying.");
    var captured = JsonSerializer.Deserialize<ProcessDto>(File.ReadAllText(backup))!;
    var before = (await live.GetFromJsonAsync<ProcessDto>($"/api/processes/{captured.Id}"))!;
    var definition = ProcessTextCodec.Read(before.SourceText);
    Check(before.SourceText == captured.SourceText || ProcessTextCodec.Write(update.Correct(definition)) == before.SourceText,
        "The catalog changed since capture; reconcile first.");
    await VerifyScenarios(update.Correct(definition), Directory.GetCurrentDirectory(), null);
    var saved = await Apply(live, before);
    Check(saved.DefinitionRevision == 17, "Expected catalog revision 16 → 17 (or an idempotent repeat of 17).");
    Check((await Apply(live, saved)).DefinitionRevision == saved.DefinitionRevision, "Reapplying changed the revision.");
    await VerifyScenarios(ProcessTextCodec.Read(saved.SourceText), Directory.GetCurrentDirectory(), null);
    File.WriteAllText(Path.Combine(artifacts, "catalog-after.md"), saved.SourceText);
    Console.WriteLine(JsonSerializer.Serialize(new { saved.Id, before = before.DefinitionRevision, after = saved.DefinitionRevision,
        stagesBefore = before.Blocks.Sum(block => block.Stages.Count), stagesAfter = saved.Blocks.Sum(block => block.Stages.Count) })); return;
}

var root = Directory.CreateDirectory(Path.GetFullPath(Path.Combine("artifacts", "agent-layer-routing", Guid.NewGuid().ToString("N")))).FullName;
try
{
    var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
    builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "process.db"));
    await using var app = builder.Build(); app.MapProcessEndpoints();
    var process = Definition.Create("Before local cycles", "Initial"); process.ApplyDefinition(reviewed);
    if (process.OpenCodeModel is null) process.SetOpenCodeProfile("test/model", process.OpenCodePrompt!, null);
    var project = Project.Create("Historical snapshot", root); var historical = project.CreateTask("Keep snapshot", []); historical.StartProcess(process);
    var snapshot = JsonSerializer.Serialize(historical.CurrentProcessRun!.Snapshot);
    await using (var scope = app.Services.CreateAsyncScope())
    {
        await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.EnsureCreatedAsync();
        await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(process, default);
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
        await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(historical.Id, historical.CurrentProcessRun, default);
    }
    await app.StartAsync(); using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
    var before = (await client.GetFromJsonAsync<ProcessDto>($"/api/processes/{process.Id}"))!;
    var saved = await Apply(client, before);
    Check(saved.DefinitionRevision == before.DefinitionRevision + 1, "Expected exactly one revision.");
    Check((await Apply(client, saved)).DefinitionRevision == saved.DefinitionRevision, "Reapplication is not idempotent.");
    using var stale = await client.PutAsJsonAsync($"/api/processes/{process.Id}/source", new
        { expectedRevision = before.DefinitionRevision, sourceText = saved.SourceText, summary = "Stale overwrite" });
    Check(stale.StatusCode == HttpStatusCode.Conflict, "Stale revision accepted.");
    var persisted = ProcessTextCodec.Read(saved.SourceText);
    await VerifyScenarios(persisted, root, app.Services); await VerifyScenarios(reference, root, null);
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var restored = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(historical.Id, default))!;
        Check(JsonSerializer.Serialize(restored.Snapshot) == snapshot, "Existing task snapshot changed.");
        Check(restored.Snapshot.StageSnapshots.Where(stage => stage.Title?.StartsWith("Согласование результата и следующего шага:", StringComparison.Ordinal) == true)
            .All(stage => stage.Workflow!.Actions.Count == 8), "Historical routing actions were silently rewritten.");
    }
    var customized = reviewed with { Blocks = reviewed.Blocks.Select(block => block with { Stages = block.Stages.Select(stage =>
        stage.Title == Approval("API") ? stage with { Instructions = stage.Instructions + " Unreviewed custom policy." } : stage).ToArray() }).ToArray() };
    var rejected = false; try { update.Correct(customized); } catch (InvalidOperationException) { rejected = true; }
    Check(rejected, "Unreviewed custom instructions were overwritten.");
    var unrelated = reviewed with { Prompt = "Custom global rule.\n" + reviewed.Prompt, Blocks = reviewed.Blocks.Select(block => block with { Stages = block.Stages.Select(stage =>
        stage.Title == Implementation("API") ? stage with { Instructions = stage.Instructions + " Preserve unrelated API policy." } : stage).ToArray() }).ToArray() };
    var preserved = update.Correct(unrelated);
    Check(preserved.Prompt!.StartsWith("Custom global rule.\n", StringComparison.Ordinal) &&
        preserved.Blocks.Single().Stages.Single(stage => stage.Title == Implementation("API")).Instructions.EndsWith(" Preserve unrelated API policy.", StringComparison.Ordinal),
        "Unrelated custom instructions changed.");
    await app.StopAsync();
    Console.WriteLine("PASS: current embedded template and real HTTP/SQLite update, atomic version/stale-write guard, idempotence, stable existing IDs/profiles/custom global Git rules, untouched historical snapshots and refusal to overwrite unreviewed instructions. No Git/LLM work executed.");
}
finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }
