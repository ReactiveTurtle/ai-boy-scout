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
using Definition = TodoGraph.Domain.Processes.Process;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")))
    throw new InvalidOperationException("Run through scripts/invoke-verify.ps1 with a unique SessionId.");
var directory = new DirectoryInfo(AppContext.BaseDirectory);
while (!File.Exists(Path.Combine(directory.FullName, "BoyScout.sln"))) directory = directory.Parent!;
var repository = directory.FullName;
var artifacts = Directory.CreateDirectory(Path.Combine(repository, "artifacts/hybrid-openspec")).FullName;
var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
var update = new CatalogUpdate(repository);
var reference = ProcessDefinition.From(ProcessTemplateLoader.CreateEditable());
// Standalone fixtures do not depend on a local application's private catalog backup.
var initialPrompt = reference.Prompt ?? throw new InvalidOperationException("Template prompt missing.");
var baseline = reference with { Prompt = initialPrompt + "\n\nKeep this custom project rule.",
    Blocks = reference.Blocks.Select(block => block with { Stages = block.Stages.Where(stage => stage.Title != CatalogUpdate.EarlyTitle).Select(stage =>
    {
        var text = stage.Instructions.Split("\n\nHybrid OpenSpec:", StringSplitOptions.None)[0];
        if (stage.Title == "Обсуждение требований и решения на базовой ветке")
            text = text.Replace("из Baseline.md в уже подготовленном worktree, без изменений кода.", "из Baseline.md до создания нового worktree.", StringComparison.Ordinal);
        if (stage.Title == "План изменений по слоям") text = text.Replace("на подтверждённом SHA в существующем worktree:", "на подтверждённом SHA до нового worktree:", StringComparison.Ordinal);
        if (stage.Title != CatalogUpdate.ReadyTitle) return stage with { Instructions = text + " Preserve custom stage instruction." };
        return stage with { Title = CatalogUpdate.OldReadyTitle, Instructions = "Only here, after entering this stage and verifying recorded approve of the current plan/related versions, create/diagnose worktree or carry settings. Otherwise wait: passed:false, transitionId:null. Do not reapprove an unchanged approved plan. Use project skills; never create earlier.\n\nKeep native carry/settings checks. Never expose secrets or copy foreign state. Preserve custom readiness policy." };
    }).ToArray() }).ToArray() };
var changed = update.Correct(baseline);
Check(ProcessTextCodec.Write(update.Correct(changed)) == ProcessTextCodec.Write(changed), "Update is not idempotent.");
VerifyDefinition(reference); VerifyDefinition(changed);
Check(changed.Prompt!.Contains("Keep this custom project rule.", StringComparison.Ordinal) &&
    changed.Blocks.Single().Stages.Where(stage => stage.Title is not (CatalogUpdate.EarlyTitle or CatalogUpdate.ReadyTitle))
        .All(stage => stage.Instructions.Contains("Preserve custom stage instruction.", StringComparison.Ordinal)), "Custom rules were lost.");

