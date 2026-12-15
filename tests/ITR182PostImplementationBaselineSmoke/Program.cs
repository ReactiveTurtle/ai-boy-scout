using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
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
if (args.Any(argument => argument is "--capture" or "--apply"))
    throw new InvalidOperationException("Historical fixture only; do not apply an old baseline policy to the live catalog.");
const string worktreeTitle = "Создание worktree после согласования";
const string syncTitle = "Общая синхронизация базы после реализации";
const string compatibilityTitle = "Совместимость реализации с обновлённой базой";
const string planTitle = "Артефакт изменений по слоям на базовой ветке";
const string planReviewTitle = "Согласование изменений по слоям";
const string verifyTitle = "Проверка результата по сценариям";
const string reviewTitle = "Внутреннее ревью результата";
const string mrTitle = "Запрос GitLab merge request";
const string uiTestTitle = "Тестирование UI: Playwright-сценарии";
string[] layers = ["Domain", "Application", "Infrastructure", "API", "UI"];
string[] removedTitles = ["Fetch и влияние изменений базовой цепочки", "Актуальность базовой цепочки после ожидания",
    "Проверка базовой цепочки перед MR", .. layers.Select(layer => "Проверка rebase после " + layer)];
string[] changedTitles = ["Критика обсуждения: понимание и границы", planTitle, planReviewTitle, worktreeTitle,
    .. layers.Select(layer => "Реализация: " + layer), .. layers.Select(layer => "Локальный коммит после " + layer),
    verifyTitle, reviewTitle, mrTitle];
// Reviewed instructions from catalog revision 13. Refuse to replace subsequently customized policies.
Dictionary<string, string> legacyHashes = new()
{
    [planTitle] = "931d4efeb8991e607407a04b45b5fd77c57e0c2a5b7eed876a6130855943393c",
    [planReviewTitle] = "09096d5e1b6b2de77e24aa8e225f2c34e696a96cfc508e2c2af12b631022dec3",
    [worktreeTitle] = "88a7cafce59203cbe2d217523e93f6ab6a86650aea2f728d607dfe8563132daf",
    ["Реализация: Domain"] = "f735515c1df06915803cc5ee1e322c288befb51fcd89248f91a0f588b61d28ea",
    ["Реализация: Application"] = "7cd9e71663b1a4efbcd5337c80756ff1cf32aec62271838e3754915f78d4ff5a",
    ["Реализация: Infrastructure"] = "6c46c59225a94705c9237d0552bc7a0ff9342e18d680422164f0f206fc580f5e",
    ["Реализация: API"] = "5d675abcb67aebd008d32a169333533b96fb4a176ae048ab9d2b5d4b9610bc6d",
    ["Реализация: UI"] = "6ebdbfc0e9dd8f517ad4208f1a5ade20137a0d5fe0def1ea1d7e3ec6f0768acd",
    ["Локальный коммит после Domain"] = "968b009a9dce0fd81681455565749894b22e06cfc5bc9bcdc1a35e65dcb16ec1",
    ["Локальный коммит после Application"] = "83b795f5fe87f9c6b23451d50b23c085f9e425b8a89d53d4f648064e8e34862f",
    ["Локальный коммит после Infrastructure"] = "867d9b54618315e0b7b31ccd9317d621216a24809f782a4f4de4ae259765ae8e",
    ["Локальный коммит после API"] = "5fb19e82c21702f434f3fd736b8d1f7f99aaeb4f734ac1326f8ee7a855420eb2",
    ["Локальный коммит после UI"] = "8771d69febc531e8a4bfbd9a1759c564fed226089a96e19466a515b5c98f5107",
    [verifyTitle] = "f10882f20ae6acd9202236d10d5dc2af322d79d79ad00a16287f2adf831d9831",
    [mrTitle] = "72e57f7e625003b4fd981ae0eb842ef78e5d7547d0cd67dc0392b336374bcdbe",
};
// Historical revision-13 -> revision-14/15 baseline policy. Local layer cycles have their own smoke.
var reference = ProcessTextCodec.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "default-development-revision-15.md")));
var referenceStages = reference.Blocks.SelectMany(block => block.Stages).ToArray();
var artifactsDirectory = Directory.CreateDirectory("artifacts/itr182").FullName;
var backupPath = Path.Combine(artifactsDirectory, "catalog-before.json");
using var live = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:5207"), Timeout = TimeSpan.FromSeconds(30) };
if (args.Contains("--capture"))
{
    Check(!File.Exists(backupPath), "Backup already exists; keep the original snapshot: " + backupPath);
    var before = (await live.GetFromJsonAsync<ProcessDto[]>("/api/processes"))!.Single(process => process.IsBuiltInDefault);
    File.WriteAllText(backupPath, JsonSerializer.Serialize(before));
    File.WriteAllText(Path.Combine(artifactsDirectory, "catalog-before.md"), before.SourceText);
    Console.WriteLine("Captured catalog revision " + before.DefinitionRevision + ": " + backupPath);
    return;
}
var original = ProcessTextCodec.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "default-development-revision-13.md")));

