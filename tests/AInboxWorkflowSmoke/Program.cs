using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Inbox;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;

var root = Path.Combine(args[0], "ainbox-workflow-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var services = new ServiceCollection();
services.AddLogging();
services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(root, "fixture.db"));
services.AddSingleton<ProcessRunCancellation>();
await using var provider = services.BuildServiceProvider();
var inbox = new FakeInbox();
var project = Project.Create("Workflow fixture", root);
var process = TodoGraph.Domain.Processes.Process.Create("Clarify requirements", "Fixture instructions");
process.SetOpenCodeProfile("test/model", "No model is called in this fixture", null);
var task = project.CreateTask("First task", []);
task.StartProcess(process);
var run = task.CurrentProcessRun!;
run.SetOpenCodeChat(run.CurrentStageExecution!.Id, "ses_original", "http://127.0.0.1:4096/session/ses_original");
task.CompleteCurrentProcessStage(new(null, null, "Укажите MR URL", "Need input", null));
await using (var scope = provider.CreateAsyncScope())
{
    await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.EnsureCreatedAsync();
    await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(process, default);
    await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
    await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, run, default);
}
await Sync();
var first = inbox.Requests.Values.Single();
Check(first.Status == "pending" && first.ExternalId.Length <= 200, "Wait was not published with a valid stable source ID.");
Check(WorkflowWaitAddress.TryParse(first.ExternalId, out var address) && address.RunId == run.Id && address.TaskId == task.Id, "Wrong addressed workflow target.");
await Sync();
Check(inbox.Requests.Count == 1, "Unchanged wait was published twice.");
inbox.Answer(first.Id, "https://gitlab.example/fixture/-/merge_requests/1");
inbox.FailResolve = true;
try { await Sync(); throw new Exception("Lost receipt fixture did not fail"); } catch (IOException) { }
var applied = await Current();
Check(applied.Status == ProcessRunStatus.Running && applied.PendingUserResponse!.Contains("merge_requests/1"), "Reply did not continue the original workflow.");
Check(applied.CurrentStageExecution!.OpenCodeChat!.SessionId == "ses_original", "Reply was rerouted to another native session.");
await Sync(); // A fresh scope must reconcile the durable UserComment, not re-apply.
Check(inbox.Requests[first.Id].Status == "applied", "Lost resolve was not recovered.");
applied = await Current();
Check(applied.TaskLog.Count(log => log.Kind == ProcessRunLogEntryKind.UserComment && log.Text.Contains("merge_requests/1")) == 1, "Duplicate response application.");

await WaitAgain();
await Sync();
var second = inbox.Requests.Values.Single(r => r.Status == "pending");
Check(second.ExternalId != first.ExternalId, "Repeated identical question reused an old wait identity.");
// UI wins the race and creates another wait before the delayed Telegram reply arrives.
await UiReply("Answer from UI");
await WaitAgain();
inbox.Answer(second.Id, "Stale Telegram answer");
await Sync();
Check(inbox.Requests[second.Id].Status == "rejected", "Stale response was not explicitly rejected.");
Check((await Current()).Status == ProcessRunStatus.WaitingForUser, "Stale response continued the new wait.");
Check(!(await Current()).TaskLog.Any(log => log.Text == "Stale Telegram answer"), "Stale text was applied to another stage.");
var third = inbox.Requests.Values.Single(r => r.Status == "pending");
await UiReply("Another UI answer");
await Sync();
Check(inbox.Requests[third.Id].Status == "cancelled", "UI answer did not cancel the old AInbox request.");
// Two tasks with identical prompts must keep independent reply addresses.
await WaitAgain();
var otherRoot = Path.Combine(root, "other-project");
Directory.CreateDirectory(otherRoot);
var otherProject = Project.Create("Other fixture", otherRoot);
var otherTask = otherProject.CreateTask("Parallel task", []);
otherTask.StartProcess(process);
var otherRun = otherTask.CurrentProcessRun!;
otherRun.SetOpenCodeChat(otherRun.CurrentStageExecution!.Id, "ses_parallel", "http://127.0.0.1:4096/session/ses_parallel");
otherTask.CompleteCurrentProcessStage(new(null, null, "Укажите MR URL", "Need input", null));
await using (var scope = provider.CreateAsyncScope())
{
    await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(otherProject, default);
    await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(otherTask.Id, otherRun, default);
}
await Sync();
var parallel = inbox.Requests.Values.Single(r => r.Status == "pending" && WorkflowWaitAddress.TryParse(r.ExternalId, out var a) && a.TaskId == otherTask.Id);
var firstWaiting = inbox.Requests.Values.Single(r => r.Status == "pending" && WorkflowWaitAddress.TryParse(r.ExternalId, out var a) && a.TaskId == task.Id);
inbox.Answer(parallel.Id, "Answer for parallel task only");
await Sync();
Check((await Current()).Status == ProcessRunStatus.WaitingForUser, "Reply for parallel task continued the first task.");
await using (var scope = provider.CreateAsyncScope())
{
    var parallelRun = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(otherTask.Id, default))!;
    Check(parallelRun.PendingUserResponse == "Answer for parallel task only", "Parallel reply lost its exact target.");
    var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
    var archivedProject = (await projects.GetByIdAsync(project.Id, default))!;
    archivedProject.Tasks.Single(t => t.Id == task.Id).Archive();
    await projects.SaveChangesAsync(default);
}
inbox.Answer(firstWaiting.Id, "Late answer to archived task");
await Sync();
Check(inbox.Requests[firstWaiting.Id].Status == "rejected" && (await Current()).Status == ProcessRunStatus.WaitingForUser,
    "Archived task accepted a late reply.");
