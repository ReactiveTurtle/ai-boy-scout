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
var repositoryDirectory = new DirectoryInfo(AppContext.BaseDirectory);
while (!File.Exists(Path.Combine(repositoryDirectory.FullName, "BoyScout.sln")))
    repositoryDirectory = repositoryDirectory.Parent ?? throw new InvalidOperationException("Repository root not found.");
Directory.SetCurrentDirectory(repositoryDirectory.FullName);
const string reviewTitle = "Исправления по GitLab review";
const string testTitle = "Повторные Playwright и локальные API-тесты после review";
const string integrationTitle = "Ожидание интеграции каскада";
const string oldReviewPolicy = "Когда собственный MR влит, необходимые approvals выполнены и свои обсуждения разрешены, выбери integrate, а не завершение: merge в открытого родителя ещё не означает main.";
const string reviewMarker = "После устранения всех своих actionable замечаний";
const string integrationMarker = " Повторные проверки после review:";
const string reviewCriterionMarker = " Переход к повторным тестам";
const string integrationCriterionMarker = " PostReviewTestResults.md";
var reference = ProcessDefinition.From(ProcessTemplateLoader.CreateEditable());
var references = reference.Blocks.SelectMany(block => block.Stages).ToDictionary(stage => stage.Title!);
var testTemplate = references[testTitle];
string Suffix(string text, string marker) => text[text.IndexOf(marker, StringComparison.Ordinal)..];
var reviewPolicy = references[reviewTitle].Instructions;
reviewPolicy = reviewPolicy[reviewPolicy.IndexOf(reviewMarker, StringComparison.Ordinal)..reviewPolicy.LastIndexOf(" Не делай push", StringComparison.Ordinal)];
var reviewCriterion = Suffix(references[reviewTitle].CompletionCriteria!, reviewCriterionMarker);
var integrationPolicy = Suffix(references[integrationTitle].Instructions, integrationMarker);
var integrationCriterion = Suffix(references[integrationTitle].CompletionCriteria!, integrationCriterionMarker);

ProcessDefinition Correct(ProcessDefinition before)
{
    var block = before.Blocks.Single(item => item.Stages.Any(stage => stage.Title == reviewTitle));
    var stages = block.Stages.ToList();
    var review = stages.Single(stage => stage.Title == reviewTitle);
    var integration = stages.Single(stage => stage.Title == integrationTitle);
    var existing = stages.SingleOrDefault(stage => stage.Title == testTitle);
    var id = existing?.Id ?? Guid.NewGuid();
    var ids = references.Values.ToDictionary(stage => stage.Id, stage => stage.Title == testTitle ? id : stages.Single(item => item.Title == stage.Title).Id);
    var test = testTemplate with
    {
        Id = id, Model = existing?.Model ?? stages.Single(stage => stage.Title == "Тестирование UI: Playwright-сценарии").Model,
        Variant = existing?.Variant ?? stages.Single(stage => stage.Title == "Тестирование UI: Playwright-сценарии").Variant,
        Workflow = new(testTemplate.Workflow!.Transitions.Select(route => route with { TargetStageId = ids[route.TargetStageId!.Value] }).ToArray(), [], [], false),
    };
    if (existing is not null)
        Check(JsonSerializer.Serialize(existing) == JsonSerializer.Serialize(test), "Custom post-review stage needs reconciliation.");
    else stages.Insert(stages.IndexOf(integration), test);
    var route = review.Workflow!.Transitions.Single(item => item.Id == "integrate");
    Check(route.RequiresCompletion == true && route.TargetStageId == (existing is null ? integration.Id : id), "Custom review routing needs reconciliation.");
    var instructions = review.Instructions;
    if (!instructions.Contains(reviewMarker, StringComparison.Ordinal))
    {
        Check(instructions.Contains(oldReviewPolicy, StringComparison.Ordinal), "Custom review readiness policy needs reconciliation.");
        instructions = instructions.Replace(oldReviewPolicy, reviewPolicy, StringComparison.Ordinal);
    }
    else Check(instructions.Contains(reviewPolicy, StringComparison.Ordinal), "Custom review readiness policy differs.");
    stages[stages.FindIndex(stage => stage.Id == review.Id)] = review with
    {
        Instructions = instructions,
        CompletionCriteria = Append(review.CompletionCriteria!, reviewCriterion),
        Workflow = new(review.Workflow.Transitions.Select(item => item == route ? item with
            { Label = references[reviewTitle].Workflow!.Transitions.Single(item => item.Id == "integrate").Label, TargetStageId = id } : item).ToArray(),
            review.Workflow.Fields, review.Workflow.Actions, review.Workflow.RequiresApproval),
    };
    var retest = integration.Workflow!.Transitions.SingleOrDefault(item => item.Id == "retest");
    Check(retest is null || (retest.RequiresCompletion == false && retest.TargetStageId == id), "Custom retest route needs reconciliation.");
    var retestTemplate = references[integrationTitle].Workflow!.Transitions.Single(item => item.Id == "retest");
    stages[stages.FindIndex(stage => stage.Id == integration.Id)] = integration with
    {
        Instructions = Append(integration.Instructions, integrationPolicy),
        CompletionCriteria = Append(integration.CompletionCriteria!, integrationCriterion),
        Workflow = new(retest is null ? [.. integration.Workflow.Transitions, retestTemplate with { TargetStageId = id }] : integration.Workflow.Transitions,
            integration.Workflow.Fields, integration.Workflow.Actions, integration.Workflow.RequiresApproval),
    };
    var result = before with { Blocks = before.Blocks.Select(item => item.Id == block.Id ? item with { Stages = stages } : item).ToArray() };
    result.ValidateBudget(); VerifyPreserved(before, result);
    return result;
}

