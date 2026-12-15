using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using TodoGraph.Api.Applications;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.OpenCode;
using TodoGraph.Api.StageAutomation;
using TodoGraph.Api.ToolWork;
using TodoGraph.Api.Materials;
using TodoGraph.Api.TaskAnalysis;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;
using Definition = TodoGraph.Domain.Processes.Process;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use scripts/invoke-verify.ps1.");
var root = Path.GetFullPath(Path.Combine("artifacts", "stage-automation", Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(root);
var wire = DispatchProxy.Create<IOpenCodeSessionClient, FixtureSessions>();
var fake = (FixtureSessions)(object)wire;
var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders().AddSimpleConsole().SetMinimumLevel(LogLevel.Error);
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "test.db"));
builder.Services.AddScoped<StageAutomationStore>().AddSingleton<StageAutomationRunner>();
await using var app = builder.Build(); app.MapStageAutomationEndpoints();
var scopes = app.Services.GetRequiredService<IServiceScopeFactory>();
using var budget = new CancellationTokenSource(TimeSpan.FromMinutes(8)); var token = budget.Token;
await using (var scope = app.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    await db.Database.MigrateAsync(token);
    Check(!db.Database.HasPendingModelChanges(), "Migration snapshot matches the runtime model");
}
var worker = new OpenCodeProcessRunWorker(scopes, wire, new(), app.Services.GetRequiredService<ILogger<OpenCodeProcessRunWorker>>());
app.MapGet("/api/projects", async (IProjectRepository repo) => (await repo.ListAsync(token)).Select(ProjectDto.From));
app.MapGet("/api/processes", async (IProcessRepository repo) => (await repo.ListAsync(token)).Select(ProcessDto.From));
app.MapGet("/api/projects/{projectId:guid}/application-handles", () => Array.Empty<object>());
app.MapGet("/api/projects/{projectId:guid}/tasks/{taskId:guid}", async (Guid projectId, Guid taskId, IProjectRepository repo) =>
    ProjectTaskDto.From(projectId, (await repo.GetByIdAsync(projectId, token))!.Tasks.Single(item => item.Id == taskId)));
app.MapGet("/api/projects/{projectId:guid}/tasks/{taskId:guid}/process-run", async (Guid projectId, Guid taskId, IProjectRepository projects, IProcessRunRepository runs) =>
    ProcessRunDto.From(taskId, (await projects.GetByIdAsync(projectId, token))!.Tasks.Single(item => item.Id == taskId), (await runs.GetForProjectTaskAsync(taskId, token))!));
app.MapGet("/api/projects/{projectId:guid}/tasks/{taskId:guid}/process-run/history", () => Array.Empty<object>());
app.MapPost("/fixture/run/{projectId:guid}", async (Guid projectId) =>
{
    await using var scope = app.Services.CreateAsyncScope();
    var project = (await scope.ServiceProvider.GetRequiredService<IProjectRepository>().GetByIdAsync(projectId, token))!;
    if (!project.FullPath.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return Results.Forbid();
    var view = await scope.ServiceProvider.GetRequiredService<StageAutomationStore>().ReadAsync(projectId, token);
    var definition = (await scope.ServiceProvider.GetRequiredService<IProcessRepository>().GetByIdAsync(view.Definition.Bindings[0].ProcessId, token))!;
    var task = project.CreateTask("Проверка скриптов через редактор", []);
    await scope.ServiceProvider.GetRequiredService<IProjectRepository>().SaveChangesAsync(token);
    task.StartProcess(definition); await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, task.CurrentProcessRun!, token);
    var f = new Fixture(projectId, task.Id, definition.Id, definition.Blocks[0].Stages[0].Id, task.CurrentProcessRun!.CurrentStageExecutionId!.Value, project.FullPath);
    await Work(f);
    return Results.Ok(new { taskId = task.Id, status = (await Read(f)).Status.ToString() });
});
app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(Path.GetFullPath("src/TodoGraph.Api/wwwroot")) });
app.MapFallback((HttpContext context) => context.Request.Path.StartsWithSegments("/api") ? Results.NotFound() : Results.File(Path.GetFullPath("src/TodoGraph.Api/wwwroot/index.html"), "text/html"));
await app.StartAsync(token);
using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(30) };
var runner = app.Services.GetRequiredService<StageAutomationRunner>();

