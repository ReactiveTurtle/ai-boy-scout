using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.OpenCode;
using TodoGraph.Api.Telegram;
using TodoGraph.Api.Worktrees;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

var root = Path.Combine(args[0], $"process-inbox-{Guid.NewGuid():N}");
Directory.CreateDirectory(root);
var builder = WebApplication.CreateBuilder();
builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Logging.SetMinimumLevel(LogLevel.Warning);
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "fixture.db"));
builder.Services.AddSingleton<IGitWorktreeManager, GitWorktreeManager>();
builder.Services.AddSingleton<ProcessRunCancellation>();
builder.Services.AddScoped<ProcessRunStopper>();
builder.Services.AddScoped<OpenCodeInboxCoordinator>();
var state = new OpenCodeInboxState();
// Connected native cache deliberately never receives an event when a process wait changes.
var native = new OpenCodeInboxItem("que_native", "Question", "ses_native", "Native question", root, null,
    new("que_native", "ses_native", [new("Native question?", "Question", [], false)], null));
state.ReconcileFromEventStream([native]);
builder.Services.AddSingleton(state);
var transport = new NoNetwork();
builder.Services.AddSingleton<IOpenCodeSessionClient>(new OpenCodeSessionClient(new HttpClient(transport), Options.Create(new OpenCodeServerOptions())));
await using var app = builder.Build();
app.MapInboxEndpoints();
app.MapProcessInboxEndpoints();
app.MapProcessRunEndpoints();
var project = Project.Create("Inbox fixture", root);
var definition = TodoGraph.Domain.Processes.Process.Create("Process awaiting a reply", "Clarify requirements");
definition.SetOpenCodeProfile("openai/gpt-6-sol", "Base instructions", null);
var task = project.CreateTask("Test process-owned human wait", []);
task.StartProcess(definition);
var run = task.CurrentProcessRun!;
var execution = run.CurrentStageExecution!;
run.SetOpenCodeChat(execution.Id, "ses_original", "http://127.0.0.1:4096/session/ses_original");
task.CompleteCurrentProcessStage(new(null, null, "Уточните родительскую ветку.\nОтвет продолжит тот же чат.", "Need parent branch", null));

await using (var scope = app.Services.CreateAsyncScope())
{
    await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.EnsureCreatedAsync();
    await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(definition, CancellationToken.None);
    await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, CancellationToken.None);
    await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, run, CancellationToken.None);
}

if (args.Contains("--serve"))
{
    app.MapGet("/api/projects", async (IProjectRepository repository) =>
        (await repository.ListAsync(default)).Select(owner => new { owner.Id, owner.Name, owner.FullPath }));
    app.MapGet("/api/projects/{projectId:guid}/tasks/{taskId:guid}", async Task<IResult> (Guid projectId, Guid taskId, IProjectRepository repository) =>
    {
        var owner = await repository.GetByIdAsync(projectId, default);
        var selectedTask = owner?.Tasks.SingleOrDefault(candidate => candidate.Id == taskId);
        return selectedTask is null ? Results.NotFound() : Results.Ok(ProjectTaskDto.From(projectId, selectedTask));
    });
    app.MapGet("/api/processes", () => Array.Empty<object>());
    app.MapGet("/api/settings/gitlab", () => new { userId = 123 });
    app.MapGet("/fixture", () => new { projectId = project.Id, taskId = task.Id, runId = run.Id, executionId = execution.Id });
    app.MapPost("/fixture/wait", async () => { await WaitAgain(); return Results.Ok(); });
    app.MapPost("/fixture/state/{status}", async (ProcessRunStatus status) => { await SetRow(status, false); return Results.Ok(); });
    app.MapPost("/fixture/action", async () =>
    {
        var (owner, waitingTask) = await AddInboxForm();
        return new { projectId = owner.Id, taskId = waitingTask.Id, runId = waitingTask.CurrentProcessRun!.Id };
    });
    app.MapPost("/fixture/action/{taskId:guid}/document", async (Guid taskId) => { await AdoptFormDocument(taskId); return Results.Ok(); });
    var webRoot = Path.GetFullPath("src/TodoGraph.Api/wwwroot");
    app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(webRoot) });
    app.MapFallback(() => Results.File(Path.Combine(webRoot, "index.html"), "text/html"));
    await app.StartAsync();
    Console.WriteLine($"FIXTURE {app.Urls.Single()}");
    await app.WaitForShutdownAsync();
    return;
}