async Task<ProcessDto> Apply(HttpClient client, ProcessDto before)
{
    var text = ProcessTextCodec.Write(update.Correct(ProcessTextCodec.Read(before.SourceText)));
    if (text == before.SourceText) return before;
    using var response = await client.PutAsJsonAsync($"/api/processes/{before.Id}/source", new
        { expectedRevision = before.DefinitionRevision, sourceText = text, summary = "Гибридный OpenSpec: ранний worktree только для планирования, файловые требования/design/tasks и снимки для согласований TodoGraph" });
    Check(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    var result = (await client.GetFromJsonAsync<ProcessDto>($"/api/processes/{before.Id}"))!;
    Check(result.SourceText == text, "Saved source changed.");
    return result;
}

if (args is ["--verify-capture"])
{
    var captured = JsonSerializer.Deserialize<ProcessDto>(File.ReadAllText(Path.Combine(artifacts, "catalog-before.json")), options)!;
    var proposed = update.Correct(ProcessTextCodec.Read(captured.SourceText));
    VerifyDefinition(proposed);
    File.WriteAllText(Path.Combine(artifacts, "catalog-proposed.md"), ProcessTextCodec.Write(proposed));
    Console.WriteLine($"PASS captured catalog revision {captured.DefinitionRevision}; proposed source written, no live writes.");
    return;
}
if (args is ["--apply"])
{
    var captured = JsonSerializer.Deserialize<ProcessDto>(File.ReadAllText(Path.Combine(artifacts, "catalog-before.json")), options)!;
    VerifyDefinition(update.Correct(ProcessTextCodec.Read(captured.SourceText)));
    using var client = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:5207"), Timeout = TimeSpan.FromSeconds(30) };
    var before = (await client.GetFromJsonAsync<ProcessDto>($"/api/processes/{captured.Id}"))!;
    Check(before.IsBuiltInDefault && before.DefinitionRevision == captured.DefinitionRevision && before.SourceText == captured.SourceText,
        "Live catalog changed since capture; reconcile first. No write performed.");
    var saved = await Apply(client, before);
    VerifyDefinition(ProcessTextCodec.Read(saved.SourceText));
    Check((await Apply(client, saved)).DefinitionRevision == saved.DefinitionRevision, "Repeat created another revision.");
    File.WriteAllText(Path.Combine(artifacts, "catalog-after.json"), JsonSerializer.Serialize(saved, options));
    File.WriteAllText(Path.Combine(artifacts, "catalog-after.md"), saved.SourceText);
    Console.WriteLine($"PASS installed HTTP PUT/GET: revision {before.DefinitionRevision} -> {saved.DefinitionRevision}; existing IDs/profiles/routes and carry policy preserved. No task-run refresh.");
    return;
}
Check(args.Length == 0, "Usage: [--verify-capture | --apply]");
var root = Directory.CreateDirectory(Path.Combine(artifacts, Guid.NewGuid().ToString("N"))).FullName;
try
{
    var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
    builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "test.db"));
    await using var app = builder.Build(); app.MapProcessEndpoints();
    var process = Definition.Create("Before OpenSpec", "Initial"); process.ApplyDefinition(baseline);
    if (process.OpenCodeModel is null) process.SetOpenCodeProfile("fixture/model", process.OpenCodePrompt!, null);
    var project = Project.Create("Historical snapshot", root); var historical = project.CreateTask("Keep existing task", []); historical.StartProcess(process);
    var snapshot = JsonSerializer.Serialize(historical.CurrentProcessRun!.Snapshot);
    await using (var scope = app.Services.CreateAsyncScope())
    {
        await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(process, default);
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
        await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(historical.Id, historical.CurrentProcessRun, default);
    }
    await app.StartAsync(); using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
    var before = (await client.GetFromJsonAsync<ProcessDto>($"/api/processes/{process.Id}"))!;
    var saved = await Apply(client, before);
    Check(saved.DefinitionRevision == before.DefinitionRevision + 1, "Expected one atomic revision.");
    Check((await Apply(client, saved)).DefinitionRevision == saved.DefinitionRevision, "Idempotence failed.");
    using var stale = await client.PutAsJsonAsync($"/api/processes/{process.Id}/source", new
        { expectedRevision = before.DefinitionRevision, sourceText = before.SourceText, summary = "Stale fixture write" });
    Check(stale.StatusCode == HttpStatusCode.Conflict, "Stale overwrite accepted.");
    var stored = ProcessTextCodec.Read(saved.SourceText); VerifyDefinition(stored);
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var restored = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(historical.Id, default))!;
        Check(JsonSerializer.Serialize(restored.Snapshot) == snapshot, "Existing task snapshot changed.");
        var loaded = (await scope.ServiceProvider.GetRequiredService<IProcessRepository>().GetByIdAsync(process.Id, default))!;
        Check(ProcessTextCodec.Write(ProcessDefinition.From(loaded)) == saved.SourceText, "SQLite lost definition.");
        var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
        var trackedProject = (await projects.GetByIdAsync(project.Id, default))!;
        var planningTask = trackedProject.CreateTask("Early planning worktree handoff", []); planningTask.StartProcess(loaded);
        planningTask.CompleteCurrentProcessStage(new(null, null, null, "Confirmed baseline", null)
            { Decision = new(true, "Baseline fixture", null) });
        Check(planningTask.CurrentProcessRun!.CurrentStageSnapshot!.Title == CatalogUpdate.EarlyTitle, "Early preparation was skipped.");
        var worktree = Directory.CreateDirectory(Path.Combine(root, "task-worktree")).FullName;
        planningTask.CompleteCurrentProcessStage(new(null, null, null, "Prepared planning directory without product code", null)
        {
            WorkingDirectory = worktree, Decision = new(true, "Directory fixture", null),
            Artifacts = [new("OpenSpecContext.md", "# Context\nmode: enabled\nworktree: " + worktree) { DocumentType = ArtifactDocumentType.Supporting }],
        });
        await projects.SaveChangesAsync(default);
        await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(planningTask.Id, planningTask.CurrentProcessRun, default);
        await using var read = app.Services.CreateAsyncScope();
        var handoff = (await read.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(planningTask.Id, default))!;
        Check(handoff.CurrentStageSnapshot!.Title == "Обсуждение требований и решения на базовой ветке" && handoff.WorkingDirectory == worktree &&
            handoff.Artifacts.Single(item => item.Name == "OpenSpecContext.md").Content.Contains(worktree, StringComparison.Ordinal),
            "Early workingDirectory/change context did not survive SQLite handoff into discussion.");
    }
    await app.StopAsync();
    Console.WriteLine("PASS HTTP/SQLite: atomic source revision, 409 stale guard, idempotence, existing snapshots unchanged; both embedded and migrated hybrid graphs valid.");
}
finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }

static void VerifyDefinition(ProcessDefinition definition)
{
    definition.ValidateBudget();
    var source = ProcessTextCodec.Write(definition);
    Check(ProcessTextCodec.Write(ProcessTextCodec.Read(source)) == source, "Source round-trip failed.");
    var stages = definition.Blocks.Single().Stages;
    Check(stages[0].Title == "Задача, базовая ветка и цепочка MR" && stages[1].Title == CatalogUpdate.EarlyTitle &&
        stages[2].Title == "Обсуждение требований и решения на базовой ветке", "Wrong early-worktree order.");
    Check(stages[1].Workflow is null && stages[1].Instructions.Contains("openspec context --json", StringComparison.Ordinal) &&
        stages[1].Instructions.Contains("root:null", StringComparison.Ordinal) && stages[1].Instructions.Contains("не запускай init", StringComparison.Ordinal), "Unsafe root/bootstrap policy.");
    Check(stages[1].Instructions.Contains("files own plans", StringComparison.Ordinal) &&
        stages[1].Instructions.Contains("Explicitly disabled mode", StringComparison.Ordinal), "Hybrid ownership or disabled path missing.");
    foreach (var layer in new[] { "Domain", "Application", "Infrastructure", "API", "UI" })
    {
        var stage = stages.Single(item => item.Title == "Реализация: " + layer);
        Check(stage.Instructions.Contains("instructions apply", StringComparison.Ordinal) && stage.Instructions.Contains("sourcePath/line", StringComparison.Ordinal) &&
            stage.Instructions.Contains("blocked", StringComparison.Ordinal) && stage.Instructions.Contains("[x]", StringComparison.Ordinal), "Missing layer apply bounds: " + layer);
        Check(stage.Workflow!.Transitions.All(route => route.TargetStageId == stages.Single(item => item.Title == "Согласование результата и следующего шага: " + layer).Id),
            "Layer approval bypass: " + layer);
    }
    // Exercise the actual domain graph for every applicable-layer subset; do not call LLM/Git or claim its quality.
    string[] layers = ["Domain", "Application", "Infrastructure", "API", "UI"];
    foreach (var mask in Enumerable.Range(0, 32))
    {
        var process = Definition.Create("Hybrid fixture", "Initial"); process.ApplyDefinition(definition);
        if (process.OpenCodeModel is null) process.SetOpenCodeProfile("fixture/model", process.OpenCodePrompt!, null);
        var task = Project.Create("Hybrid", Path.GetTempPath()).CreateTask("Bounded layer work", []); task.StartProcess(process);
        ProcessRun Run() => task.CurrentProcessRun!;
        string Current() => Run().CurrentStageSnapshot!.Title!;
        void Move(string? route = null, bool passed = true, string? prompt = null, IReadOnlyList<ProcessArtifactResult>? artifacts = null) =>
            task.CompleteCurrentProcessStage(new(null, null, prompt, "Controlled fixture evidence, not an LLM decision", null)
                { Decision = new(passed, "Controlled fixture", route), Artifacts = artifacts ?? [] });
        void Approve()
        {
            Move(passed: false, prompt: "Согласуете актуальную редакцию?");
            Run().SubmitStageAction(Run().CurrentStageExecutionId!.Value, Run().PendingInteractionId!.Value, "approve", new Dictionary<string, string>(), Run().LatestMarkdownArtifactIds());
        }
        for (var step = 0; Current() != CatalogUpdate.ReadyTitle && step < stages.Count; step++)
        {
            var wf = Run().CurrentStageSnapshot!.Workflow;
            if (wf?.RequiresApproval == true)
            {
                Reject(() => Move(wf.Transitions.First(route => route.RequiresCompletion == true).Id));
                Approve();
            }
            Move(wf?.Transitions.First(route => route.RequiresCompletion == true).Id);
        }
        Check(Current() == CatalogUpdate.ReadyTitle, "Could not reach implementation readiness gate.");
        var selected = layers.Where((_, index) => (mask & (1 << index)) != 0).ToArray();
        Move(selected.FirstOrDefault()?.ToLowerInvariant() ?? "sync");
        for (var index = 0; index < selected.Length; index++)
        {
            Check(Current() == "Реализация: " + selected[index], "Wrong implementation layer.");
            Move("review"); Reject(() => Move("commit")); Approve(); Move("commit");
            Move(selected.ElementAtOrDefault(index + 1)?.ToLowerInvariant() ?? "sync");
        }
        Check(Current() == "Общая синхронизация базы после реализации", "Layer subset bypassed/repeated common sync.");
    }
    // Exact-version guard also applies to file projections; multiple specs are one coherent Requirements snapshot.
    var p = Definition.Create("Review fixture", "Initial"); p.ApplyDefinition(definition);
    if (p.OpenCodeModel is null) p.SetOpenCodeProfile("fixture/model", p.OpenCodePrompt!, null);
    var t = Project.Create("Review", Path.GetTempPath()).CreateTask("Review file snapshot", []); t.StartProcess(p);
    var r = t.CurrentProcessRun!;
    void Next(string? route = null, string? prompt = null, IReadOnlyList<ProcessArtifactResult>? outputs = null) =>
        t.CompleteCurrentProcessStage(new(null, null, prompt, "Fixture", null) { Decision = new(prompt is null, "Fixture", route), Artifacts = outputs ?? [] });
    var body = "# File snapshot\n## proposal.md (SHA-256: fixture)\nProposal\n## specs/a/spec.md\nA\n## specs/b/spec.md\nB";
    Next(); Next(); Next(outputs: [new("Discussion.md", body) { DocumentType = ArtifactDocumentType.Requirements }]); Next("review");
    Next(prompt: "Согласуете требования?");
    var oldIds = r.LatestMarkdownArtifactIds();
    r.SubmitStageAction(r.CurrentStageExecutionId!.Value, r.PendingInteractionId!.Value, "approve", new Dictionary<string, string>(), oldIds);
    var id = oldIds.Single();
    Reject(() => Next("plan", outputs: [new("Discussion.md", body + "\nChanged source", id) { DocumentType = ArtifactDocumentType.Requirements }]));
    Next("plan");
    Console.WriteLine("PASS hybrid graph: 32 layer subsets, early planning/pre-code gates, mandatory approval, exact-version rejection and multi-spec projection; max instruction bytes=" + stages.Max(stage => ProcessDefinition.InstructionBytes(definition.Prompt, stage)));
}

static void Reject(Action action)
{
    var rejected = false; try { action(); } catch (Exception error) when (error is ArgumentException or InvalidOperationException) { rejected = true; }
    Check(rejected, "Expected decision rejection.");
}
static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