var normal = await Seed("Обычный проект");
await Configure(normal, "Before", Event("before"), "After", Event("after"));
await Work(normal);
Check((await Read(normal)).Status == ProcessRunStatus.Completed && Events(normal).SequenceEqual(["before", "agent", "after"]), "Real legacy worker executes Before → agent → After before completing");
Check(fake.LastPrompt.Contains("host-owned automation") && fake.LastPrompt.Contains($"/api/projects/{normal.Project}/tasks/{normal.Task}/stage-automation"),
    "The actual initial agent prompt contains lifecycle restrictions and its exact diagnostics URL");
Check(fake.LastPrompt.Contains("status.panel") && fake.LastPrompt.Contains($"/api/projects/{normal.Project}/tasks/{normal.Task}/application/launch-preset") &&
    fake.LastPrompt.Contains("must not write /application-panel"), "Actual initial agent prompt offers exact preset start contract before use without granting editor access");
Check(fake.LastPrompt.Contains($"/api/projects/{normal.Project}/tasks/{normal.Task}/application/check-readiness") && fake.LastPrompt.Contains("expectedInstanceId") &&
    fake.LastPrompt.Contains("Passed means ONLY"), "Actual initial agent prompt describes scoped HTTP readiness and its evidence limits before use");
Check(fake.LastPrompt.Contains("Pending starts also reserve") && fake.LastPrompt.Contains("text reply is not permission") &&
    fake.LastPrompt.Contains("do not clear the journal") && fake.LastPrompt.Contains("PUT /application-launch-provider") && fake.LastPrompt.Contains("Do not answer human setup requests"), "Actual initial prompt receives provider pending/unknown/AInbox/selector no-bypass rules before use");
CheckIndependentGuide(fake.LastPrompt, normal.Project);
await Work(normal);
Check(Events(normal).Length == 3, "Completed execution is not replayed by another scheduler entry");

var waiting = await Seed("Ожидание ответа");
await Configure(waiting, "Before", Event("before"), "After", Event("after"));
fake.Ask = true; await Work(waiting);
Check((await Read(waiting)).Status == ProcessRunStatus.WaitingForUser && Events(waiting).SequenceEqual(["before", "agent"]), "Human wait does not execute After");
await using (var scope = app.Services.CreateAsyncScope())
{
    var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
    var task = (await projects.GetByIdAsync(waiting.Project, token))!.Tasks.Single(item => item.Id == waiting.Task);
    var run = await Read(waiting); task.RestoreProcessRun(run); task.SubmitProcessUserResponse("Continue fixture");
    await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, run, token);
}
await Configure(waiting, "Before", Event("new-before"), "After", Event("new-after"));
fake.Ask = false; await Work(waiting);
Check(Events(waiting).SequenceEqual(["before", "agent", "agent", "after"]), "Continuation does not rerun Before and retains the pinned old After after a configuration edit");
Check(fake.LastPrompt.Contains("host-owned automation"), "The actual continuation prompt retains host-script restrictions before work");
Check(fake.LastPrompt.Contains("expectedRevision") && fake.LastPrompt.Contains("application/launch-preset"), "Actual continuation retains named preset version fences before work");
Check(fake.LastPrompt.Contains("application/check-readiness") && fake.LastPrompt.Contains("Unconfirmed/Failed/TimedOut/Superseded"), "Actual continuation retains HTTP scope and non-success semantics");
Check(fake.LastPrompt.Contains("Pending starts also reserve") && fake.LastPrompt.Contains("AInbox delivery is unconfirmed") &&
    fake.LastPrompt.Contains("does not prove unknown external effects stopped") && fake.LastPrompt.Contains("PUT /application-launch-provider") && fake.LastPrompt.Contains("Do not answer human setup requests"), "Actual continuation retains provider unknown/cleanup/delivery/selector restrictions");
CheckIndependentGuide(fake.LastPrompt, waiting.Project);