async Task<ProcessDto> Apply(HttpClient client, ProcessDto before)
{
    var source = ProcessTextCodec.Write(Correct(ProcessTextCodec.Read(before.SourceText)));
    if (source == before.SourceText) return before;
    using var response = await client.PutAsJsonAsync($"/api/processes/{before.Id}/source", new
    {
        expectedRevision = before.DefinitionRevision, sourceText = source,
        summary = "После исправлений review и approvals повторно выполнить Playwright и локальные API-тесты до ожидания merge; устаревшие результаты требуют нового прогона",
    });
    Check(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
    var saved = (await client.GetFromJsonAsync<ProcessDto>($"/api/processes/{before.Id}"))!;
    Check(saved.SourceText == source, "Saved source differs.");
    VerifyRoutes(ProcessTextCodec.Read(saved.SourceText));
    return saved;
}

if (args.Contains("--apply"))
{
    using var client = new HttpClient { BaseAddress = new Uri("http://127.0.0.1:5207") };
    var before = (await client.GetFromJsonAsync<ProcessDto[]>("/api/processes"))!.Single(process => process.IsBuiltInDefault);
    // Refuse to apply to an unseen concurrent revision. Inspect it first instead of overwriting it.
    Check(before.SourceText == JsonDocument.Parse(File.ReadAllText("artifacts/post-review-tests-catalog-before.json")).RootElement.GetProperty("sourceText").GetString(),
        "Live catalog changed since discovery; inspect the new revision before applying.");
    var saved = await Apply(client, before);
    Check((await Apply(client, saved)).DefinitionRevision == saved.DefinitionRevision, "Live apply is not idempotent.");
    File.WriteAllText("artifacts/post-review-tests-catalog-after.json", JsonSerializer.Serialize(saved));
    Console.WriteLine($"PASS live HTTP save/reload: process {saved.Id}, revision {before.DefinitionRevision} -> {saved.DefinitionRevision}, {saved.Blocks.Sum(block => block.Stages.Count)} stages; stable IDs/profiles/custom rules, idempotent.");
    return;
}
Check(args.Length == 0 || (args.Length == 2 && args[0] == "--catalog-snapshot"), "Usage: [--apply | --catalog-snapshot path]");
reference.ValidateBudget(); VerifyRoutes(reference);
// Default is self-contained; an explicit snapshot also checks the installed catalog's custom policies.
var original = args.Length == 2
    ? ProcessTextCodec.Read(JsonDocument.Parse(File.ReadAllText(args[1])).RootElement.GetProperty("sourceText").GetString()!)
    : reference with { Blocks = reference.Blocks.Select(block => block with
    {
        Stages = block.Stages.Where(stage => stage.Title != testTitle).Select(stage => stage.Title == reviewTitle ? stage with
        {
            Instructions = stage.Instructions.Replace(reviewPolicy, oldReviewPolicy, StringComparison.Ordinal),
            CompletionCriteria = stage.CompletionCriteria![..^reviewCriterion.Length],
            Workflow = new(stage.Workflow!.Transitions.Select(route => route.Id == "integrate" ? route with
                { TargetStageId = references[integrationTitle].Id } : route).ToArray(), stage.Workflow.Fields, stage.Workflow.Actions, stage.Workflow.RequiresApproval),
        } : stage.Title == integrationTitle ? stage with
        {
            Instructions = stage.Instructions[..^integrationPolicy.Length], CompletionCriteria = stage.CompletionCriteria![..^integrationCriterion.Length],
            Workflow = new(stage.Workflow!.Transitions.Where(route => route.Id != "retest").ToArray(), stage.Workflow.Fields, stage.Workflow.Actions, stage.Workflow.RequiresApproval),
        } : stage).ToArray(),
    }).ToArray() };
Check(!original.Blocks.SelectMany(block => block.Stages).Any(stage => stage.Title == testTitle), "Expected a pre-change captured catalog.");
var corrected = Correct(original);
VerifyRoutes(corrected);
Check(ProcessTextCodec.Write(Correct(corrected)) == ProcessTextCodec.Write(corrected), "Correction is not idempotent.");
var root = Directory.CreateDirectory(Path.Combine("artifacts", "post-review-regression-" + Guid.NewGuid().ToString("N"))).FullName;
try
{
    var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
    builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "tests.db"));
    await using var app = builder.Build(); app.MapProcessEndpoints();
    var process = Definition.Create("Catalog", "Initial"); process.ApplyDefinition(original);
    if (process.OpenCodeModel is null) process.SetOpenCodeProfile("test/model", process.OpenCodePrompt!, null);
    var project = Project.Create("Post-review checks", root);
    var historical = project.CreateTask("Historical", []); historical.StartProcess(process);
    var historicalSnapshot = JsonSerializer.Serialize(historical.CurrentProcessRun!.Snapshot);
    await using (var scope = app.Services.CreateAsyncScope())
    {
        await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(process, default);
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
        await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(historical.Id, historical.CurrentProcessRun, default);
    }
    await app.StartAsync();
    using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
    var before = (await client.GetFromJsonAsync<ProcessDto>($"/api/processes/{process.Id}"))!;
    var saved = await Apply(client, before);
    Check(saved.DefinitionRevision == before.DefinitionRevision + 1, "Expected one new catalog version.");
    Check((await Apply(client, saved)).DefinitionRevision == saved.DefinitionRevision, "Repeated save changed revision.");
    using var stale = await client.PutAsJsonAsync($"/api/processes/{process.Id}/source", new
        { expectedRevision = before.DefinitionRevision, sourceText = before.SourceText, summary = "Stale overwrite" });
    Check(stale.StatusCode == HttpStatusCode.Conflict, "Stale overwrite accepted.");
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var repository = scope.ServiceProvider.GetRequiredService<IProcessRepository>();
        var reopened = (await repository.GetByIdAsync(process.Id, default))!;
        Check(ProcessTextCodec.Write(ProcessDefinition.From(reopened)) == saved.SourceText, "SQLite lost definition.");
        Check((await repository.ListVersionsAsync(process.Id, default)).Count == 2, "Version history differs.");
        var restored = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(historical.Id, default))!;
        Check(JsonSerializer.Serialize(restored.Snapshot) == historicalSnapshot, "Historical run snapshot changed.");
    }
    // Start at review, retaining every other real stage/route for repair scenarios.
    var definition = ProcessTextCodec.Read(saved.SourceText);
    var stages = definition.Blocks.Single().Stages;
    var ordered = new[] { stages.Single(stage => stage.Title == reviewTitle) }.Concat(stages.Where(stage => stage.Title != reviewTitle)).ToArray();
    process.ApplyDefinition(definition with { Blocks = [new(definition.Blocks.Single().Id, ordered)] });
    var task = project.CreateTask("Review regression", []); task.StartProcess(process);
    ProcessRun Run() => task.CurrentProcessRun!;
    string Current() => Run().CurrentStageSnapshot!.Title!;
    void Move(string? route, bool passed = true, string? prompt = null, IReadOnlyList<ProcessArtifactResult>? artifacts = null) =>
        task.CompleteCurrentProcessStage(new(null, null, prompt, "Scripted evidence, not live GitLab/browser/API tests", null)
            { Decision = new(passed, "Scripted criterion", route), Artifacts = artifacts ?? [] });
    void Reject(string route)
    {
        var execution = Run().CurrentStageExecutionId;
        var rejected = false;
        try { Move(route, false); } catch (ArgumentException) { rejected = true; }
        Check(rejected && Run().CurrentStageExecutionId == execution, "Failed result advanced to " + route);
    }
    async Task RoundTrip()
    {
        var expected = JsonSerializer.Serialize(new { Run().Status, Run().Snapshot, Run().CurrentStageExecutionId, Run().CurrentUserPrompt, Run().TaskLog,
            Artifacts = Run().Artifacts.Select(item => new { item.Id, item.Content }) });
        await using (var scope = app.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, Run(), default);
        await using (var scope = app.Services.CreateAsyncScope())
            task.RestoreProcessRun((await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(task.Id, default))!);
        Check(expected == JsonSerializer.Serialize(new { Run().Status, Run().Snapshot, Run().CurrentStageExecutionId, Run().CurrentUserPrompt, Run().TaskLog,
            Artifacts = Run().Artifacts.Select(item => new { item.Id, item.Content }) }), "Run evidence/state lost in SQLite.");
    }
    void Approve()
    {
        Move(null, false, "Approve this result/repair, not merely the UI test plan");
        Run().SubmitStageAction(Run().CurrentStageExecutionId!.Value, Run().PendingInteractionId!.Value, "approve", new Dictionary<string, string>(), Run().LatestMarkdownArtifactIds());
    }
    Move(null, false, "Missing required approval or unresolved discussion"); await RoundTrip();
    Check(Current() == reviewTitle && Run().Status == ProcessRunStatus.WaitingForUser, "Incomplete review advanced.");
    task.SubmitProcessUserResponse("Recheck actual GitLab evidence"); Reject("integrate");
    // Existing comment fix/commit/reply loop still precedes approvals and the new stage.
    Move("commit"); Check(Current() == "Локальный коммит по GitLab review", "Review skipped commit.");
    Move("reply"); Move("review"); Check(Current() == reviewTitle, "Reply skipped review.");
    Move("integrate"); Check(Current() == testTitle, "Approved review bypassed repeat testing.");
    foreach (var blocker in new[] { "Plan revision not agreed", "Playwright failed", "API tests failed", "No API tests/access", "Stale local source or wrong running API" })
    {
        Reject("verified");
        var execution = Run().CurrentStageExecutionId;
        Move(null, false, blocker); await RoundTrip();
        Check(Current() == testTitle && Run().Status == ProcessRunStatus.WaitingForUser, "Blocker advanced.");
        task.SubmitProcessUserResponse("Environment repaired; execute tests and verify evidence");
        Check(Run().CurrentStageExecutionId == execution, "Blocker restarted the stage.");
    }
    Move("review", false); Check(Current() == reviewTitle, "New discussion/withdrawn approval skipped review.");
    Move("integrate");
    Move("fix-api", false); Check(Current() == "Согласование результата и следующего шага: API", "API defect skipped its approval.");
    Reject("implement"); Approve(); Move("implement");
    Check(Current() == "Реализация: API", "Repair owner is incorrect.");
    Move("review"); Approve(); Move("commit"); Move("sync"); Move("compatibility"); Move("ui-tests");
    Check(Current() == "Тестирование UI: Playwright-сценарии", "Repair bypassed initial verification path.");
    Move("verified"); Move("review"); Approve(); Move("mr"); Move("review");
    Check(Current() == reviewTitle, "Repair did not return through MR review.");
    Move("integrate"); Check(Current() == testTitle, "Repair reused old repeat-test pass.");
    var report = "# Post-review tests\nsource=final; Playwright: rerun PASS; local API tests: rerun PASS; plan=unchanged approved revision; commands/environment captured";
    Move("verified", artifacts: [new("PostReviewTestResults.md", report) { DocumentType = ArtifactDocumentType.Supporting }]);
    Check(Current() == integrationTitle, "Successful repeat tests did not reach integration."); await RoundTrip();
    Move(null, false, "MR is approved but not merged yet");
    Run().SubmitStageAction(Run().CurrentStageExecutionId!.Value, Run().PendingInteractionId!.Value, "recheck", new Dictionary<string, string>(), Run().LatestMarkdownArtifactIds());
    Check(Current() == integrationTitle && Run().LastUserAction?.IsApproval == false, "Recheck approved/advanced.");
    Move("retest", false); Check(Current() == testTitle, "Changed source/environment bypassed retest.");
    Reject("verified"); Move("verified"); Move("finish");
    Check(Current() == "Разбор замечаний и работа над ошибками", "Integration did not reach final analysis.");
    await RoundTrip(); Check(Run().Artifacts.Any(item => item.Name == "PostReviewTestResults.md" && item.Content == report), "Repeat-test report lost.");
    await app.StopAsync();
    Console.WriteLine("PASS: comment fix/commit/reply -> review/approvals -> repeat tests -> integration; blockers wait in same execution; failed success rejected; new review returns; API defect approval/repair/full-review/retest cycle; integration recheck/retest; SQLite evidence, HTTP versioning/conflicts/idempotence, stable profiles/custom fetch policies and historical snapshot. GitLab/LLM/Playwright/business API tests not exercised.");
}
finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }

void VerifyRoutes(ProcessDefinition definition)
{
    var stages = definition.Blocks.SelectMany(block => block.Stages).ToArray();
    var review = stages.Single(stage => stage.Title == reviewTitle); var test = stages.Single(stage => stage.Title == testTitle);
    var integration = stages.Single(stage => stage.Title == integrationTitle);
    Check(review.Workflow!.Transitions.Single(route => route.Id == "integrate") is { RequiresCompletion: true } toTests && toTests.TargetStageId == test.Id,
        "Review does not require repeat tests.");
    Check(review.Workflow.Transitions.All(route => route.TargetStageId != integration.Id), "Review bypasses repeat tests.");
    Check(test.Workflow!.Transitions.Single(route => route.Id == "verified") is { RequiresCompletion: true } toIntegration && toIntegration.TargetStageId == integration.Id,
        "Repeat-test success does not gate integration.");
    foreach (var layer in new[] { "Domain", "Application", "Infrastructure", "API", "UI" })
    {
        var target = stages.Single(stage => stage.Title == "Согласование результата и следующего шага: " + layer);
        Check(test.Workflow.Transitions.Single(route => route.Id == "fix-" + layer.ToLowerInvariant()) is { RequiresCompletion: false } repair && repair.TargetStageId == target.Id,
            "Regression bypasses repair agreement: " + layer);
    }
    Check(integration.Workflow!.Transitions.Single(route => route.Id == "retest").TargetStageId == test.Id, "Missing stale-report retest path.");
}