await app.StartAsync();
using var http = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
var endpoint = $"/api/projects/{project.Id}/tasks/{task.Id}/process-run";
var first = (await Items()).Single(item => item.Kind == "ProcessState");
Check(first.ProjectId == project.Id && first.ProjectTaskId == task.Id && first.ProcessRunId == run.Id &&
      first.SessionId == "ses_original" && first.UserPrompt == run.CurrentUserPrompt && first.ProcessStatus == "WaitingForUser" && first.Permission is null && first.Question is null,
    "Persisted wait was not correctly mapped to a task-linked process item.");
Check((await Items()).Single(item => item.Kind == "ProcessState").Id == first.Id, "Polling changed the identity of an unchanged wait.");
Check((await Items()).Any(item => item.Id == native.Id) && transport.Calls == 0, "Connected native cache was lost or reloaded unnecessarily.");
var notification = TelegramInboxNotifier.FormatMessage(first, "http://desktop:5207");
Check(notification.Contains(first.UserPrompt!) && notification.Contains($"/projects/{project.Id}/tasks/{task.Id}"), "Telegram process prompt/task link missing.");
Check(TelegramInboxNotifier.FormatMessage(first with { UserPrompt = new string('Я', 5000) }, "http://desktop:5207").Length <= 4096,
    "Process notification exceeded Telegram length limit.");

(await http.PostAsJsonAsync($"{endpoint}/user-response", new { response = "feature/confirmed-parent" })).EnsureSuccessStatusCode();
Check(!(await Items()).Any(item => item.Kind == "ProcessState"), "Answered wait remained in the connected Inbox cache.");
await CheckSameChat("feature/confirmed-parent");
await WaitAgain();
var second = (await Items()).Single(item => item.Kind == "ProcessState");
Check(second.Id != first.Id && second.UserPrompt == first.UserPrompt, "A later identical question reused its prior notification identity.");
(await http.PostAsJsonAsync($"{endpoint}/reformulate-request", new { })).EnsureSuccessStatusCode();
Check(!(await Items()).Any(item => item.Kind == "ProcessState"), "Reformulation left the old wait in Inbox.");
await CheckSameChat(null);
await WaitAgain();
Check((await Items()).Single(item => item.Kind == "ProcessState").Id != second.Id, "Reformulated wait did not acquire a fresh identity.");

// Test lifecycle filtering using only this disposable fixture DB, including stale prompt values.
var identities = new HashSet<string>();
foreach (var status in Enum.GetValues<ProcessRunStatus>())
{
    await SetRow(status, false);
    var entries = (await Items()).Where(item => item.Kind == "ProcessState").ToArray();
    if (status is ProcessRunStatus.Running or ProcessRunStatus.Superseded)
    {
        Check(entries.Length == 0, $"A {status} run leaked into Inbox.");
        continue;
    }
    var entry = entries.Single();
    Check(entry.ProcessStatus == status.ToString() && identities.Add(entry.Id), $"A {status} state was not exposed distinctly.");
    Check((await Items()).Single(item => item.Kind == "ProcessState").Id == entry.Id, "An unchanged state generated a duplicate notification identity.");
    var text = TelegramInboxNotifier.FormatMessage(entry, "http://desktop:5207");
    Check(text.Contains($"/projects/{project.Id}/tasks/{task.Id}"), $"Missing {status} notification task link.");
    if (status is ProcessRunStatus.Blocked or ProcessRunStatus.Stopping)
        Check(entry.ProcessError == $"Fixture {status} error" && text.Contains(entry.ProcessError), $"The {status} error was not exposed in Inbox/Telegram.");
}
await SetRow(ProcessRunStatus.Blocked, false);
var oldError = (await Items()).Single(item => item.Kind == "ProcessState");
await using (var scope = app.Services.CreateAsyncScope())
    await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().ProcessRuns.Where(row => row.Id == run.Id)
        .ExecuteUpdateAsync(update => update.SetProperty(row => row.Error, "A different failure without a new log entry"));
