using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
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

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use scripts/invoke-verify.ps1 with a unique SessionId.");
if (args.Contains("--native")) { await NativeCheck.RunAsync(args); return; }
var root = Path.GetFullPath(Path.Combine("artifacts", "tool-work", "checks-" + Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(root);
await using var services = new ServiceCollection().AddLogging(log => log.SetMinimumLevel(LogLevel.Error))
    .AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "test.db"))
    .AddScoped<ToolWorkService>().BuildServiceProvider();
var scopes = services.GetRequiredService<IServiceScopeFactory>();
using var budget = new CancellationTokenSource(TimeSpan.FromMinutes(2)); var token = budget.Token;
await using (var scope = services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    await db.Database.MigrateAsync(token);
    Check(!db.Database.HasPendingModelChanges(), "EF migration and runtime model agree");
}

var fixture = await NewTask(false);
var source = await PublishInitial(fixture.Task, "Current.md", "# Current binding\nchange: existing-task-change\nroot: verified-local\n" + new string('a', 17000));
var stale = await PublishInitial(fixture.Task, "OldHandoff.md", "Historical only: ask user to find the missing change. This blocker was resolved.");
long supplementId;
await using (var scope = services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    var run = await ReadRun(fixture.Task);
    var input = new TaskSupplementRecord { RequestId = Guid.NewGuid(), ProjectId = fixture.Project, TaskId = fixture.Task, RunId = run.Id,
        Text = "Accepted input, not a new approval.", Assignment = "Keep the result bounded.", Status = "Recorded", CreatedAt = DateTimeOffset.UtcNow };
    db.TaskSupplements.Add(input); await db.SaveChangesAsync(token); supplementId = input.Id;
}
var turn = await NewTurn(fixture.Task);
var coordinator = new ToolWorkTools(scopes, turn.Id, "Coordinator", turn.CoordinatorChatId!.Value);
var executor = new ToolWorkTools(scopes, turn.Id, "Executor", turn.ExecutorChatId!.Value);
var state = Json(await coordinator.StateAsync(token));
Check(!state.Contains("verified-local") && !state.Contains("Historical only"), "State contains assignment metadata/Stage instructions, not injected document bodies or history");
Check(!state.Contains("Accepted input") && Json(await coordinator.SupplementAsync(supplementId, token)).Contains("Keep the result bounded"),
    "Accepted supplement is discoverable and read explicitly by coordinator, not injected as another conversation");
Check(ToolWorkClientMcp.ToolNames("Coordinator").Contains("work_assign") && !ToolWorkClientMcp.ToolNames("Executor").Contains("stage_complete") &&
    !ToolWorkClientMcp.ToolNames("Coordinator").Contains("artifact_publish"), "Native catalogs separate coordinator and executor capabilities");
Check(ToolWorkClientMcp.Catalog("Executor").ToJsonString().Contains("Receipt of text") == false &&
    ToolWorkClientMcp.Catalog("Executor").ToJsonString().Contains("assigned inputs"), "Actual tool descriptions explain bounded inputs before use");