ProcessDefinition Correct(ProcessDefinition before)
{
    var block = before.Blocks.Single();
    var existing = block.Stages.ToDictionary(stage => stage.Title);
    Check(existing.Keys.All(title => referenceStages.Any(stage => stage.Title == title) || removedTitles.Contains(title)),
        "An unrecognized stage requires reconciliation.");
    var ids = referenceStages.ToDictionary(stage => stage.Id, stage => existing.GetValueOrDefault(stage.Title)?.Id ?? Guid.NewGuid());
    var corrected = referenceStages.Select(template =>
    {
        var old = existing.GetValueOrDefault(template.Title);
        if (old is not null && !changedTitles.Contains(old.Title) && old.Title is not (syncTitle or compatibilityTitle)) return old;
        if (old is not null && old.Instructions != template.Instructions && legacyHashes.TryGetValue(old.Title, out var hash))
            Check(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(old.Instructions))).ToLowerInvariant() == hash,
                "Custom instructions require reconciliation: " + old.Title);
        var workflow = template.Workflow is not { } routes ? null : new ProcessStageWorkflow(
            routes.Transitions.Select(route => route with { TargetStageId = route.TargetStageId is { } id ? ids[id] : null }).ToArray(),
            old?.Workflow?.Fields ?? routes.Fields, old?.Workflow?.Actions ?? routes.Actions, old?.Workflow?.RequiresApproval ?? routes.RequiresApproval);
        if (old is not null)
            return old with { Instructions = template.Instructions, CompletionCriteria = template.CompletionCriteria, Workflow = workflow };
        Check(template.Title is syncTitle or compatibilityTitle, "Missing an existing stage: " + template.Title);
        var profile = existing.GetValueOrDefault("Проверка rebase после Domain");
        return template with { Id = ids[template.Id], Workflow = workflow, Model = profile?.Model ?? template.Model,
            Variant = profile?.Variant ?? template.Variant };
    }).ToArray();
    var prompt = before.Prompt!;
    var start = prompt.IndexOf("Документы задачи:", StringComparison.Ordinal);
    var end = prompt.IndexOf("\n\nПереданные замечания", start, StringComparison.Ordinal);
    Check(start >= 0 && end > start, "Document policy boundaries are unknown.");
    var referenceStart = reference.Prompt!.IndexOf("Документы задачи:", StringComparison.Ordinal);
    var referenceEnd = reference.Prompt.IndexOf("\n\nПереданные замечания", referenceStart, StringComparison.Ordinal);
    prompt = prompt[..start] + reference.Prompt[referenceStart..referenceEnd] + prompt[end..];
    var result = before with { Prompt = prompt, Blocks = [block with { Stages = corrected }] };
    result.ValidateBudget();
    foreach (var stage in corrected)
    {
        Check(stage.BackwardLink is null, "Custom legacy backward link requires reconciliation.");
        Check(stage.Workflow?.Transitions.All(route => route.TargetStageId is null || corrected.Any(target => target.Id == route.TargetStageId)) != false,
            "Dangling stage target: " + stage.Title);
    }
    VerifyPreserved(before, result);
    return result;
}