var changedError = (await Items()).Single(item => item.Kind == "ProcessState");
Check(changedError.Id != oldError.Id && changedError.ProcessError!.Contains("different failure"), "Changed error reused the previous notification identity.");
state.MarkDisconnected();
var disconnectedEntries = await Items();
Check(disconnectedEntries.Single().Id == changedError.Id && transport.Calls == 0,
    "Disconnected OpenCode hid the durable error, exposed stale native requests, or blocked on a native refresh.");
state.ReconcileFromEventStream([native]);
await SetRow(ProcessRunStatus.WaitingForUser, true);
Check(!(await Items()).Any(item => item.Kind == "ProcessState"), "An archived task leaked into Inbox.");
await SetRow(ProcessRunStatus.WaitingForUser, false);
Check((await Items()).Count(item => item.Kind == "ProcessState") == 1, "Restored pending task did not reappear.");

// A truly completed run has no current execution. A cleaned-up chat must not hide its result.
var completedProject = Project.Create("Completed process", root);
var completedTask = completedProject.CreateTask("Completed result", []);
completedTask.StartProcess(definition);
completedTask.CompleteCurrentProcessStage(new(null, null, null, "Finished", null));
var completedRun = completedTask.CurrentProcessRun!;
Check(completedRun.CurrentStageExecutionId is null, "Fixture did not complete its process.");
await using (var scope = app.Services.CreateAsyncScope())
{
    await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(completedProject, CancellationToken.None);
    await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(completedTask.Id, completedRun, CancellationToken.None);
}
var completedEntry = (await Items()).Single(item => item.ProjectTaskId == completedTask.Id);
Check(completedEntry.ProcessStatus == "Completed" && completedEntry.SessionId == "" && completedEntry.UserPrompt is null,
    "Completed process without a current execution/chat disappeared from Inbox.");

// A configured interaction remains a process wait and uses the existing guarded continue endpoint.
var actionProject = Project.Create("Configured interaction", Path.Combine(root, "configured"));
var actionTask = actionProject.CreateTask("Explicit decision", []);
var actionDefinition = TodoGraph.Domain.Processes.Process.Create("Approval stage", "Ask for a decision");
actionDefinition.SetOpenCodeProfile("openai/gpt-6-sol", "Base", null);
var block = actionDefinition.Blocks[0];
block.ConfigureStageBehavior(block.Stages[0].Id, "Explicit decision recorded", new ProcessStageWorkflow([new("finish", "Finish", null, true)],
    [], [new("approve", "Подтвердить", true)], true));
actionTask.StartProcess(actionDefinition);
var actionRun = actionTask.CurrentProcessRun!;
actionTask.CompleteCurrentProcessStage(new(null, null, "Подтвердите решение", "Awaiting approval", null)
    { Decision = new(false, "Need human approval", null) });
await using (var scope = app.Services.CreateAsyncScope())
{
    await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(actionDefinition, CancellationToken.None);
    await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(actionProject, CancellationToken.None);
    await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(actionTask.Id, actionRun, CancellationToken.None);
}
Check((await Items()).Any(item => item.ProjectTaskId == actionTask.Id && item.UserPrompt == "Подтвердите решение" && item.Kind == "ProcessState"),
    "A configured interaction without an OpenCode chat was excluded.");
(await http.PostAsJsonAsync($"/api/projects/{actionProject.Id}/tasks/{actionTask.Id}/process-run/continue", new
{
    expectedRunId = actionRun.Id, executionId = actionRun.CurrentStageExecutionId,
    interactionId = actionRun.PendingInteractionId, actionId = "approve", values = new Dictionary<string, string>(), artifactIds = Array.Empty<Guid>(),
})).EnsureSuccessStatusCode();
Check(!(await Items()).Any(item => item.ProjectTaskId == actionTask.Id), "Submitted interaction remained in Inbox.");
Check(transport.Calls == 0, "Reading durable waits unexpectedly called OpenCode.");