void VerifyPreserved(ProcessDefinition before, ProcessDefinition after)
{
    Check(before with { Blocks = after.Blocks } == after, "Global settings changed.");
    foreach (var old in before.Blocks.SelectMany(block => block.Stages))
    {
        var current = after.Blocks.SelectMany(block => block.Stages).Single(stage => stage.Id == old.Id);
        if (old.Title is not (reviewTitle or integrationTitle))
            Check(JsonSerializer.Serialize(old) == JsonSerializer.Serialize(current), "Unrelated stage changed: " + old.Title);
        else
        {
            Check(JsonSerializer.Serialize(old with { Instructions = current.Instructions, CompletionCriteria = current.CompletionCriteria, Workflow = current.Workflow }) == JsonSerializer.Serialize(current),
                "Stage identity/profile changed: " + old.Title);
            Check(old.Workflow!.Fields.SequenceEqual(current.Workflow!.Fields) && old.Workflow.Actions.SequenceEqual(current.Workflow.Actions)
                && old.Workflow.RequiresApproval == current.Workflow.RequiresApproval, "Actions/fields changed.");
            var changedRoute = old.Title == reviewTitle ? "integrate" : "retest";
            Check(JsonSerializer.Serialize(old.Workflow.Transitions.Where(route => route.Id != changedRoute)) ==
                JsonSerializer.Serialize(current.Workflow.Transitions.Where(route => route.Id != changedRoute)), "Unrelated route changed.");
            Check(current.Instructions == (old.Title == reviewTitle
                ? old.Instructions.Contains(reviewMarker, StringComparison.Ordinal) ? old.Instructions : old.Instructions.Replace(oldReviewPolicy, reviewPolicy, StringComparison.Ordinal)
                : Append(old.Instructions, integrationPolicy)), "Custom instructions lost.");
        }
    }
}
static string Append(string original, string suffix) => original.EndsWith(suffix, StringComparison.Ordinal) ? original : original + suffix;
static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