void VerifyPreserved(ProcessDefinition before, ProcessDefinition after)
{
    Check(before with { Prompt = after.Prompt, Blocks = after.Blocks } == after, "Process settings changed.");
    foreach (var old in before.Blocks.SelectMany(block => block.Stages).Where(stage => !removedTitles.Contains(stage.Title)))
    {
        var current = after.Blocks.SelectMany(block => block.Stages).Single(stage => stage.Id == old.Id);
        var expected = changedTitles.Contains(old.Title) || old.Title is syncTitle or compatibilityTitle
            ? old with { Instructions = current.Instructions, CompletionCriteria = current.CompletionCriteria, Workflow = current.Workflow } : old;
        Check(JsonSerializer.Serialize(expected) == JsonSerializer.Serialize(current), "Unrelated settings changed: " + old.Title);
        if (old.Workflow is not null && current.Workflow is not null)
            Check(new ProcessStageWorkflow(current.Workflow.Transitions, old.Workflow.Fields, old.Workflow.Actions, old.Workflow.RequiresApproval).ToJson() == current.Workflow.ToJson(),
                "Stage fields/actions/approval changed: " + old.Title);
    }
    var oldPrompt = before.Prompt!; var newPrompt = after.Prompt!;
    Check(oldPrompt[..oldPrompt.IndexOf("Документы задачи:", StringComparison.Ordinal)] ==
        newPrompt[..newPrompt.IndexOf("Документы задачи:", StringComparison.Ordinal)], "Global custom fetch policy lost.");
    Check(oldPrompt[oldPrompt.IndexOf("\n\nПереданные замечания", StringComparison.Ordinal)..] ==
        newPrompt[newPrompt.IndexOf("\n\nПереданные замечания", StringComparison.Ordinal)..], "Global custom rules lost.");
}