// New Inbox-owned response routes revalidate the exact card identity, not merely its task ID.
await SetRow(ProcessRunStatus.WaitingForUser, false);
await WaitAgain();
var inboxWait = (await Items()).Single(item => item.ProjectTaskId == task.Id);
var inboxPath = $"/api/inbox/processes/{inboxWait.Id}";
var details = (await http.GetFromJsonAsync<ProcessInboxDetails>(inboxPath))!;
Check(details.Run.Id == run.Id && details.Run.CurrentStageExecutionId == execution.Id, "Inbox details lost the current run/execution.");
Check((await http.PostAsJsonAsync(inboxPath + "/reply", new { response = "  " })).StatusCode == HttpStatusCode.BadRequest, "Empty Inbox reply accepted.");
await WaitAgain(); // another entry point answered and created the next identical wait
Check((await http.PostAsJsonAsync(inboxPath + "/reply", new { response = "stale" })).StatusCode == HttpStatusCode.Conflict, "Old Inbox card resumed a newer identical question.");
Check((await http.PostAsync(inboxPath + "/reformulate", null)).StatusCode == HttpStatusCode.Conflict, "Old card reformulated a newer wait.");
var currentInboxWait = (await Items()).Single(item => item.ProjectTaskId == task.Id);
var simultaneous = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => http.PostAsJsonAsync($"/api/inbox/processes/{currentInboxWait.Id}/reply", new { response = "Inbox response" })));
Check(simultaneous.Count(response => response.IsSuccessStatusCode) == 1 && simultaneous.Count(response => response.StatusCode == HttpStatusCode.Conflict) == 1,
    "Concurrent Inbox replies did not accept exactly one response.");
await CheckSameChat("Inbox response");
await WaitAgain();
var reformulateWait = (await Items()).Single(item => item.ProjectTaskId == task.Id);
(await http.PostAsync($"/api/inbox/processes/{reformulateWait.Id}/reformulate", null)).EnsureSuccessStatusCode();
await CheckSameChat(null);

var (_, formTask) = await AddInboxForm();
var formWait = (await Items()).Single(item => item.ProjectTaskId == formTask.Id);
var formPath = $"/api/inbox/processes/{formWait.Id}";
var formDetails = (await http.GetFromJsonAsync<ProcessInboxDetails>(formPath))!;
Check((await http.PostAsJsonAsync(formPath + "/reply", new { response = "approve" })).StatusCode == HttpStatusCode.BadRequest,
    "Plain Inbox text bypassed the configured form.");
var formRequest = new ContinueStageRequest(formDetails.Run.Id, formDetails.Run.CurrentStageExecutionId!.Value,
    formDetails.Run.PendingInteractionId!.Value, "approve", new Dictionary<string, string> { ["name"] = "Reviewer", ["read"] = "true" },
    formDetails.Run.Artifacts.Where(artifact => artifact.Kind == ProcessArtifactKind.Markdown).Select(artifact => artifact.Id).ToArray());
await AdoptFormDocument(formTask.Id);
Check((await http.PostAsJsonAsync(formPath + "/continue", formRequest)).StatusCode == HttpStatusCode.Conflict, "Inbox approved changed artifact editions.");
formDetails = (await http.GetFromJsonAsync<ProcessInboxDetails>(formPath))!;
var replaced = formDetails.Run.Artifacts.Where(artifact => artifact.SourceArtifactId.HasValue).Select(artifact => artifact.SourceArtifactId).ToHashSet();
formRequest = formRequest with { ArtifactIds = formDetails.Run.Artifacts.Where(artifact => artifact.Kind == ProcessArtifactKind.Markdown && !replaced.Contains(artifact.Id)).Select(artifact => artifact.Id).ToArray() };
(await http.PostAsJsonAsync(formPath + "/continue", formRequest)).EnsureSuccessStatusCode();
Check((await http.PostAsJsonAsync(formPath + "/continue", formRequest)).StatusCode == HttpStatusCode.Conflict, "Inbox action replay accepted.");
await app.StopAsync();
Console.WriteLine("PASS: HTTP/SQLite Inbox covers every non-Running current state, errors/changed-error identities, completion without current execution/chat, native cache, archive/history filtering, answer/reformulation removal with same chat, configured actions and Telegram text/links.");
Console.WriteLine("PASS: direct Inbox details/reply/reformulation/actions, empty/stale/double reply guards, same chat, form-only actions and exact document-version validation.");

