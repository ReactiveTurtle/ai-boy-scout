using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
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
    throw new InvalidOperationException("Use scripts/invoke-verify.ps1 with a unique SessionId.");
const string testTitle = "Тестирование UI: Playwright-сценарии";
const string apiTitle = "Реализация: API";
const string uiTitle = "Реализация: UI";
const string syncTitle = "Общая синхронизация базы после реализации";
const string compatibilityTitle = "Совместимость реализации с обновлённой базой";
const string planContent = "# UiTestPlan v1\n1. Открыть форму и сохранить корректные данные.\n2. Проверить ошибку API без потери введённых данных.";
if (args.Length != 0 && (args.Length != 2 || args[0] != "--catalog-snapshot"))
    throw new ArgumentException("Usage: [--catalog-snapshot path/to/catalog-before.json]. No live apply mode exists.");
ProcessDto? captured = args.Length == 0 ? null : JsonSerializer.Deserialize<ProcessDto>(File.ReadAllText(args[1]),
    new JsonSerializerOptions(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } })
    ?? throw new ArgumentException("Catalog snapshot is empty.");
// Default covers today's embedded graph. Snapshot preparation deliberately retains the reviewed historical policy.
var hasLocalGates = captured is null;
var reference = hasLocalGates ? ProcessDefinition.From(ProcessTemplateLoader.CreateEditable())
    : ProcessTextCodec.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "default-development-revision-15.md")));
var desired = captured is null ? reference : CatalogRoutingPreparation.Build(ProcessTextCodec.Read(captured.SourceText), reference);
// The template uses per-stage profiles; starting a standalone run also requires a base profile.
if (desired.Model is null) desired = desired with { Model = "test/model" };
desired.ValidateBudget();
var stages = desired.Blocks.SelectMany(block => block.Stages).ToArray();
var testStage = stages.Single(stage => stage.Title == testTitle);
var routes = testStage.Workflow!.Transitions;
var apiRoute = routes.Single(route => route.Id == "fix-api");
var uiRoute = routes.Single(route => route.Id == "fix-ui");
string ApprovalTitle(string layer) => "Согласование результата и следующего шага: " + layer;
var apiTargetTitle = hasLocalGates ? ApprovalTitle("API") : apiTitle;
var uiTargetTitle = hasLocalGates ? ApprovalTitle("UI") : uiTitle;
var uiImplementationId = stages.Single(stage => stage.Title == uiTitle).Id;
Check(testStage.Workflow.RequiresApproval == false, "UI plan agreement was unexpectedly replaced with generic stage approval.");
Check(apiRoute.RequiresCompletion == false &&
    apiRoute.TargetStageId == stages.Single(stage => stage.Title == apiTargetTitle).Id, "fix-api does not return to the owning API entry.");
Check(uiRoute.RequiresCompletion == false &&
    uiRoute.TargetStageId == stages.Single(stage => stage.Title == uiTargetTitle).Id, "fix-ui does not return to the owning UI entry.");
if (hasLocalGates)
{
    foreach (var layer in new[] { "API", "UI" })
        Check(stages.Single(stage => stage.Title == ApprovalTitle(layer)).Workflow?.RequiresApproval == true, "A current local approval gate is optional/missing.");
    var rejected = false;
    try { CatalogRoutingPreparation.Build(reference, reference); } catch (InvalidOperationException) { rejected = true; }
    Check(rejected, "Historical preparation accepted the current approval graph.");
}
Check(routes.Single(route => route.Id == "verified").RequiresCompletion == true, "Verified does not require success.");
// The previous catalog lacks only the new revision route; retain all IDs and custom settings.
var legacy = captured is not null ? ProcessTextCodec.Read(captured.SourceText) : desired with { Blocks = desired.Blocks.Select(block => block with { Stages = block.Stages.Select(stage =>
    stage.Id != testStage.Id ? stage : stage with { Workflow = new ProcessStageWorkflow(
        routes.Where(route => route.Id != "fix-api").ToArray(), stage.Workflow!.Fields, stage.Workflow.Actions, stage.Workflow.RequiresApproval) }).ToArray() }).ToArray() };