async Task<ProcessDto> Apply(HttpClient http, ProcessDto before)
{
    var source = ProcessTextCodec.Write(Correct(ProcessTextCodec.Read(before.SourceText)));
    if (source == before.SourceText) return before;
    using var response = await http.PutAsJsonAsync($"/api/processes/{before.Id}/source", new
    {
        expectedRevision = before.DefinitionRevision, sourceText = source,
        summary = "Одна синхронизация базы после всех слоёв; проверка совместимости без автоматического возврата к Domain; точечная актуализация документов и согласование только нужных доработок",
    });
    Check(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    var saved = (await http.GetFromJsonAsync<ProcessDto>($"/api/processes/{before.Id}"))!;
    Check(saved.SourceText == source, "Saved source differs.");
    return saved;
}

async Task VerifyScenarios(ProcessDefinition definition, string root, IServiceProvider? services = null)
{
    var stages = definition.Blocks.SelectMany(block => block.Stages).ToArray();
    Check(!stages.Any(stage => removedTitles.Contains(stage.Title)), "An obsolete checkpoint remains.");
    var byId = stages.ToDictionary(stage => stage.Id);
    foreach (var mask in Enumerable.Range(0, 32))
    {
        var selected = layers.Where((_, index) => (mask & (1 << index)) != 0).ToArray();
        var process = Definition.Create("Scenario", "Initial"); process.ApplyDefinition(definition);
        if (process.OpenCodeModel is null) process.SetOpenCodeProfile("test/model", process.OpenCodePrompt!, null);
        var project = Project.Create("Subset " + mask, root);
        var task = project.CreateTask("Flow", []); task.StartProcess(process);
        ProcessRun Run() => task.CurrentProcessRun!;
        ProcessStageSnapshot Current() => Run().CurrentStageSnapshot!;
        void Move(string? route = null, bool passed = true, string? question = null, IReadOnlyList<ProcessArtifactResult>? documents = null) =>
            task.CompleteCurrentProcessStage(new(null, null, question, "Scripted scenario evidence", null)
                { Decision = new(passed, "Scripted criterion", route), Artifacts = documents ?? [] });
        void Reject(Action action)
        {
            try { action(); } catch (ArgumentException) { return; }
            throw new InvalidOperationException("An invalid decision was accepted at " + Current().Title);
        }
        void Approve()
        {
            var route = Current().Workflow!.Transitions.First(route => route.RequiresCompletion == true).Id;
            Reject(() => Move(route));
            Move(passed: false, question: "Approve current documents");
            Run().SubmitStageAction(Run().CurrentStageExecutionId!.Value, Run().PendingInteractionId!.Value, "approve",
                new Dictionary<string, string>(), Run().LatestMarkdownArtifactIds());
        }
        void Reach(string title)
        {
            for (var step = 0; Current().Title != title && step < stages.Length; step++)
            {
                if (Current().Workflow?.RequiresApproval == true) Approve();
                Move(Current().Workflow?.Transitions.First(route => route.RequiresCompletion == true).Id);
            }
            Check(Current().Title == title, "Did not reach " + title);
        }
        async Task RoundTrip()
        {
            if (services is null) return;
            await using var write = services.CreateAsyncScope();
            await write.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, Run(), default);
            await using var read = services.CreateAsyncScope();
            var restored = (await read.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(task.Id, default))!;
            Check(JsonSerializer.Serialize(restored.Snapshot) == JsonSerializer.Serialize(Run().Snapshot) &&
                restored.CurrentStageId == Run().CurrentStageId && restored.StageExecutions.Count == Run().StageExecutions.Count,
                "Run reconstruction lost routing/snapshot.");
            task.RestoreProcessRun(restored);
        }
        Reach(worktreeTitle);
        if (services is not null)
        {
            await using var scope = services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
        }
        Move(selected.FirstOrDefault()?.ToLowerInvariant() ?? "sync");
        foreach (var layer in selected)
        {
            Check(Current().Title == "Реализация: " + layer, "Wrong layer order.");
            Move(); Check(Current().Title == "Локальный коммит после " + layer, "Commit not immediately after implementation.");
            var next = selected.SkipWhile(item => item != layer).Skip(1).FirstOrDefault()?.ToLowerInvariant() ?? "sync";
            Move(layer == "UI" ? null : next);
            await RoundTrip();
        }
        Check(Current().Title == syncTitle, "Common checkpoint bypassed.");
        foreach (var blocker in new[] { "Dirty tree", "Conflict", "Unknown old boundary", "Fetch unavailable" })
        {
            var execution = Run().CurrentStageExecutionId;
            Reject(() => Move("compatibility", false));
            Move(passed: false, question: blocker);
            Check(Run().Status == ProcessRunStatus.WaitingForUser && Run().CurrentStageExecutionId == execution, "Blocker advanced.");
            await RoundTrip();
            task.SubmitProcessUserResponse("The requested issue is resolved; use the recorded operation.");
        }
        Move("compatibility"); Check(Current().Title == compatibilityTitle, "Rebase restarted implementation.");
        Reject(() => Move("restart-domain"));
        var ui = selected.Contains("UI");
        Move(ui ? "ui-tests" : "verify");
        if (ui) { Check(Current().Title == uiTestTitle, "UI tests bypassed."); Move("verified"); }
        Check(Current().Title == verifyTitle, "General verification bypassed.");
        var visited = Run().StageExecutions.Select(item => byId[item.StageId].Title).ToArray();
        Check(visited.Count(title => title == syncTitle) == 1 && visited.Count(title => title == compatibilityTitle) == 1,
            "Expected exactly one checkpoint/compatibility assessment.");
        foreach (var layer in layers)
        foreach (var prefix in new[] { "Реализация: ", "Локальный коммит после " })
            Check(visited.Count(title => title == prefix + layer) == (selected.Contains(layer) ? 1 : 0), "Unexpected layer visit.");
        Move("review"); Approve(); Move("mr"); Check(Current().Title == mrTitle, "Accepted review repeated baseline check.");
        if (mask == 31)
        {
            // A real event, not the stage boundary, returns to the same checkpoint.
            Move("sync", false); Check(Current().Title == syncTitle, "MR event did not return to common sync.");
            Move("compatibility");
            Move("revise-plan", false, documents: [new ProcessArtifactResult("LayerChanges.md", "# Adaptation\nOnly API requires correction; preserve other completed layers.")
                { DocumentType = ArtifactDocumentType.Supporting }]);
            Check(Current().Title == planTitle, "Incompatibility bypassed document update/plan.");
            Reach(planReviewTitle); Approve(); Move("prepare"); Check(Current().Title == worktreeTitle, "Plan approval repeated baseline check.");
            Move("api"); Move(); Check(Current().Title == "Локальный коммит после API", "Selective correction lost commit.");
            Move("sync"); Move("compatibility");
            Move("ui-tests"); Move("fix-ui", false); Check(Current().Title == "Реализация: UI", "UI fix route lost.");
            Move(); Check(Current().Title == "Локальный коммит после UI", "UI fix bypassed commit.");
            Move(); Move("compatibility"); Move("ui-tests"); Move("verified"); Move("review"); Approve(); Move("mr");
            Check(Current().Title == mrTitle, "Corrected result bypassed repeat verification/review.");
            var history = Run().StageExecutions.Select(item => byId[item.StageId].Title).ToArray();
            Check(history.Count(title => title == "Реализация: Domain") == 1 && history.Count(title => title == "Реализация: API") == 2,
                "Selective correction repeated untouched Domain or missed API.");
            await RoundTrip();
        }
    }
    Console.WriteLine("PASS: 32 subsets; direct layer commits; one checkpoint; compatible rebase does not restart Domain; blockers wait; selective correction requires plan approval; UI fixes and MR-event recovery reverify/review.");
}