var late = await Seed("Восстановление готового результата");
await Configure(late, "Before", Event("before"), "After", Event("after"));
await runner.EnsureAsync(late.Project, late.Task, await Read(late), "Before", token);
await using (var scope = app.Services.CreateAsyncScope())
{
    var run = await Read(late); run.SetOpenCodeChat(run.CurrentStageExecutionId!.Value, "ses_late", "http://127.0.0.1/fixture-chat");
    run.BlockCurrentStage(ProcessRun.OpenCodeStageConnectionUnavailableError);
    await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(late.Task, run, token);
}
fake.LateResult = true; await Work(late); fake.LateResult = false;
Check((await Read(late)).Status == ProcessRunStatus.Completed && Events(late).SequenceEqual(["before", "after"]),
    "Collecting a durable late result preserves Before and executes After without a new agent work turn");

var concurrent = await Seed("Конкурентный вход"); await Configure(concurrent, "Before", Event("single"));
await Task.WhenAll(runner.EnsureAsync(concurrent.Project, concurrent.Task, await Read(concurrent), "Before", token),
    runner.EnsureAsync(concurrent.Project, concurrent.Task, await Read(concurrent), "Before", token));
Check(Events(concurrent).SequenceEqual(["single"]), "Concurrent entries cannot launch the same script twice");

var beforeFailure = await Seed("Отказ до этапа");
await Configure(beforeFailure, "Before", "throw 'intentional-before-failure'"); await Work(beforeFailure);
Check((await Read(beforeFailure)).Status == ProcessRunStatus.Blocked && Events(beforeFailure).Length == 0, "Before failure blocks the original execution without calling the agent");
await Configure(beforeFailure, "Before", Event("fixed"));
await using (var scope = app.Services.CreateAsyncScope())
{
    var run = await Read(beforeFailure); run.RetryBlockedStage();
    await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(beforeFailure.Task, run, token);
}
await Work(beforeFailure);
Check((await Read(beforeFailure)).Status == ProcessRunStatus.Completed && Events(beforeFailure).SequenceEqual(["fixed", "agent"]),
    "An explicit retry creates a new execution using the corrected project configuration");
var afterFailure = await Seed("Отказ после этапа");
await Configure(afterFailure, "After", "throw 'intentional-after-failure'");
var originalId = (await Read(afterFailure)).CurrentStageExecutionId; await Work(afterFailure);
var blocked = await Read(afterFailure);
Check(blocked.Status == ProcessRunStatus.Blocked && blocked.CurrentStageExecutionId == originalId && Events(afterFailure).SequenceEqual(["agent"]), "After failure does not persist a successful transition or move the blocker to another stage");
var diagnostic = await http.GetStringAsync($"/api/projects/{afterFailure.Project}/tasks/{afterFailure.Task}/stage-automation", token);
Check(diagnostic.Contains("Failed") && diagnostic.Contains("intentional-after-failure"), "Task HTTP diagnostics preserve the actual PowerShell failure output");
await using (var scope = app.Services.CreateAsyncScope())
{
    var materials = await new TaskMaterialsReader(scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>()).ReadAsync(afterFailure.Project, afterFailure.Task, true, token);
    Check(materials!.Data["stageScripts"]!["attempts"]!.AsArray().Count == 1 && OpenCodeTaskAnalysisAgent.Contract.Contains("todograph.json.stageScripts"),
        "Actual forensic materials and analyst instructions include the host script outcome, not only agent chats");
}

var historical = await Seed("Уже начатый этап");
await using (var scope = app.Services.CreateAsyncScope())
{
    var run = await Read(historical); run.SetOpenCodeChat(run.CurrentStageExecutionId!.Value, "ses_historical", "http://127.0.0.1/fixture-chat");
    await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(historical.Task, run, token);
}
await Configure(historical, "Before", Event("unexpected-before"), "After", Event("unexpected-after"));
await Work(historical);
Check(Events(historical).SequenceEqual(["agent"]), "An already-dispatched historical execution does not acquire new commands retroactively");

