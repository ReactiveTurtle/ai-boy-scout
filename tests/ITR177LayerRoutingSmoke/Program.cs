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
const string marker = "Маршрутизация слоёв:";
const string worktreeTitle = "Создание worktree после согласования";
const string verifyTitle = "Проверка результата по сценариям";
const string uiTestTitle = "Тестирование UI: Playwright-сценарии";
string[] layers = ["Domain", "Application", "Infrastructure", "API", "UI"];
string[] affectedTitles = ["Артефакт изменений по слоям на базовой ветке", "Критика плана слоёв: контракты", worktreeTitle,
    .. layers.Take(4).Select(layer => "Локальный коммит после " + layer)];
// Keep testing the historical triple-routing migration against its own process version.
if (args.Contains("--apply")) throw new InvalidOperationException("Historical migration; use ITR182PostImplementationBaselineSmoke for the current catalog.");
var reference = ProcessTextCodec.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "default-development-revision-13.md")));
var referenceStages = reference.Blocks.SelectMany(block => block.Stages).ToArray();

ProcessDefinition Correct(ProcessDefinition original)
{
    var stages = original.Blocks.SelectMany(block => block.Stages).ToArray();
    var map = referenceStages.ToDictionary(stage => stage.Id, stage => stages.Single(item => item.Title == stage.Title).Id);
    var result = original with { Blocks = original.Blocks.Select(block => block with { Stages = block.Stages.Select(stage =>
    {
        if (!affectedTitles.Contains(stage.Title)) return stage;
        var target = referenceStages.Single(item => item.Title == stage.Title);
        var instructions = stage.Instructions;
        if (!instructions.Contains(marker, StringComparison.Ordinal))
        {
            // Remove only the obsolete unconditional successor; preserve customized Git/fetch rules.
            if (stage.Title.StartsWith("Локальный коммит после ", StringComparison.Ordinal))
            {
                var suffix = "После успешного завершения продолжай к ";
                var index = instructions.LastIndexOf(suffix, StringComparison.Ordinal);
                Check(index >= 0 && instructions[index..].Count(character => character == '.') == 1,
                    "Custom commit conclusion requires manual reconciliation: " + stage.Title);
                instructions = instructions[..index].TrimEnd();
            }
            instructions += " " + target.Instructions[target.Instructions.IndexOf(marker, StringComparison.Ordinal)..];
        }
        else Check(instructions.EndsWith(target.Instructions[target.Instructions.IndexOf(marker, StringComparison.Ordinal)..], StringComparison.Ordinal),
            "Existing routing policy differs; refusing to overwrite: " + stage.Title);
        var workflow = target.Workflow is { } routes && stage.Title != affectedTitles[1]
            ? new ProcessStageWorkflow(routes.Transitions.Select(route => route with { TargetStageId = route.TargetStageId is { } id ? map[id] : null }).ToArray(),
                routes.Fields, routes.Actions, routes.RequiresApproval)
            : stage.Workflow;
        var initialTrialWorkflow = workflow is null ? null : new ProcessStageWorkflow(
            workflow.Transitions.Where(route => route.Id != "revise-plan").ToArray(), workflow.Fields, workflow.Actions, workflow.RequiresApproval);
        Check(stage.Title == affectedTitles[1] || stage.Workflow is null || JsonSerializer.Serialize(stage.Workflow) == JsonSerializer.Serialize(workflow) ||
            JsonSerializer.Serialize(stage.Workflow) == JsonSerializer.Serialize(initialTrialWorkflow),
            "Custom routing requires manual reconciliation: " + stage.Title);
        return stage with { Instructions = instructions, Workflow = workflow };
    }).ToArray() }).ToArray() };
    result.ValidateBudget();
    VerifyPreserved(original, result);
    return result;
}

void VerifyPreserved(ProcessDefinition before, ProcessDefinition after)
{
    Check(before with { Blocks = after.Blocks } == after, "Process settings changed.");
    foreach (var block in before.Blocks)
    {
        var saved = after.Blocks.Single(item => item.Id == block.Id);
        Check(block.Stages.Select(stage => stage.Id).SequenceEqual(saved.Stages.Select(stage => stage.Id)), "Stage IDs/order changed.");
        foreach (var stage in block.Stages)
        {
            var current = saved.Stages.Single(item => item.Id == stage.Id);
            var expected = affectedTitles.Contains(stage.Title) ? stage with { Instructions = current.Instructions,
                Workflow = stage.Title == affectedTitles[1] ? stage.Workflow : current.Workflow } : stage;
            Check(JsonSerializer.Serialize(current) == JsonSerializer.Serialize(expected), "Unrelated settings changed: " + stage.Title);
        }
    }
}

