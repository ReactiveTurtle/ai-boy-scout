using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")))
    throw new InvalidOperationException("Run through scripts/invoke-verify.ps1 with a unique SessionId.");
const string apiTitle = "Реализация: API";
const string uiTitle = "Реализация: UI";
const string acceptApiTitle = "Согласование результата и следующего шага: API";
var process = ProcessTemplateLoader.CreateEditable();
if (process.OpenCodeModel is null) process.SetOpenCodeProfile("test/model", process.OpenCodePrompt!, null);
var definition = ProcessDefinition.From(process);
definition.ValidateBudget();
var stages = definition.Blocks.SelectMany(block => block.Stages).ToArray();
var api = stages.Single(stage => stage.Title == apiTitle);
var ui = stages.Single(stage => stage.Title == uiTitle);
var uiTest = stages.Single(stage => stage.Title == "Тестирование UI: Playwright-сценарии");
foreach (var phrase in new[] { "ApiHostReadiness.md", "TestServer/WebApplicationFactory", "Running/Owned/TCP", "fingerprint", "версию профиля",
    "без секретов", "HTTP метод/URL/ожидание/факт", "без нового build/start", "конфигурации/профиля", "coordinate с passed:false", "transitionId:null",
    "Чистый коммит с новым HEAD", "Не считай совпадение одного HEAD достаточным при dirty diff" })
    Check(api.Instructions.Contains(phrase, StringComparison.Ordinal), "API policy lacks: " + phrase);
foreach (var phrase in new[] { "В начале, до зависимой UI-работы", "при пропущенной API-реализации", "ApiHostReadiness.md",
    "не пересобирай/не перезапускай", "безопасной передаче", "неприменимость" })
    Check(ui.Instructions.Contains(phrase, StringComparison.Ordinal), "UI policy lacks: " + phrase);
foreach (var phrase in new[] { "до браузерного прогона", "ApiHostReadiness.md", "после rebase/fix/ожидания", "без повторного build/start", "UiTestPlan.md", "startup-блокер" })
    Check(uiTest.CompletionCriteria!.Contains(phrase, StringComparison.Ordinal), "UI-test criterion lacks: " + phrase);
Check(api.CompletionCriteria!.Contains("настоящего API-host") && api.CompletionCriteria.Contains("DI"), "Actual host readiness is not an API completion criterion.");
Check(stages.All(stage => !stage.Title.Contains("Готовность API-host", StringComparison.Ordinal)), "An unnecessary new chat-stage was introduced.");
Check(ProcessTextCodec.Write(ProcessTextCodec.Read(ProcessTextCodec.Write(definition))) == ProcessTextCodec.Write(definition), "Policy does not round-trip through the editable source format.");
Console.WriteLine("PASS: bundled API/UI policies require actual host/HTTP evidence, safe launch, applicability and input-based reuse; existing graph and instruction budget remain valid.");