var unknown = await Seed("Неизвестный исход");
await Configure(unknown, "Before", Event("must-not-run"));
await using (var scope = app.Services.CreateAsyncScope())
{
    await scope.ServiceProvider.GetRequiredService<StageAutomationStore>().CaptureAsync(unknown.Project, unknown.Task, await Read(unknown), token);
    await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageAutomationAttempts.Where(item => item.ExecutionId == unknown.Execution)
        .ExecuteUpdateAsync(update => update.SetProperty(item => item.State, "Running").SetProperty(item => item.Owner, "lost-owner"), token);
}
Check(!await runner.EnsureAsync(unknown.Project, unknown.Task, await Read(unknown), "Before", token) && Events(unknown).Length == 0 && (await Read(unknown)).Status == ProcessRunStatus.Blocked,
    "Reconstruction fences an unknown external outcome instead of replaying a script");

var timeout = await Seed("Таймаут"); await Configure(timeout, "Before", "Start-Sleep -Seconds 60", seconds: 1); await Work(timeout);
Check((await Read(timeout)).Status == ProcessRunStatus.Blocked && (await History(timeout)).Contains("TimedOut"), "Timeout is persisted and prevents stage work");
var cancelled = await Seed("Отмена"); await Configure(cancelled, "Before", Event("started") + "; Start-Sleep -Seconds 60");
using (var cancel = CancellationTokenSource.CreateLinkedTokenSource(token))
{
    cancel.CancelAfter(TimeSpan.FromSeconds(1));
    try { await runner.EnsureAsync(cancelled.Project, cancelled.Task, await Read(cancelled), "Before", cancel.Token); throw new Exception("Expected cancellation"); }
    catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
}
Check((await History(cancelled)).Contains("Cancelled"), "Cancellation stores a non-replayable outcome even with the request token cancelled");

var tool = await Seed("Инструментальный этап");
await Configure(tool, "Before", Event("before"), "After", Event("after"));
Check(await runner.EnsureAsync(tool.Project, tool.Task, await Read(tool), "Before", token), "Tool lifecycle preflight succeeds");
var turn = await ToolTurn(tool);
var tools = new ToolWorkTools(scopes, turn.Id, "Coordinator", turn.CoordinatorChatId!.Value);
var actionId = Guid.NewGuid(); await tools.CompleteAsync(actionId, true, "Fixture completed.", null, null, token);
await tools.CompleteAsync(actionId, true, "Fixture completed.", null, null, token);
Check((await Read(tool)).Status == ProcessRunStatus.Completed && Events(tool).SequenceEqual(["before", "after"]), "Tool completion executes After outside the SQLite transaction and reconciles a repeated request without rerunning it");

var guarded = await Seed("Настоящее согласование", approval: true);
await Configure(guarded, "After", Event("must-not-run")); await runner.EnsureAsync(guarded.Project, guarded.Task, await Read(guarded), "Before", token);
var guardedTurn = await ToolTurn(guarded);
try { await new ToolWorkTools(scopes, guardedTurn.Id, "Coordinator", guardedTurn.CoordinatorChatId!.Value).CompleteAsync(Guid.NewGuid(), true, "No approval", "finish", null, token); throw new Exception("Expected human gate denial"); }
catch (Exception error) when (error is InvalidOperationException or ArgumentException) { }
Check(Events(guarded).Length == 0 && (await Read(guarded)).Status == ProcessRunStatus.Running, "A rejected human gate cannot trigger After scripts");

var url = $"/api/projects/{normal.Project}/stage-automation";
var view = (await http.GetFromJsonAsync<StageAutomationView>(url, token))!;
using (var stale = await http.PutAsJsonAsync(url, new SaveStageAutomation(view.Revision - 1, view.Definition), token)) Check(stale.StatusCode == HttpStatusCode.Conflict, "Configuration CAS rejects stale editor writes");
using (var request = new HttpRequestMessage(HttpMethod.Put, url) { Content = JsonContent.Create(new SaveStageAutomation(view.Revision, view.Definition)) })
{
    request.Headers.Add("Origin", "https://untrusted.example"); using var response = await http.SendAsync(request, token); Check(response.StatusCode == HttpStatusCode.Forbidden, "Cross-origin activation of host scripts is rejected");
}
var foreign = await Seed("Другой проект");
Check((await http.GetFromJsonAsync<StageAutomationView>($"/api/projects/{foreign.Project}/stage-automation", token))!.Definition.Scripts.Length == 0,
    "Project settings do not leak into another project");