async Task<ProcessDto> Apply(HttpClient http, ProcessDto before)
{
    var source = ProcessTextCodec.Write(Correct(ProcessTextCodec.Read(before.SourceText)));
    if (source == before.SourceText) return before;
    using var response = await http.PutAsJsonAsync($"/api/processes/{before.Id}/source", new
    {
        expectedRevision = before.DefinitionRevision, sourceText = source,
        summary = "Согласованный план явно определяет затронутые слои; переход сразу к первому/следующему применимому слою без лишних реализаций, rebase и коммитов",
    });
    Check(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    var saved = (await http.GetFromJsonAsync<ProcessDto>($"/api/processes/{before.Id}"))!;
    Check(saved.SourceText == source, "Saved source differs from the intended definition.");
    return saved;
}

async Task VerifyScenarios(ProcessDefinition definition, string root, IServiceProvider? services = null)
{
    var process = Definition.Create("Layer routing", "Initial"); process.ApplyDefinition(definition);
    if (process.OpenCodeModel is null) process.SetOpenCodeProfile("test/model", process.OpenCodePrompt!, null);
    var stages = definition.Blocks.SelectMany(block => block.Stages).ToArray();
    var titleById = stages.ToDictionary(stage => stage.Id, stage => stage.Title);
    foreach (var mask in Enumerable.Range(0, 32))
    {
        var selected = layers.Where((_, index) => (mask & (1 << index)) != 0).ToArray();
        var project = Project.Create("Layer subset " + mask, root);
        var task = project.CreateTask("Subset " + mask, []); task.StartProcess(process);
        ProcessRun Run() => task.CurrentProcessRun!;
        ProcessStageSnapshot Current() => Run().CurrentStageSnapshot!;
        void Move(string? route = null, bool passed = true, string? prompt = null, IReadOnlyList<ProcessArtifactResult>? artifacts = null) =>
            task.CompleteCurrentProcessStage(new(null, null, prompt, "Fixture evidence for agreed layer subset " + mask, null)
            { Decision = new(passed, "Scripted criterion evidence", route), Artifacts = artifacts ?? [] });
        void VerifyPlanRevision()
        {
            var currentRun = Run();
            var clone = ProcessRun.Rehydrate(currentRun.Id, currentRun.Snapshot, currentRun.Status, currentRun.CurrentBlockId,
                currentRun.CurrentStageId, currentRun.CurrentUserPrompt, currentRun.PendingUserResponse, currentRun.Error,
                currentRun.BackwardLinkRepeatCounts, currentRun.TaskLog, currentRun.StageExecutions, currentRun.CurrentStageExecutionId,
                artifacts: currentRun.Artifacts, pendingInteractionId: currentRun.PendingInteractionId, lastUserAction: currentRun.LastUserAction);
            task.RestoreProcessRun(clone);
            ExpectArgument(() => Move("revise-plan"), "A passed decision took a revision route.");
            Move("revise-plan", passed: false);
            Check(Current().Title == affectedTitles[0], "New layer did not return to plan agreement.");
            task.RestoreProcessRun(currentRun);
        }
        for (var step = 0; Current().Title != worktreeTitle && step < stages.Length; step++)
        {
            if (Current().Workflow is { RequiresApproval: true } approval)
            {
                ExpectArgument(() => Move(approval.Transitions.First(route => route.RequiresCompletion == true).Id), "Approval gate was bypassed.");
                Move(passed: false, prompt: "Approve the current plan and documents");
                Run().SubmitStageAction(Run().CurrentStageExecutionId!.Value, Run().PendingInteractionId!.Value, "approve",
                    new Dictionary<string, string>(), Run().LatestMarkdownArtifactIds());
            }
            var plan = Current().Title == affectedTitles[0] ? new[] { new ProcessArtifactResult("LayerChanges.md",
                "# Layers\n" + string.Join("\n", layers.Select(layer => $"- {layer}: {(selected.Contains(layer) ? "affected; check its scenario" : "unaffected; no changed contract or dependent scenario")}")))
                { DocumentType = ArtifactDocumentType.Supporting } } : [];
            Move(Current().Workflow?.Transitions.First().Id, artifacts: plan);
        }
        Check(Current().Title == worktreeTitle, "Did not reach worktree.");
        VerifyPlanRevision();
        var execution = Run().CurrentStageExecutionId;
        Move(passed: false, prompt: "Clarify an unknown layer before choosing its route");
        Check(Run().Status == ProcessRunStatus.WaitingForUser && Run().CurrentStageExecutionId == execution, "Question advanced the route.");
        task.SubmitProcessUserResponse("The complete layer matrix is now confirmed.");
        var firstRoute = selected.FirstOrDefault()?.ToLowerInvariant() ?? "verify";
        ExpectArgument(() => Move(firstRoute, passed: false), "A failed criterion took a success route.");
        ExpectArgument(() => Move("not-configured"), "An unknown route was accepted.");
        Move(firstRoute);

        async Task RoundTrip()
        {
            if (services is null) return;
            await using var scope = services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, Run(), default);
            await using var readScope = services.CreateAsyncScope();
            var restored = (await readScope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(task.Id, default))!;
            Check(JsonSerializer.Serialize(restored.Snapshot) == JsonSerializer.Serialize(Run().Snapshot), "Snapshot changed on reconstruction.");
            Check(restored.CurrentStageId == Run().CurrentStageId && restored.StageExecutions.Count == Run().StageExecutions.Count,
                "Route/execution history changed on reconstruction.");
            task.RestoreProcessRun(restored);
        }
        if (services is not null)
        {
            await using var scope = services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
        }
        await RoundTrip();
        foreach (var layer in selected)
        {
            Check(Current().Title == "Реализация: " + layer, "Wrong next layer for subset " + mask);
            Move(); Check(Current().Title == "Проверка rebase после " + layer, "Layer bypassed its rebase check.");
            Check(Current().Workflow!.Transitions.Single(route => route.Id == "restart-domain").TargetStageId ==
                stages.Single(stage => stage.Title == "Реализация: Domain").Id, "Existing rebase restart changed.");
            Move("next"); Check(Current().Title == "Локальный коммит после " + layer, "Layer bypassed its commit.");
            if (layer != "UI") VerifyPlanRevision();
            var next = selected.SkipWhile(item => item != layer).Skip(1).FirstOrDefault()?.ToLowerInvariant() ?? "verify";
            Move(layer == "UI" ? null : next);
            await RoundTrip();
        }
        if (selected.Contains("UI"))
        {
            Check(Current().Title == uiTestTitle, "UI testing was bypassed.");
            Move("verified");
        }
        Check(Current().Title == verifyTitle, "General verification was bypassed.");
        var visited = Run().StageExecutions.Select(item => titleById[item.StageId]).ToArray();
        foreach (var layer in layers)
            foreach (var prefix in new[] { "Реализация: ", "Проверка rebase после ", "Локальный коммит после " })
                Check(visited.Count(title => title == prefix + layer) == (selected.Contains(layer) ? 1 : 0), "Unexpected layer execution: " + mask + "/" + layer);
        Check(visited.Contains(uiTestTitle) == selected.Contains("UI"), "Unexpected UI test execution.");
        if (mask is 9 or 16) Console.WriteLine("PASS subset " + string.Join(" + ", selected) + ": " +
            string.Join(" -> ", visited.SkipWhile(title => title != worktreeTitle)));
    }
}