await Reject(() => new ToolWorkTools(scopes, turn.Id, "Executor", Guid.NewGuid()).StateAsync(token), "Foreign registered ChatId cannot obtain task state");
await Reject(() => coordinator.AssignAsync(Guid.NewGuid(), new("Bad binding", [Guid.NewGuid()], [new("Result.md", ArtifactDocumentType.Supporting, null)]), token), "Foreign/nonexistent input denied");
var assignId = Guid.NewGuid();
var assignment = new ToolWorkAssignment("Use Current.md only. Publish Result.md; do not repeat the historical missing-change question.", [source.Id], [new("Result.md", ArtifactDocumentType.Supporting, null)]);
await coordinator.AssignAsync(assignId, assignment, token);
await coordinator.AssignAsync(assignId, assignment, token);
await Reject(() => executor.SupplementAsync(supplementId, token), "Executor cannot fetch unassigned supplemental context");
var materials = Json(await executor.MaterialsAsync(0, token));
Check(materials.Contains(source.Id.ToString()) && !materials.Contains(stale.Id.ToString()) && !materials.Contains("OldHandoff"), "Executor sees ONLY coordinator-assigned editions");
await Reject(() => executor.ReadAsync(stale.Id, 0, 100, token), "Unassigned historical handoff cannot be read");
await Reject(() => coordinator.PublishAsync(Guid.NewGuid(), 0, "# Forged", token), "Coordinator cannot publish executor artifacts");
await Reject(() => executor.PublishAsync(Guid.NewGuid(), 0, "# Result", token), "Publishing before mandatory reads denied");
await executor.ReadAsync(source.Id, source.Content.Length - 1, 1, token);
await Reject(() => executor.PublishAsync(Guid.NewGuid(), 0, "# Result", token), "Jumping to last character does not manufacture complete reading");
for (var offset = 0; offset < source.Content.Length; offset += 16384) await executor.ReadAsync(source.Id, offset, 16384, token);
await Reject(() => executor.PublishAsync(Guid.NewGuid(), 1, "# Wrong output", token), "Ungrantable output slot denied");
var publishId = Guid.NewGuid();
var receipt = Json(await executor.PublishAsync(publishId, 0, "# Result\nexisting-task-change", token));
Check(Json(await executor.PublishAsync(publishId, 0, "# Result\nexisting-task-change", token)) == receipt, "Publication retry returns identical immutable receipt");
await Reject(() => executor.PublishAsync(publishId, 0, "# Different bytes", token), "Same request ID with different content denied");
await Reject(() => executor.PublishAsync(Guid.NewGuid(), 0, "# Duplicate", token), "Second publication in same slot denied");
await executor.FinishAsync(Guid.NewGuid(), "Published the assigned result; no runtime or human approval claimed.", token);
await Reject(() => coordinator.CompleteAsync(Guid.NewGuid(), true, "Only trusted the executor's prose.", null, null, token), "Coordinator cannot accept an unread executor artifact");
await coordinator.ReadAsync(JsonDocument.Parse(receipt).RootElement.GetProperty("artifactId").GetGuid(), 0, 16384, token);
await coordinator.CompleteAsync(Guid.NewGuid(), true, "Verified the saved result matches the assigned input.", null, null, token);
var completed = await ReadRun(fixture.Task);
Check(completed.Status == ProcessRunStatus.Completed && completed.Artifacts.Count(item => item.Name == "Result.md") == 1, "Tool actions advance the SAME ProcessRun, with one published result");
Check(completed.TaskLog.Any(item => item.Kind == ProcessRunLogEntryKind.ArtifactPublished && item.Text.Contains("Result.md")) &&
    completed.TaskLog.Any(item => item.Kind == ProcessRunLogEntryKind.StageAssessment), "Artifact and transition history is generated by saved actions");
Check(Json(await executor.PublishAsync(publishId, 0, "# Result\nexisting-task-change", token)) == receipt, "Known completed publication may be reconciled without repeating effects");
await Reject(() => executor.PublishAsync(Guid.NewGuid(), 0, "# After completion", token), "Completed assignment grants no new writes");
await using (var scope = services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    Check(await db.ToolWorkActions.CountAsync(item => item.TurnId == turn.Id, token) == 4, "History contains actual assign/publish/finish/complete operations, not failed attempts or duplicate retries");
    var view = Json(await scope.ServiceProvider.GetRequiredService<ToolWorkService>().ReadAsync(fixture.Project, fixture.Task, token) ?? throw new Exception("Missing tool-work view"));
    using var stateView = JsonDocument.Parse(view);
    Check(stateView.RootElement.GetProperty("history").EnumerateArray().Select(item => item.GetProperty("sequence").GetInt32()).SequenceEqual([1, 2, 3, 4]),
        "SQLite history reads use persisted integer sequence, not DateTimeOffset sorting");
    var document = (await new TaskMaterialsReader(db).ReadAsync(fixture.Project, fixture.Task, true, token))!;
    Check(document.Data["toolWork"]!["actions"]!.AsArray().Count == 4 && document.Data["toolWork"]!["sessionGaps"]!.AsArray().Count == 2,
        "Audit preserves work receipts and explicit unresolved registered-chat gaps instead of claiming empty history");
    Check(OpenCodeTaskAnalysisAgent.Contract.Contains("task-coordinator/artifact-executor") && OpenCodeTaskAnalysisAgent.Contract.Contains("todograph.json.toolWork"),
        "Analyst receives canonical instructions for the new task-work sources before analysis");
}