var root = Directory.CreateDirectory(Path.GetFullPath(Path.Combine("artifacts", "api-host-readiness-" + Guid.NewGuid().ToString("N")))).FullName;
try
{
    await using var services = new ServiceCollection().AddLogging().AddTodoGraphInfrastructure(Path.Combine(root, "test.db")).BuildServiceProvider();
    var project = Project.Create("Host readiness policy", root);
    var task = project.CreateTask("Do not pass a broken DI host to dependent UI", []); task.StartProcess(process);
    ProcessRun Run() => task.CurrentProcessRun!;
    string Current() => Run().CurrentStageSnapshot!.Title!;
    void Move(string? route = null, bool passed = true, string? prompt = null, IReadOnlyList<ProcessArtifactResult>? documents = null,
        string conclusion = "Scripted fixture decision, not a real ServiceManagement host result") =>
        task.CompleteCurrentProcessStage(new(null, null, prompt, conclusion, null) { Decision = new(passed, conclusion, route), Artifacts = documents ?? [] });
    void Reject(Action action)
    {
        var logCount = Run().TaskLog.Count; var execution = Run().CurrentStageExecutionId;
        var rejected = false; try { action(); } catch (ArgumentException) { rejected = true; }
        Check(rejected && Run().TaskLog.Count == logCount && Run().CurrentStageExecutionId == execution, "Invalid decision advanced or mutated the run.");
    }
    void Approve(string action)
    {
        Move(passed: false, prompt: "Confirm the recorded scope and next step");
        Run().SubmitStageAction(Run().CurrentStageExecutionId!.Value, Run().PendingInteractionId!.Value, action,
            new Dictionary<string, string>(), Run().LatestMarkdownArtifactIds());
    }
    for (var step = 0; Current() != "Готовность worktree к реализации" && step < stages.Length; step++)
    {
        var workflow = Run().CurrentStageSnapshot!.Workflow;
        if (workflow?.RequiresApproval == true) Approve(workflow.Actions.First(action => action.IsApproval).Id);
        Move(workflow?.Transitions.First(route => route.RequiresCompletion == true).Id);
    }
    Check(Current() == "Готовность worktree к реализации", "Failed to reach the existing worktree router.");
    Move("api"); Check(Current() == apiTitle, "Affected API was skipped.");
    await using (var scope = services.CreateAsyncScope())
    {
        await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.MigrateAsync();
        await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(process, default);
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
    }
    async Task RoundTrip()
    {
        var expected = JsonSerializer.Serialize(new { Run().Snapshot, Run().Status, Run().CurrentStageExecutionId, Run().PendingInteractionId,
            Run().CurrentUserPrompt, Run().PendingUserResponse, Run().TaskLog, Run().LastUserAction,
            Documents = Run().Artifacts.Select(item => new { item.Id, item.Name, item.Content, item.SourceArtifactId }) });
        await using (var write = services.CreateAsyncScope())
            await write.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, Run(), default);
        await using (var read = services.CreateAsyncScope())
            task.RestoreProcessRun((await read.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(task.Id, default))!);
        Check(expected == JsonSerializer.Serialize(new { Run().Snapshot, Run().Status, Run().CurrentStageExecutionId, Run().PendingInteractionId,
            Run().CurrentUserPrompt, Run().PendingUserResponse, Run().TaskLog, Run().LastUserAction,
            Documents = Run().Artifacts.Select(item => new { item.Id, item.Name, item.Content, item.SourceArtifactId }) }), "Readiness evidence/state changed in SQLite.");
    }

    var execution = Run().CurrentStageExecutionId;
    foreach (var blocker in new[] { "No launch permission", "Missing saved profile", "Missing service/configuration", "Port belongs to another worktree" })
    {
        Reject(() => Move("review", passed: false));
        Move(passed: false, prompt: blocker);
        await RoundTrip();
        Check(Run().Status == ProcessRunStatus.WaitingForUser && Run().CurrentStageExecutionId == execution, "Environment blocker advanced/restarted API.");
        task.SubmitProcessUserResponse("Resolve only the requested setup; keep the current task scope.");
        Run().EnsurePendingUserCommentLogged();
    }
    const string approvedPlan = "# UiTestPlan v1\n1. Agreed UI save scenario; do not expand it for host diagnostics.";
    const string startupFailure = "# ApiHostReadiness\nstatus: blocked\nowner: API\nworktree: fixture\nHEAD: abc123\nprofile: v1\nDI failed resolving bool requireBaseRates; no HTTP/browser test ran.";
    Move("coordinate", passed: false, documents: [
        new("ApiHostReadiness.md", startupFailure) { DocumentType = ArtifactDocumentType.Supporting },
        new("UiTestPlan.md", approvedPlan) { DocumentType = ArtifactDocumentType.Supporting },
    ]);
    Check(Current() == acceptApiTitle, "Startup defect bypassed API coordination.");
    var blockedId = Run().Artifacts.Single(item => item.Name == "ApiHostReadiness.md").Id;
    var planId = Run().Artifacts.Single(item => item.Name == "UiTestPlan.md").Id;
    Reject(() => Move("implement"));
    Approve("approve-implement"); await RoundTrip(); Move("implement");
    Check(Current() == apiTitle, "Approved startup repair did not return to API.");
    const string startupReady = "# ApiHostReadiness\nstatus: ready (scripted fixture)\nworktree: fixture\nHEAD: def456\ndirtyFingerprint: clean\nprofile: v1\nconfiguration: Development\nAPI/dependencies: def456\nPID/port: fixture-owned\nGET /startup-probe expected=200 actual=200, task identity matched.\nSecrets: none. Not a ServiceManagement runtime result.";
    Move("review", documents: [new("ApiHostReadiness.md", startupReady, blockedId) { DocumentType = ArtifactDocumentType.Supporting }]);
    Check(Current() == acceptApiTitle, "Readiness success bypassed local result approval.");
    Approve("approve-ui"); await RoundTrip(); Move("commit");
    Check(Current() == "Локальный коммит после API", "API readiness bypassed the approved layer commit.");
    Move("ui"); Check(Current() == uiTitle, "Approved API result did not reach dependent UI.");
    await RoundTrip();
    var current = Run().Artifacts.Single(item => item.SourceArtifactId == blockedId);
    Check(current.Content == startupReady && Run().LatestMarkdownArtifactIds().Contains(current.Id) && !Run().LatestMarkdownArtifactIds().Contains(blockedId),
        "Actual latest readiness edition is not available to UI.");
    Check(Run().Artifacts.Single(item => item.Id == planId).Content == approvedPlan, "Host check replaced the unchanged UI plan.");
    var count = Run().Artifacts.Count;
    Move(passed: false, prompt: "HEAD/profile changed after the check; request only the permitted affected host recheck.");
    await RoundTrip();
    Check(Run().Artifacts.Count == count && Run().CurrentStageId == ui.Id && Run().Status == ProcessRunStatus.WaitingForUser,
        "Readiness recheck rewrote documents, advanced UI or restarted the plan.");
    Console.WriteLine("PASS: API setup blockers wait in the same execution; startup defect coordinates before UI, typed approval precedes repair/commit, readiness revisions and unchanged plan survive SQLite and reach UI. Decisions are scripted; no semantic LLM enforcement claimed.");
}
finally { Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); Directory.Delete(root, true); }

static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