async Task<OpenCodeInboxItem[]> Items() => (await http.GetFromJsonAsync<OpenCodeInboxItem[]>("/api/inbox"))!;
static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
async Task CheckSameChat(string? response)
{
    await using var scope = app.Services.CreateAsyncScope();
    var current = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(task.Id, CancellationToken.None))!;
    Check(current.Status == ProcessRunStatus.Running && current.CurrentStageExecutionId == execution.Id &&
        current.StageExecutions.Count == 1 && current.CurrentStageExecution!.OpenCodeChat!.SessionId == "ses_original" &&
        current.PendingUserResponse == response, "Continuation changed the execution/chat or lost the response semantics.");
}
async Task WaitAgain()
{
    await using var scope = app.Services.CreateAsyncScope();
    var repo = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
    var current = (await repo.GetForProjectTaskAsync(task.Id, CancellationToken.None))!;
    var savedProject = (await scope.ServiceProvider.GetRequiredService<IProjectRepository>().GetByIdAsync(project.Id, CancellationToken.None))!;
    var savedTask = savedProject.Tasks.Single(item => item.Id == task.Id);
    savedTask.RestoreProcessRun(current);
    if (current.Status == ProcessRunStatus.WaitingForUser) savedTask.SubmitProcessUserResponse("Ответ из другого интерфейса");
    savedTask.CompleteCurrentProcessStage(new(null, null, run.CurrentUserPrompt, "Still need clarification", null));
    await repo.SaveAsync(task.Id, current, CancellationToken.None);
}
async Task<(Project Owner, ProjectTask Task)> AddInboxForm()
{
    var owner = Project.Create("Inbox form fixture", root);
    var form = TodoGraph.Domain.Processes.Process.Create("Inbox approval form", "Ask for a decision");
    form.SetOpenCodeProfile("test/model", "Base", null);
    var block = form.Blocks[0];
    block.ConfigureStageBehavior(block.Stages[0].Id, "Explicit approval", new ProcessStageWorkflow([new("finish", "Finish", null, true)],
        [new("name", "Ваше имя", StageInputKind.Text, true), new("notes", "Замечания", StageInputKind.Multiline, false), new("read", "Документ прочитан", StageInputKind.Checkbox, true)],
        [new("approve", "Принять результат", true), new("revise", "Нужны доработки", false)], true));
    var waitingTask = owner.CreateTask("Inbox approval task", []);
    waitingTask.StartProcess(form);
    waitingTask.CompleteCurrentProcessStage(new(null, null, "Подтвердите текущий документ", "Need approval", null)
        { Decision = new(false, "Wait", null), Artifacts = [new("Review.md", "# Current document")] });
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(form, default);
    await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(owner, default);
    await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(waitingTask.Id, waitingTask.CurrentProcessRun!, default);
    return (owner, waitingTask);
}
async Task AdoptFormDocument(Guid taskId)
{
    await using var scope = app.Services.CreateAsyncScope();
    var repository = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
    var current = (await repository.GetForProjectTaskAsync(taskId, default))!;
    current.AdoptDocument(current.LatestMarkdownArtifactIds().Single(), ArtifactDocumentType.EngineeringDecisions);
    await repository.SaveAsync(taskId, current, default);
}
async Task SetRow(ProcessRunStatus status, bool archived)
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    var error = status is ProcessRunStatus.Blocked or ProcessRunStatus.Stopping ? $"Fixture {status} error" : null;
    await db.ProcessRuns.Where(row => row.Id == run.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.Status, status).SetProperty(row => row.Error, error));
    await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE project_tasks SET IsArchived = {archived} WHERE Id = {task.Id}");
}
sealed class NoNetwork : HttpMessageHandler
{
    public int Calls { get; private set; }
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Calls++;
        throw new InvalidOperationException($"Unexpected OpenCode call: {request.Method} {request.RequestUri}");
    }
}