var guarded = await NewTask(true);
var guardedTurn = await NewTurn(guarded.Task);
var reviewer = new ToolWorkTools(scopes, guardedTurn.Id, "Coordinator", guardedTurn.CoordinatorChatId!.Value);
await Reject(() => reviewer.CompleteAsync(Guid.NewGuid(), true, "Pretend approval", "finish", null, token), "Success transition cannot bypass actual human approval");
await reviewer.CompleteAsync(Guid.NewGuid(), false, "Actual approval is missing.", null, "Выберите «Согласовать» для текущих документов.", token);
var waiting = await ReadRun(guarded.Task);
Check(waiting.Status == ProcessRunStatus.WaitingForUser && waiting.LastUserAction is null, "Human decision remains a real TodoGraph wait, not an invented answer");
await using (var scope = services.CreateAsyncScope())
{
    var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
    waiting.SubmitStageAction(waiting.CurrentStageExecutionId!.Value, waiting.PendingInteractionId!.Value, "approve", new Dictionary<string, string>(), waiting.LatestMarkdownArtifactIds());
    await runs.SaveAsync(guarded.Task, waiting, token);
}
var approvedTurn = await NewTurn(guarded.Task);
await new ToolWorkTools(scopes, approvedTurn.Id, "Coordinator", approvedTurn.CoordinatorChatId!.Value)
    .CompleteAsync(Guid.NewGuid(), true, "Actual current-version Stage action is recorded.", "finish", null, token);
Check((await ReadRun(guarded.Task)).Status == ProcessRunStatus.Completed, "Real approval resumes in a new bounded turn and permits configured transition");

var changed = await NewTask(false);
var original = await PublishInitial(changed.Task, "Editable.md", "# Original");
var changedTurn = await NewTurn(changed.Task);
var changedCoordinator = new ToolWorkTools(scopes, changedTurn.Id, "Coordinator", changedTurn.CoordinatorChatId!.Value);
await changedCoordinator.AssignAsync(Guid.NewGuid(), new("Revise the exact original", [original.Id], [new("Editable.md", ArtifactDocumentType.Supporting, original.Id)]), token);
await PublishInitial(changed.Task, "Editable.md", "# Changed externally", original.Id);
await Reject(() => new ToolWorkTools(scopes, changedTurn.Id, "Executor", changedTurn.ExecutorChatId!.Value).ReadAsync(original.Id, 0, 100, token), "Out-of-band document revision revokes the stale assignment");

var stopped = await NewTask(false);
var stoppedTurn = await NewTurn(stopped.Task);
await using (var scope = services.CreateAsyncScope())
{
    var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
    var run = (await runs.GetForProjectTaskAsync(stopped.Task, token))!; run.RequestStop(); run.RecordStopResult(null);
    await runs.SaveAsync(stopped.Task, run, token);
    await Reject(async () => { await runs.ReplaceAsync(stopped.Task, run.Id, run, token); return new { }; }, "Definition refresh cannot silently replace tool-driven mode with legacy execution");
}
await Reject(() => new ToolWorkTools(scopes, stoppedTurn.Id, "Coordinator", stoppedTurn.CoordinatorChatId!.Value).StateAsync(token), "Manual stop revokes tool access without inventing a user response");