Console.WriteLine("AInbox workflow smoke passed: stable publication, exact address, restart/receipt recovery, stale reply and UI cancellation; model calls=0.");
await CompletionAdapterChecks.RunAsync();

async Task Sync()
{
    await using var scope = provider.CreateAsyncScope();
    await ActivatorUtilities.CreateInstance<AInboxWorkflowBridge>(scope.ServiceProvider, inbox).SynchronizeAsync(default);
}
async Task<ProcessRun> Current()
{
    await using var scope = provider.CreateAsyncScope();
    return (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(task.Id, default))!;
}
async Task UiReply(string response)
{
    await using var scope = provider.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<ProcessRunHandler>().SubmitUserResponseAsync(project.Id, task.Id, response, default);
}
async Task WaitAgain()
{
    await using var scope = provider.CreateAsyncScope();
    var repository = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>();
    var current = (await repository.GetForProjectTaskAsync(task.Id, default))!;
    var saved = (await scope.ServiceProvider.GetRequiredService<IProjectRepository>().GetByIdAsync(project.Id, default))!;
    var savedTask = saved.Tasks.Single(t => t.Id == task.Id);
    savedTask.RestoreProcessRun(current);
    savedTask.CompleteCurrentProcessStage(new(null, null, "Укажите MR URL", "Need input again", null));
    await repository.SaveAsync(task.Id, current, default);
}
static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }

sealed class FakeInbox : IInboxTextRequests
{
    public Dictionary<long, InboxTextRequest> Requests { get; } = [];
    public bool FailResolve { get; set; }
    public Task<InboxTextRequest> PublishAsync(PublishTextRequest request, CancellationToken token)
    {
        var existing = Requests.Values.SingleOrDefault(r => r.ExternalId == request.ExternalId);
        if (existing is not null) return Task.FromResult(existing);
        var saved = new InboxTextRequest(Requests.Count + 1, request.ExternalId, "pending", null);
        Requests.Add(saved.Id, saved);
        return Task.FromResult(saved);
    }
    public Task<IReadOnlyList<InboxTextRequest>> ListAsync(string status, CancellationToken token) =>
        Task.FromResult<IReadOnlyList<InboxTextRequest>>(Requests.Values.Where(r => r.Status == status).ToArray());
    public Task ResolveAsync(long id, string outcome, string? message, CancellationToken token)
    {
        if (FailResolve) { FailResolve = false; throw new IOException("Fixture lost resolve"); }
        Requests[id] = Requests[id] with { Status = outcome };
        return Task.CompletedTask;
    }
    public Task CancelAsync(long id, CancellationToken token) { Requests[id] = Requests[id] with { Status = "cancelled" }; return Task.CompletedTask; }
    public void Answer(long id, string text) => Requests[id] = Requests[id] with { Status = "answered", Reply = new(text, "telegram") };
}