var candidate = Correct(original);
if (args.Contains("--apply"))
{
    Check(File.Exists(backupPath), "Capture the reviewed catalog once with --capture before applying: " + backupPath);
    var captured = JsonSerializer.Deserialize<ProcessDto>(File.ReadAllText(backupPath))!;
    var before = (await live.GetFromJsonAsync<ProcessDto>($"/api/processes/{captured.Id}"))!;
    Check(before.SourceText == captured.SourceText || before.SourceText == ProcessTextCodec.Write(Correct(ProcessTextCodec.Read(before.SourceText))),
        "Live catalog changed since capture; reconcile the new revision first.");
    await VerifyScenarios(Correct(ProcessTextCodec.Read(before.SourceText)), Directory.GetCurrentDirectory());
    var saved = await Apply(live, before);
    Check((await Apply(live, saved)).DefinitionRevision == saved.DefinitionRevision, "Live reapplication creates a revision.");
    await VerifyScenarios(ProcessTextCodec.Read(saved.SourceText), Directory.GetCurrentDirectory());
    File.WriteAllText(Path.Combine(artifactsDirectory, "catalog-after.md"), saved.SourceText);
    Console.WriteLine(JsonSerializer.Serialize(new { saved.Id, before = before.DefinitionRevision, after = saved.DefinitionRevision,
        stagesBefore = before.Blocks.Sum(block => block.Stages.Count), stagesAfter = saved.Blocks.Sum(block => block.Stages.Count) }));
    return;
}

var root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "opencode", "itr182-" + Guid.NewGuid().ToString("N"))).FullName;
try
{
    var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
    builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "process.db"));
    await using var app = builder.Build(); app.MapProcessEndpoints();
    var process = Definition.Create("Catalog fixture", "Initial"); process.ApplyDefinition(original);
    if (process.OpenCodeModel is null) process.SetOpenCodeProfile("test/model", process.OpenCodePrompt!, null);
    var project = Project.Create("History", root);
    var historical = project.CreateTask("Keep active snapshot", []); historical.StartProcess(process);
    var snapshot = JsonSerializer.Serialize(historical.CurrentProcessRun!.Snapshot);
    await using (var scope = app.Services.CreateAsyncScope())
    {
        await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.EnsureCreatedAsync();
        await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(process, default);
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
        await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(historical.Id, historical.CurrentProcessRun, default);
    }
    await app.StartAsync();
    using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
    var before = (await client.GetFromJsonAsync<ProcessDto>($"/api/processes/{process.Id}"))!;
    var saved = await Apply(client, before);
    Check(saved.DefinitionRevision == before.DefinitionRevision + 1, "Expected one revision.");
    Check((await Apply(client, saved)).DefinitionRevision == saved.DefinitionRevision, "Reapplication creates another revision.");
    using var stale = await client.PutAsJsonAsync($"/api/processes/{process.Id}/source", new
        { expectedRevision = before.DefinitionRevision, sourceText = saved.SourceText, summary = "stale" });
    Check(stale.StatusCode == HttpStatusCode.Conflict, "Stale revision accepted.");
    await VerifyScenarios(ProcessTextCodec.Read(saved.SourceText), root, app.Services);
    await VerifyScenarios(reference, root);
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var restored = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(historical.Id, default))!;
        Check(JsonSerializer.Serialize(restored.Snapshot) == snapshot, "Stored historical/active snapshot changed.");
    }
    var customized = original with { Blocks = original.Blocks.Select(block => block with { Stages = block.Stages.Select(stage =>
        stage.Title == worktreeTitle ? stage with { Instructions = stage.Instructions + " Unreviewed custom policy." } : stage).ToArray() }).ToArray() };
    var rejected = false;
    try { Correct(customized); } catch (InvalidOperationException) { rejected = true; }
    Check(rejected, "Unreviewed custom policy overwritten.");
    await app.StopAsync();
    Console.WriteLine("PASS: HTTP/SQLite atomic revision, stale-write conflict, idempotence, stable retained IDs/profiles and unrelated/custom fetch policies, persisted active snapshot; unreviewed custom instructions rejected. Git/LLM not exercised.");
}
finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }

static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