using (var response = await http.GetAsync($"/api/projects/{foreign.Project}/tasks/{normal.Task}/stage-automation", token)) Check(response.StatusCode == HttpStatusCode.NotFound, "Foreign task history is rejected");
Check(TaskApplicationAgentAccess.Instructions.Contains("host-owned automation") && ToolWorkDriver.CoordinatorContract.Contains("lifecycle scripts") &&
    ToolWorkClientMcp.Catalog("Coordinator").ToJsonString().Contains("host-owned After scripts") &&
    JsonSerializer.Serialize(await toolsStateForFresh()).Contains("hostScripts"), "Actual tool catalog and state expose host automation before use without granting shell capabilities");

var browser = Array.IndexOf(args, "--browser");
if (browser >= 0)
{
    var ui = await Seed("Проверка редактора с очень длинным русским названием проекта и сценария");
    var command = new System.Diagnostics.ProcessStartInfo("node") { UseShellExecute = false };
    foreach (var argument in new[] { "tests/StageAutomationSmoke/browser.cjs", app.Urls.Single(), ui.Project.ToString(), ui.Process.ToString(), ui.Stage.ToString(), root, args[browser + 1] }) command.ArgumentList.Add(argument);
    using var child = System.Diagnostics.Process.Start(command)!; await child.WaitForExitAsync(token); Check(child.ExitCode == 0, "Visible Google Chrome editor scenario passed");
}
Console.WriteLine("EVIDENCE: " + root);
await app.StopAsync(token);