if (args.Length == 2 && args[0] == "--apply")
{
    using var live = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:5207"), Timeout = TimeSpan.FromSeconds(30) };
    var before = (await live.GetFromJsonAsync<ProcessDto>($"/api/processes/{Guid.Parse(args[1])}"))!;
    // Exercise the intended definition before saving, then verify the actual saved edition.
    await VerifyScenarios(Correct(ProcessTextCodec.Read(before.SourceText)), Directory.GetCurrentDirectory());
    var saved = await Apply(live, before);
    Check((await Apply(live, saved)).DefinitionRevision == saved.DefinitionRevision, "Applying twice creates another revision.");
    await VerifyScenarios(ProcessTextCodec.Read(saved.SourceText), Directory.GetCurrentDirectory());
    Console.WriteLine(JsonSerializer.Serialize(new { saved.Id, before = before.DefinitionRevision, after = saved.DefinitionRevision,
        stages = saved.Blocks.Sum(block => block.Stages.Count), note = "Catalog updated atomically; active task snapshots retain their definitions." }));
    return;
}

var root = Directory.CreateDirectory(Path.Combine(args[0], $"layer-routing-{Guid.NewGuid():N}")).FullName;
try
{
    var builder = WebApplication.CreateBuilder();
    builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
    builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "routes.db"));
    await using var app = builder.Build(); app.MapProcessEndpoints();
    var old = reference with { Blocks = reference.Blocks.Select(block => block with { Stages = block.Stages.Select(stage =>
    {
        if (!affectedTitles.Contains(stage.Title)) return stage;
        var instructions = stage.Instructions[..stage.Instructions.IndexOf(marker, StringComparison.Ordinal)].TrimEnd();
        if (stage.Title.StartsWith("Локальный коммит после ", StringComparison.Ordinal))
        {
            var layer = stage.Title["Локальный коммит после ".Length..];
            instructions += " После успешного завершения продолжай к " + layers[Array.IndexOf(layers, layer) + 1] + ".";
        }
        return stage with { Instructions = instructions + (stage.Title == worktreeTitle ? " Custom fetch rule stays intact." : ""),
            Workflow = stage.Title == affectedTitles[1] ? stage.Workflow : null };
    }).ToArray() }).ToArray() };
    var process = Definition.Create("Existing catalog process", "Initial"); process.ApplyDefinition(old);
    process.SetOpenCodeProfile("test/model", process.OpenCodePrompt!, null);
    var historicalProject = Project.Create("History", root);
    var historical = historicalProject.CreateTask("Keep existing snapshot", []); historical.StartProcess(process);
    var oldSnapshot = JsonSerializer.Serialize(historical.CurrentProcessRun!.Snapshot);
    await using (var scope = app.Services.CreateAsyncScope())
    {
        // This fixture verifies process routing/persistence against the current model, not schema upgrades.
        await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.EnsureCreatedAsync();
        await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(process, default);
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(historicalProject, default);
        await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(historical.Id, historical.CurrentProcessRun, default);
    }
    await app.StartAsync();
    using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
    var before = (await client.GetFromJsonAsync<ProcessDto>($"/api/processes/{process.Id}"))!;
    var saved = await Apply(client, before);
    Check(saved.DefinitionRevision == before.DefinitionRevision + 1, "Expected exactly one catalog revision.");
    Check((await Apply(client, saved)).DefinitionRevision == saved.DefinitionRevision, "Correction is not idempotent.");
    using var stale = await client.PutAsJsonAsync($"/api/processes/{process.Id}/source", new
        { expectedRevision = before.DefinitionRevision, sourceText = saved.SourceText, summary = "Stale update" });
    Check(stale.StatusCode == HttpStatusCode.Conflict, "A stale revision overwrote the process.");
    var definition = ProcessTextCodec.Read(saved.SourceText);
    Check(definition.Blocks.SelectMany(block => block.Stages).Single(stage => stage.Title == worktreeTitle).Instructions.Contains("Custom fetch rule stays intact."),
        "Custom fetch instructions were lost.");
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var restored = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(historical.Id, default))!;
        Check(JsonSerializer.Serialize(restored.Snapshot) == oldSnapshot, "Existing task snapshot changed.");
    }
    await VerifyScenarios(definition, root, app.Services);
    await VerifyScenarios(reference, root);
    await app.StopAsync();
    Console.WriteLine("PASS: all 32 layer subsets through the saved definition and template; SQLite run reconstruction, approval/wait/failed-criterion/unknown-route gates, mandatory UI/general verification; atomic HTTP revision, stale rejection, idempotence, preserved profiles/custom rules/history. Route choices are scripted, not a live-model classification benchmark.");
}
finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }

static void ExpectArgument(Action action, string message)
{
    try { action(); } catch (ArgumentException) { return; }
    throw new InvalidOperationException(message);
}
static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