await using (var scope = services.CreateAsyncScope())
{
    var service = scope.ServiceProvider.GetRequiredService<ToolWorkService>();
    await Reject(async () => (await service.StartAsync(fixture.Project, fixture.Task, new(Guid.NewGuid(), fixture.Process), token))!, "Existing run is never silently migrated or restarted");
    Check(await service.ReadAsync(Guid.NewGuid(), fixture.Task, token) is null, "Foreign project cannot read task tool-work state");
}
Console.WriteLine("PASS: scoped coordinator/executor tools, exact editions, contiguous mandatory reading, native catalogs, idempotent publication, action-derived history, same-run transitions, real human gates, stale/foreign/stopped access and no automatic migration.");
Console.WriteLine(root);

async Task<(Guid Project, Guid Task, Guid Process)> NewTask(bool approval)
{
    await using var scope = services.CreateAsyncScope();
    var definition = Definition.Create("Artifact cycle fixture", "Create the assigned Markdown artifact only.");
    definition.SetOpenCodeProfile("fixture/model", "No code, runtime or git.", null);
    var block = definition.Blocks[0]; var stage = block.Stages[0];
    if (approval) block.ConfigureStageBehavior(stage.Id, "Human approved the current document editions.",
        new([new("finish", "Finish", null, true)], [], [new("approve", "Согласовать", true)], true));
    else block.UpdateStageCompletionCriteria(stage.Id, "Assigned artifact saved and checked.");
    var project = Project.Create("Tool work fixture", root); var task = project.CreateTask("Produce a document via tools.", []);
    await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(definition, token);
    await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, token);
    var request = new StartToolWork(Guid.NewGuid(), definition.Id);
    await scope.ServiceProvider.GetRequiredService<ToolWorkService>().StartAsync(project.Id, task.Id, request, token);
    await scope.ServiceProvider.GetRequiredService<ToolWorkService>().StartAsync(project.Id, task.Id, request, token);
    return (project.Id, task.Id, definition.Id);
}
async Task<ProcessArtifact> PublishInitial(Guid taskId, string name, string markdown, Guid? previous = null)
{
    await using var scope = services.CreateAsyncScope(); var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
    var run = (await runs.GetForProjectTaskAsync(taskId, token))!;
    var output = run.PublishWorkArtifact(run.CurrentStageExecutionId!.Value, new(name, markdown, previous) { DocumentType = ArtifactDocumentType.Supporting });
    await runs.SaveAsync(taskId, run, token); return output;
}
async Task<ToolWorkTurnRecord> NewTurn(Guid taskId)
{
    await using var scope = services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    var projectId = await db.Projects.Where(item => item.Tasks.Any(task => task.Id == taskId)).Select(item => item.Id).SingleAsync(token);
    var project = (await scope.ServiceProvider.GetRequiredService<IProjectRepository>().GetByIdAsync(projectId, token))!;
    var task = project.Tasks.Single(item => item.Id == taskId);
    var run = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(taskId, token))!;
    var row = new ToolWorkTurnRecord { Id = Guid.NewGuid(), RunId = run.Id, ExecutionId = run.CurrentStageExecutionId!.Value,
        ResumeSequence = run.CurrentStageResumeLogSequence ?? -1, SourceRevision = ToolWorkService.Revision(task, run),
        CoordinatorChatId = Guid.NewGuid(), ExecutorChatId = Guid.NewGuid() };
    db.ToolWorkTurns.Add(row); await db.SaveChangesAsync(token); return row;
}
async Task<ProcessRun> ReadRun(Guid taskId)
{
    await using var scope = services.CreateAsyncScope();
    return (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(taskId, token))!;
}
static string Json(object value) => JsonSerializer.Serialize(value, ToolWorkService.Json);
static void Check(bool value, string message) { if (!value) throw new Exception(message); Console.WriteLine("PASS: " + message); }
static async Task Reject(Func<Task<object>> action, string message)
{
    try { await action(); }
    catch (Exception error) when (error is InvalidOperationException or ArgumentException or UnauthorizedAccessException) { Check(true, message); return; }
    throw new Exception("Expected denial: " + message);
}