async Task<object> toolsStateForFresh()
{
    var f = await Seed("Agent state"); var t = await ToolTurn(f);
    return await new ToolWorkTools(scopes, t.Id, "Coordinator", t.CoordinatorChatId!.Value).StateAsync(token);
}
async Task<Fixture> Seed(string title, bool approval = false)
{
    await using var scope = app.Services.CreateAsyncScope();
    var definition = Definition.Create(title, "Complete the fixture only."); definition.SetOpenCodeProfile("fixture/model", "Fixture only.", null);
    var stage = definition.Blocks[0].Stages[0];
    if (approval) definition.Blocks[0].ConfigureStageBehavior(stage.Id, "Human approval", new([new("finish", "Finish", null, true)], [], [new("approve", "Approve", true)], true));
    var directory = Path.Combine(root, Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
    var project = Project.Create(title, directory); var task = project.CreateTask("Fixture task", []);
    await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(definition, token);
    await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, token);
    task.StartProcess(definition); await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, task.CurrentProcessRun!, token);
    return new(project.Id, task.Id, definition.Id, stage.Id, task.CurrentProcessRun!.CurrentStageExecutionId!.Value, directory);
}
async Task Configure(Fixture f, string phase, string command, string? phase2 = null, string? command2 = null, int seconds = 10)
{
    var path = $"/api/projects/{f.Project}/stage-automation"; var view = (await http.GetFromJsonAsync<StageAutomationView>(path, token))!;
    var script = new StageScript(Guid.NewGuid(), "Скрипт " + phase, command, seconds);
    var scripts = new List<StageScript> { script }; var bindings = new List<StageScriptBinding> { new(script.Id, f.Process, f.Stage, phase) };
    if (phase2 is not null) { var second = new StageScript(Guid.NewGuid(), "Скрипт " + phase2, command2!, seconds); scripts.Add(second); bindings.Add(new(second.Id, f.Process, f.Stage, phase2)); }
    using var response = await http.PutAsJsonAsync(path, new SaveStageAutomation(view.Revision, new(scripts.ToArray(), bindings.ToArray())), token);
    if (!response.IsSuccessStatusCode) throw new Exception(await response.Content.ReadAsStringAsync(token));
    Check(true, "Editor API saves validated project script bindings");
}
async Task Work(Fixture f)
{
    var method = typeof(OpenCodeProcessRunWorker).GetMethod("ProcessTaskAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
    await (Task)method.Invoke(worker, [f.Project, f.Task, token])!;
}
async Task<ProcessRun> Read(Fixture f)
{
    await using var scope = app.Services.CreateAsyncScope(); return (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(f.Task, token))!;
}
async Task<ToolWorkTurnRecord> ToolTurn(Fixture f)
{
    await using var scope = app.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); var run = await Read(f);
    var project = (await scope.ServiceProvider.GetRequiredService<IProjectRepository>().GetByIdAsync(f.Project, token))!; var task = project.Tasks.Single(item => item.Id == f.Task);
    if (!await db.ToolWorkRuns.AnyAsync(item => item.RunId == run.Id, token)) db.ToolWorkRuns.Add(new() { RunId = run.Id, TaskId = task.Id, RequestId = Guid.NewGuid(), CoordinatorModel = "fixture/model", CreatedAt = DateTimeOffset.UtcNow });
    var row = new ToolWorkTurnRecord { Id = Guid.NewGuid(), RunId = run.Id, ExecutionId = run.CurrentStageExecutionId!.Value, ResumeSequence = run.CurrentStageResumeLogSequence ?? -1,
        SourceRevision = ToolWorkService.Revision(task, run), CoordinatorChatId = Guid.NewGuid(), ExecutorChatId = Guid.NewGuid() };
    db.ToolWorkTurns.Add(row); await db.SaveChangesAsync(token); return row;
}
Task<string> History(Fixture f) => http.GetStringAsync($"/api/projects/{f.Project}/tasks/{f.Task}/stage-automation", token);
string[] Events(Fixture f) => File.Exists(Path.Combine(f.Directory, "events.log")) ? File.ReadAllLines(Path.Combine(f.Directory, "events.log")) : [];
static string Event(string name) => $"Add-Content -LiteralPath (Join-Path $env:TODOGRAPH_STAGE_DIRECTORY 'events.log') -Value '{name}'; Write-Output '{name}'";
static void Check(bool value, string message) { if (!value) throw new Exception(message); Console.WriteLine("PASS: " + message); }
static void CheckIndependentGuide(string prompt, Guid projectId)
{
    foreach (var required in new[] { "profile.independentComponents=true", $"/api/projects/{projectId}/worktree/application", "/components/start", "/components/stop", "/components/operations/{operationId}", "persist a UUID operationId BEFORE", "404 does not prove non-execution", "Whole /stop is Stop-all", "Do not stop a pre-existing user instance", "/recovery/preview", "Never send agree on the human's behalf", "Complete closes only the old intent", "/components/actions/run", "/components/actions/{operationId}", "/components/actions/cancel", "expectedContract=the offered contract", "Action-specific recovery is not supported yet", "Metadata and an authorized Start are NOT authorization for another action", "decision=confirm-stopped", "Only after an explicit human confirmation", "not evidence that external effects were verified" })
        Check(prompt.Contains(required, StringComparison.Ordinal), "Actual task prompt independent-component rule before work: " + required);
}
sealed record Fixture(Guid Project, Guid Task, Guid Process, Guid Stage, Guid Execution, string Directory);
public class FixtureSessions : DispatchProxy
{
    public bool Ask;
    public bool LateResult;
    public string LastPrompt = "";
    protected override object? Invoke(MethodInfo? method, object?[]? args)
    {
        if (method!.Name == "CreateStageExecutionSessionAsync") return Task.FromResult(OpenCodeChatReference.Create("ses_fixture_" + Guid.NewGuid().ToString("N"), "http://127.0.0.1/fixture-chat"));
        if (method.Name is "PromptStageAsync" or "RequestStageResultAsync")
        {
            if (method.Name == "PromptStageAsync") LastPrompt = (string)args![6]!;
            File.AppendAllLines(Path.Combine((string)args![1]!, "events.log"), ["agent"]);
            return Task.FromResult(new ProcessStageResult(null, null, Ask ? "Continue fixture?" : null, "Fixture work done.", null));
        }
        if (method.Name == "TryReadCompletedStageResultAsync") return Task.FromResult<ProcessStageResult?>(LateResult ? new(null, null, null, "Saved result.", null) : null);
        if (method.ReturnType == typeof(Task<bool>)) return Task.FromResult(method.Name is "AddTaskLogContextAsync" or "AddUserCommentAsync");
        if (method.ReturnType == typeof(Task)) return Task.CompletedTask;
        throw new NotSupportedException(method.Name);
    }
}