var root = Directory.CreateDirectory(Path.GetFullPath(Path.Combine("artifacts", "ui-verification-routing-" + Guid.NewGuid().ToString("N")))).FullName;
try
{
    var builder = WebApplication.CreateBuilder();
    builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
    builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "routing.db"));
    await using var app = builder.Build(); app.MapProcessEndpoints();
    var process = Definition.Create("Existing catalog", "Initial"); process.ApplyDefinition(legacy);
    var historyProject = Project.Create("Historical run", root);
    var historical = historyProject.CreateTask("Keep original snapshot", []); historical.StartProcess(process);
    var originalSnapshot = JsonSerializer.Serialize(historical.CurrentProcessRun!.Snapshot);
    await using (var scope = app.Services.CreateAsyncScope())
    {
        await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(process, default);
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(historyProject, default);
        await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(historical.Id, historical.CurrentProcessRun, default);
    }
    await app.StartAsync();
    using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
    var before = (await client.GetFromJsonAsync<ProcessDto>($"/api/processes/{process.Id}"))!;
    var source = ProcessTextCodec.Write(desired);
    using (var update = await client.PutAsJsonAsync($"/api/processes/{process.Id}/source", new
        { expectedRevision = before.DefinitionRevision, sourceText = source, summary = "Route API defects back to API" }))
        Check(update.IsSuccessStatusCode, await update.Content.ReadAsStringAsync());
    var saved = (await client.GetFromJsonAsync<ProcessDto>($"/api/processes/{process.Id}"))!;
    Check(saved.DefinitionRevision == before.DefinitionRevision + 1 && saved.SourceText == source, "Catalog route did not persist as one version.");
    using (var stale = await client.PutAsJsonAsync($"/api/processes/{process.Id}/source", new
        { expectedRevision = before.DefinitionRevision, sourceText = before.SourceText, summary = "Stale overwrite" }))
        Check(stale.StatusCode == HttpStatusCode.Conflict, "A stale catalog write was accepted.");
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var repository = scope.ServiceProvider.GetRequiredService<IProcessRepository>();
        process = (await repository.GetByIdAsync(process.Id, default))!;
        Check(ProcessTextCodec.Write(ProcessDefinition.From(process)) == source, "Reopened SQLite definition differs from HTTP source.");
        Check((await repository.ListVersionsAsync(process.Id, default)).Count == 2, "Expected exactly two catalog versions.");
        var previous = (await repository.GetVersionAsync(process.Id, before.DefinitionRevision, default))!;
        Check(previous.SourceText == before.SourceText, "Previous catalog version was overwritten.");
        var restored = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(historical.Id, default))!;
        Check(JsonSerializer.Serialize(restored.Snapshot) == originalSnapshot, "Updating the catalog mutated an existing run.");
    }
    var persisted = ProcessDefinition.From(process);
    CatalogRoutingPreparation.VerifyPreserved(legacy, persisted);
    if (captured is not null)
    {
        Check(ProcessTextCodec.Write(CatalogRoutingPreparation.Build(persisted, reference)) == source, "Preparation is not idempotent.");
        void RejectPreparation(ProcessDefinition altered)
        {
            var rejected = false;
            try { CatalogRoutingPreparation.Build(altered, reference); } catch (InvalidOperationException) { rejected = true; }
            Check(rejected, "Preparation silently overwrote a custom policy or conflicting route.");
        }
        RejectPreparation(legacy with { Blocks = legacy.Blocks.Select(block => block with { Stages = block.Stages.Select(stage =>
            stage.Title == apiTitle ? stage with { Instructions = stage.Instructions + " Custom unreviewed policy." } : stage).ToArray() }).ToArray() });
        RejectPreparation(persisted with { Blocks = persisted.Blocks.Select(block => block with { Stages = block.Stages.Select(stage =>
            stage.Title != testTitle ? stage : stage with { Workflow = new ProcessStageWorkflow(stage.Workflow!.Transitions.Select(route =>
                route.Id == "fix-api" ? route with { TargetStageId = uiRoute.TargetStageId } : route).ToArray(), stage.Workflow.Fields, stage.Workflow.Actions, stage.Workflow.RequiresApproval) }).ToArray() }).ToArray() });
        Console.WriteLine("PASS: preparation is idempotent; unreviewed custom instructions and conflicting API route rejected; all global policies and existing routes preserved.");
    }
    Console.WriteLine("PASS: versioned HTTP/SQLite update, stale-write guard, stable IDs/profiles/settings and unchanged historical run snapshot.");

    var project = Project.Create("Routing scenarios", root);
    var task = project.CreateTask("API defect during UI testing", []); task.StartProcess(process);
    ProcessRun Run() => task.CurrentProcessRun!;
    string Current() => Run().CurrentStageSnapshot!.Title!;
    void Move(string? route = null, bool passed = true, string? prompt = null, string conclusion = "Scripted scenario evidence", IReadOnlyList<ProcessArtifactResult>? documents = null) =>
        task.CompleteCurrentProcessStage(new(null, null, prompt, conclusion, null)
            { Decision = new(passed, conclusion, route), Artifacts = documents ?? [] });
    void Reject(Action action)
    {
        var state = JsonSerializer.Serialize(new { Run().CurrentStageExecutionId, Run().Status, Run().TaskLog, Artifacts = Run().Artifacts.Select(item => item.Id) });
        var rejected = false;
        try { action(); } catch (ArgumentException) { rejected = true; }
        Check(rejected, "Invalid decision accepted at " + Current());
        Check(state == JsonSerializer.Serialize(new { Run().CurrentStageExecutionId, Run().Status, Run().TaskLog, Artifacts = Run().Artifacts.Select(item => item.Id) }),
            "Rejected result mutated stage state.");
    }
    await using (var scope = app.Services.CreateAsyncScope())
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
    async Task RoundTrip()
    {
        var expected = JsonSerializer.Serialize(new { Run().Snapshot, Run().Status, Run().CurrentStageExecutionId, Run().PendingInteractionId,
            Run().CurrentUserPrompt, Run().PendingUserResponse, Run().TaskLog, Run().StageExecutions, Run().LastUserAction,
            Artifacts = Run().Artifacts.Select(item => new { item.Id, item.Name, item.Content, item.SourceArtifactId }) });
        await using (var scope = app.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, Run(), default);
        await using (var scope = app.Services.CreateAsyncScope())
            task.RestoreProcessRun((await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(task.Id, default))!);
        Check(expected == JsonSerializer.Serialize(new { Run().Snapshot, Run().Status, Run().CurrentStageExecutionId, Run().PendingInteractionId,
            Run().CurrentUserPrompt, Run().PendingUserResponse, Run().TaskLog, Run().StageExecutions, Run().LastUserAction,
            Artifacts = Run().Artifacts.Select(item => new { item.Id, item.Name, item.Content, item.SourceArtifactId }) }), "SQLite round-trip lost run evidence/state.");
    }

    void Approve(string actionId)
    {
        Move(passed: false, prompt: "Approve the current evidence and this specific next step");
        Run().SubmitStageAction(Run().CurrentStageExecutionId!.Value, Run().PendingInteractionId!.Value, actionId,
            new Dictionary<string, string>(), Run().LatestMarkdownArtifactIds());
    }
    async Task CompleteLayer(string layer, string next, string conclusion)
    {
        Check(Current() == "Реализация: " + layer, "Wrong implementation layer.");
        Move(hasLocalGates ? "review" : null, conclusion: conclusion);
        if (hasLocalGates)
        {
            Check(Current() == ApprovalTitle(layer), "Layer result bypassed its local approval.");
            Reject(() => Move("commit"));
            Approve("approve-" + next); await RoundTrip();
            Move("commit");
        }
        Check(Current() == "Локальный коммит после " + layer, "Layer repair bypassed its commit.");
        Move(hasLocalGates || layer != "UI" ? next : null);
    }
    async Task BeginRepair(string layer)
    {
        if (hasLocalGates)
        {
            Check(Current() == ApprovalTitle(layer), "Defect bypassed local repair approval.");
            // The general UI-plan agreement must not authorize a new technical repair.
            Reject(() => Move("implement"));
            Approve("approve-implement"); await RoundTrip();
            Move("implement");
        }
        Check(Current() == "Реализация: " + layer, "Repair did not enter its owning implementation layer.");
    }

    // Select the UI-only planned path, avoiding unrelated layers and their local loops.
    var worktreeTitle = hasLocalGates ? "Готовность worktree к реализации" : "Создание worktree после согласования";
    for (var step = 0; Current() != worktreeTitle && step < stages.Length; step++)
    {
        var workflow = Run().CurrentStageSnapshot!.Workflow;
        if (workflow?.RequiresApproval == true) Approve("approve");
        Move(workflow?.Transitions.First(route => route.RequiresCompletion == true).Id);
    }
    Check(Current() == worktreeTitle, "Full template did not reach its worktree router.");
    Move("ui"); await CompleteLayer("UI", "sync", "Initial UI implementation is verified in this scripted scenario");
    Check(Current() == syncTitle, "Initial UI bypassed the shared checkpoint.");
    Move("compatibility"); Move("ui-tests");
    Check(Current() == testTitle, "Full template did not reach UI testing.");

    Move(passed: false, prompt: "Согласуете этот список UI-тестов для запуска?", documents:
        [new ProcessArtifactResult("UiTestPlan.md", planContent) { DocumentType = ArtifactDocumentType.Supporting }]);
    var planId = Run().Artifacts.Single(item => item.Name == "UiTestPlan.md").Id;
    var agreement = $"Согласую UiTestPlan.md, редакция {planId:D}, тесты 1–2 без изменений.";
    task.SubmitProcessUserResponse(agreement); Run().EnsurePendingUserCommentLogged();
    void CheckPlan()
    {
        var plan = Run().Artifacts.Single(item => item.Name == "UiTestPlan.md");
        Check(plan.Id == planId && plan.Content == planContent && Run().LatestMarkdownArtifactIds().Contains(planId), "Approved plan was replaced or lost.");
        Check(Run().TaskLog.Count(entry => entry.Kind == ProcessRunLogEntryKind.UserComment && entry.Text == agreement) == 1,
            "Exact original plan agreement was lost or duplicated.");
    }
    await RoundTrip(); CheckPlan();
    var testExecution = Run().CurrentStageExecutionId;
    Reject(() => Move("fix-api", passed: true));
    Reject(() => Move("fix-ui", passed: true));
    Reject(() => Move("verified", passed: false));
    Reject(() => Move(passed: false));
    Reject(() => Move("fix-api", passed: false, prompt: "Need access"));
    Move(passed: false, prompt: "Нужна конфигурация доступа к тестовому окружению; тесты не запускались.");
    await RoundTrip(); CheckPlan();
    Check(Run().Status == ProcessRunStatus.WaitingForUser && Run().CurrentStageExecutionId == testExecution, "Environment blocker left the current execution.");
    task.SubmitProcessUserResponse("Конфигурация восстановлена; продолжить тот же согласованный план.");
    Run().EnsurePendingUserCommentLogged(); await RoundTrip(); CheckPlan();
    Check(Run().Status == ProcessRunStatus.Running && Run().CurrentStageExecutionId == testExecution, "Environment recovery restarted the stage.");
    Console.WriteLine("PASS: environment blocker waits/resumes in the same execution; exact plan and human agreement survive SQLite; invalid revision/success combinations rejected.");

    var uiVisits = Run().StageExecutions.Count(item => item.StageId == uiImplementationId);
    var repairStart = Run().StageExecutions.Count;
    const string defect = "API-001 | owner=API | startup DI validator requires bool requireBaseRates; expected=start, actual=DI failure; tests 1–2 not run; return=ui-test";
    Move("fix-api", passed: false, conclusion: defect, documents:
        [new ProcessArtifactResult("UiTestResults.md", "# Blocked\n" + defect) { DocumentType = ArtifactDocumentType.Supporting }]);
    Check(Current() == apiTargetTitle, "API defect was routed to UI instead of its API entry.");
    await RoundTrip(); CheckPlan();
    Check(Run().Artifacts.Single(item => item.Name == "UiTestResults.md").Content.Contains(defect, StringComparison.Ordinal), "Defect evidence lost.");
    await BeginRepair("API"); CheckPlan();
    await CompleteLayer("API", "sync", "API-001 scripted repair evidence: actual API startup repro checked");
    Check(Current() == syncTitle, "API-only repair reimplemented unchanged UI.");
    Move("compatibility"); Check(Current() == compatibilityTitle, "API-only repair bypassed compatibility.");
    Move("ui-tests"); Check(Current() == testTitle, "API repair did not return to UI testing.");
    await RoundTrip(); CheckPlan();
    Check(Run().StageExecutions.Count(item => item.StageId == uiImplementationId) == uiVisits, "API-only repair visited UI implementation again.");
    var names = stages.ToDictionary(stage => stage.Id, stage => stage.Title);
    string[] repairPath = hasLocalGates
        ? [ApprovalTitle("API"), apiTitle, ApprovalTitle("API"), "Локальный коммит после API", syncTitle, compatibilityTitle, testTitle]
        : [apiTitle, "Локальный коммит после API", syncTitle, compatibilityTitle, testTitle];
    Check(Run().StageExecutions.Skip(repairStart).Select(item => names[item.StageId]).SequenceEqual(repairPath), "Unexpected API-only repair path.");
    Console.WriteLine("PASS: actual API-only repair path, including required current approval gates; no unchanged UI visit; plan, typed approvals and defect survive SQLite.");

    Move("fix-ui", passed: false, conclusion: "UI-001 | owner=UI | client assertion failed | return=ui-test");
    Check(Current() == uiTargetTitle, "UI defect did not return to its owning entry.");
    await BeginRepair("UI");
    await CompleteLayer("UI", "sync", "UI-001 scripted client repair is verified");
    Check(Current() == syncTitle, "UI repair bypassed shared checkpoint.");
    Move("compatibility"); Move("ui-tests");
    await RoundTrip(); CheckPlan();
    Move("verified", conclusion: "Scripted tests 1–2 passed on repaired API/UI using the unchanged approved plan");
    Check(Current() == "Проверка результата по сценариям", "Successful UI tests did not reach final verification.");
    await RoundTrip(); CheckPlan();
    await app.StopAsync();
    Console.WriteLine("PASS: fix-ui returns to UI, commit/checkpoint/compatibility and repeated testing; verified reaches final verification. Decisions are scripted: no live LLM classification, API repair, browser or deployment claimed.");
    Console.WriteLine(hasLocalGates ? "PASS mode: current embedded template; repair/result gates cannot be bypassed by the general UI plan agreement."
        : "PASS mode: explicit historical snapshot preparation with the frozen revision-15 policy; not a migration to the current graph.");
    if (captured is not null)
        Console.WriteLine("Prepared artifacts (no live writes): " + CatalogRoutingPreparation.WriteArtifacts(args[1], captured, desired));
}
finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }

static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
