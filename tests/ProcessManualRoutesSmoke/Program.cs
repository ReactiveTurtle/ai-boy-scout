using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using Inbox;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Inbox;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.OpenCode;
using TodoGraph.Api.StageAutomation;
using TodoGraph.Application.Host;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using Definition = TodoGraph.Domain.Processes.Process;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
if (args.Contains("--live-ainbox"))
{
    var adapter = new AInboxChoiceRequests();
    _ = await adapter.ListAsync("pending", default); _ = await adapter.ListAsync("answered", default);
    Console.WriteLine("PASS configured live AInbox: owner choice API pending/answered GET is available through the actual HTTP adapter. No publication, replies, messages or native model calls.");
    return;
}
var output = Directory.CreateDirectory(Path.GetFullPath("artifacts/process-manual-routes/" + Guid.NewGuid().ToString("N"))).FullName;
DomainChecks.Run(output);
var fixture = new ChoiceFixture();
var builder = WebApplication.CreateBuilder(new WebApplicationOptions { WebRootPath = Path.GetFullPath("src/TodoGraph.Api/wwwroot") });
builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Error);
builder.Services.AddTodoGraphApplication().AddTodoGraphInfrastructure(Path.Combine(output, "fixture.db"));
builder.Services.AddSingleton<ProcessRunCancellation>();
builder.Services.AddScoped<StageAutomationStore>().AddSingleton<StageAutomationRunner>();
string baseUrl = "";
builder.Services.AddSingleton<IInboxChoiceRequests>(_ => new AInboxChoiceRequests(() => new HttpClient { BaseAddress = new Uri(baseUrl) }));
await using var app = builder.Build();
app.UseDefaultFiles(); app.UseStaticFiles(); app.MapProcessEndpoints(); app.MapManualRouteEndpoints(); fixture.Map(app);
app.MapGet("/api/projects", async (IProjectRepository projects) => (await projects.ListAsync(default)).Select(ProjectDto.From));
app.MapGet("/api/projects/{projectId:guid}/tasks/{taskId:guid}", async (Guid projectId, Guid taskId, IProjectRepository projects) =>
    ProjectTaskDto.From(projectId, (await projects.GetByIdAsync(projectId, default))!.Tasks.Single(task => task.Id == taskId)));
app.MapGet("/api/projects/{projectId:guid}/tasks/{taskId:guid}/process-run", async (Guid projectId, Guid taskId, ProcessRunHandler handler) =>
{
    var run = (await handler.GetAsync(projectId, taskId, default))!;
    return run with { CurrentWaitRequestId = run.PendingInteractionId is { } interaction ? "fixture_" + interaction.ToString("N") : null };
});
app.MapGet("/api/opencode/models", () => Array.Empty<object>());
app.MapGet("/api/projects/{projectId:guid}/tasks/{taskId:guid}/process-runs/{runId:guid}/artifact-comments", () => Array.Empty<object>());
app.MapGet("/api/projects/{projectId:guid}/tasks/{taskId:guid}/timeline", (Guid projectId, Guid taskId, ITaskTimelineReader reader) => reader.ReadPageAsync(projectId, taskId, null, 10, default));
app.MapGet("/api/inbox/entries", () => new { items = Array.Empty<object>(), sourceErrors = Array.Empty<string>(), nextNotificationsBefore = (long?)null });
app.MapFallbackToFile("index.html");
Guid projectId, processId, stageId, workerTaskId;
await using (var scope = app.Services.CreateAsyncScope())
{
    await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.MigrateAsync();
    var definition = Definition.Create("Ручной выбор связи", "Выполните работу и сохраните результат до выбора пользователя");
    definition.SetOpenCodeProfile("fixture/model", "Do bounded work", null); processId = definition.Id; stageId = definition.Blocks[0].Stages[0].Id;
    definition.Blocks[0].ConfigureStageBehavior(stageId, "Контекст работы, не выбор агента", Workflow());
    await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(definition, default);
    var project = Project.Create("Manual graph fixture", output); projectId = project.Id;
    var task = project.CreateTask("Выбор связи по завершённой работе", []); workerTaskId = task.Id; task.StartProcess(definition);
    await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, default);
    await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, task.CurrentProcessRun!, default);
}
await app.StartAsync(); baseUrl = app.Urls.Single();
using var http = new HttpClient { BaseAddress = new Uri(baseUrl) };
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
try
{
    var client = DispatchProxy.Create<IOpenCodeSessionClient, ManualWorkerWire>(); var wire = (ManualWorkerWire)(object)client;
    using var worker = new OpenCodeProcessRunWorker(app.Services.GetRequiredService<IServiceScopeFactory>(), client,
        app.Services.GetRequiredService<ProcessRunCancellation>(), app.Services.GetRequiredService<ILogger<OpenCodeProcessRunWorker>>());
    await worker.StartAsync(default);
    try
    {
        var question = await Until(workerTaskId, run => run.Status == ProcessRunStatus.WaitingForUser);
        Check(!question.IsWaitingForRoute && wire.Calls == 1, "A genuine question became a completed-result wait.");
        await using (var scope = app.Services.CreateAsyncScope()) await scope.ServiceProvider.GetRequiredService<ProcessRunHandler>().SubmitUserResponseAsync(projectId, workerTaskId, "Исходные данные уточнены", default);
        var waiting = await Until(workerTaskId, run => run.IsWaitingForRoute);
        Check(waiting.Artifacts.Any(artifact => artifact.Name == "Результат.md") && wire.Calls == 2, "Work was not durably saved after genuine question continuation.");
        await Sync(); Check(fixture.Drafts.Values.Single().Options.Count == 3, "Outgoing routes lost.");
        using (var foreign = new HttpRequestMessage(HttpMethod.Post, RoutePath(workerTaskId)) { Content = JsonContent.Create(Request(waiting, "finish", "approve-finish")) })
        {
            foreign.Headers.Add("Origin", "https://foreign.example.invalid");
            using var response = await http.SendAsync(foreign); Check(response.StatusCode == HttpStatusCode.Forbidden, "Cross-origin manual approval was accepted.");
        }
        await Rejected(() => GenericReply(workerTaskId));
        await Rejected(() => Submit(workerTaskId, "finish", null));
        await Rejected(() => Submit(workerTaskId, "finish", "approve-other"));
        fixture.FailResolve = true;
        using (var response = await http.PostAsJsonAsync(RoutePath(workerTaskId), Request(waiting, "finish", "approve-finish")))
            Check(response.StatusCode == HttpStatusCode.ServiceUnavailable, "Lost resolve was not surfaced.");
        Check((await Load(workerTaskId)).Status == ProcessRunStatus.Completed && wire.Calls == 2, "Route choice invoked LLM or failed to complete.");
        await Sync(); await Sync();
        Check(fixture.Requests.Values.Single().Status == "applied" && (await Load(workerTaskId)).TaskLog.Count(log => log.Kind == ProcessRunLogEntryKind.ManualRouteSelected) == 1,
            "Lost resolve replay applied twice.");
        await File.WriteAllTextAsync(Path.Combine(output, "worker-payloads.json"), JsonSerializer.Serialize(wire.Payloads, new JsonSerializerOptions { WriteIndented = true }));
    }
    finally { await worker.StopAsync(default); }

    var denied = await Ready(); await Sync(); var deniedRequest = Pending(denied);
    fixture.Requests[deniedRequest.Id] = deniedRequest with { Status = "answered", Reply = new("finish", null, "consumerApi") };
    await Sync(); Check(fixture.Requests[deniedRequest.Id].Status == "rejected" && (await Load(denied)).IsWaitingForRoute, "API reply forged artifact approval.");
    var newPending = Pending(denied); Check(newPending.Id != deniedRequest.Id, "Rejected choice did not receive a fresh address.");
    var beforeStale = await Load(denied);
    await Rejected(() => Submit(denied, "finish", "approve-finish", [Guid.NewGuid()]));
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>(); var run = (await runs.GetForProjectTaskAsync(denied, default))!;
        run.AdoptDocument(run.LatestMarkdownArtifactIds().Single(), ArtifactDocumentType.Requirements); await runs.SaveAsync(denied, run, default);
    }
    await Sync(); Check(fixture.Requests[newPending.Id].Status == "cancelled", "Changed documents retained old request.");
    using (var stale = await http.PostAsJsonAsync(RoutePath(denied), Request(beforeStale, "finish", "approve-finish"))) Check(stale.StatusCode == HttpStatusCode.Conflict, "Stale interaction advanced.");
    await Submit(denied, "finish", "approve-finish");

    var stopped = await Ready(); await Sync(); var stopRequest = Pending(stopped); var stopRun = await Load(stopped);
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>(); var run = (await runs.GetForProjectTaskAsync(stopped, default))!;
        run.RequestStop(); run.RecordStopResult(null); await runs.SaveAsync(stopped, run, default);
        await scope.ServiceProvider.GetRequiredService<ProcessRunHandler>().ResumeAsync(projectId, stopped, run.Id, run.TaskLog.Count, default);
    }
    await Sync(); var resumed = await Load(stopped);
    Check(resumed.IsWaitingForRoute && resumed.CurrentStageExecutionId == stopRun.CurrentStageExecutionId && resumed.PendingInteractionId != stopRun.PendingInteractionId && fixture.Requests[stopRequest.Id].Status == "cancelled", "Stop/resume reran saved work or reused old address.");
    await Submit(stopped, "loop", null); var looped = await Load(stopped);
    Check(looped.CurrentStageId == stageId && looped.StageExecutions.Count == 2 && looped.Status == ProcessRunStatus.Running, "A next-Stage route did not advance exactly once.");
    await Rejected(async () =>
    {
        await using var scope = app.Services.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(stopped, stopRun, default);
    });

    var uncertain = await Ready(); await Sync(); fixture.FailReplyAfterStore = true;
    using (var reply = await http.PostAsJsonAsync(RoutePath(uncertain), Request(await Load(uncertain), "finish", "approve-finish"))) Check(reply.StatusCode == HttpStatusCode.ServiceUnavailable, "Lost reply fixture did not fail.");
    await Sync(); Check((await Load(uncertain)).Status == ProcessRunStatus.Completed, "Persisted intent + uncertain external reply did not recover.");
    var unavailable = await Ready(); fixture.FailPublish = true;
    using (var failed = await http.PostAsJsonAsync(RoutePath(unavailable), Request(await Load(unavailable), "finish", "approve-finish"))) Check(failed.StatusCode == HttpStatusCode.ServiceUnavailable, "Unavailable AInbox advanced run.");
    fixture.FailPublish = false; Check((await Load(unavailable)).IsWaitingForRoute, "Saved work lost on unavailable Inbox.");
    await Submit(unavailable, "other", "approve-other");
    var archived = await Ready(); await Sync(); var archivedRequest = Pending(archived);
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>(); var project = (await projects.GetByIdAsync(projectId, default))!;
        project.Tasks.Single(task => task.Id == archived).Archive(); await projects.SaveChangesAsync(default);
    }
    fixture.Requests[archivedRequest.Id] = archivedRequest with { Status = "answered", Reply = new("loop", null, "consumerApi") };
    await Sync(); Check(fixture.Requests[archivedRequest.Id].Status == "rejected" && (await Load(archived)).IsWaitingForRoute, "Archived task advanced.");
    var automatic64 = new ProcessStageWorkflow(Enumerable.Range(0, 64).Select(i => new StageTransition("r" + i, "Route " + i, null) { Condition = "Evidence " + i, RequiresApproval = false }).ToArray(), [], [], null, StageRouting.Conditions);
    Check(!automatic64.ToJson().Contains("selection"), "Automatic legacy hash/JSON changed.");
    try { _ = new ProcessStageWorkflow(automatic64.Transitions, [], [], null, StageRouting.Conditions, StageRouteSelection.Manual); throw new Exception("Truncated manual64 accepted"); } catch (ArgumentException) { }

    await ConfigureAfter("Add-Content -LiteralPath (Join-Path $env:TODOGRAPH_STAGE_DIRECTORY 'manual-after.log') -Value 'after'");
    var withAfter = await Ready(); await Sync();
    var afterFile = Path.Combine(output, "manual-after.log"); Check(!File.Exists(afterFile), "After script ran before route approval.");
    fixture.FailResolve = true;
    using (var lost = await http.PostAsJsonAsync(RoutePath(withAfter), Request(await Load(withAfter), "finish", "approve-finish"))) Check(lost.StatusCode == HttpStatusCode.ServiceUnavailable, "After replay fixture did not lose resolve.");
    await Sync(); Check(File.ReadAllLines(afterFile).SequenceEqual(["after"]) && (await Load(withAfter)).Status == ProcessRunStatus.Completed, "After hook skipped or ran twice after lost resolve.");
    await ConfigureAfter("throw 'intentional-manual-after-failure'");
    var failedAfter = await Ready(); await Sync();
    using (var failed = await http.PostAsJsonAsync(RoutePath(failedAfter), Request(await Load(failedAfter), "finish", "approve-finish"))) Check(failed.StatusCode == HttpStatusCode.Conflict, "After failure did not hold transition.");
    await Sync(); Check((await Load(failedAfter)).IsWaitingForRoute && !fixture.Requests.Values.Any(request => RouteChoiceAddress.TryParse(request.ExternalId, out var address) && address.TaskId == failedAfter && request.Status == "applied"), "Failed hook falsely applied the choice.");
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>(); var run = (await runs.GetForProjectTaskAsync(failedAfter, default))!;
        run.RequestStop(); run.RecordStopResult(null); await runs.SaveAsync(failedAfter, run, default);
    }
    await Sync();
    await ConfigureAfter("Add-Content -LiteralPath (Join-Path $env:TODOGRAPH_STAGE_DIRECTORY 'manual-slow.log') -Value 'started'; Start-Sleep -Seconds 60");
    var slowAfter = await Ready(); await Sync();
    var slowReply = http.PostAsJsonAsync(RoutePath(slowAfter), Request(await Load(slowAfter), "finish", "approve-finish"));
    var slowMarker = Path.Combine(output, "manual-slow.log"); var markerDeadline = DateTimeOffset.UtcNow.AddSeconds(12);
    while (!File.Exists(slowMarker)) { if (DateTimeOffset.UtcNow > markerDeadline) throw new Exception("Manual After did not start."); await Task.Delay(50); }
    app.Services.GetRequiredService<ProcessRunCancellation>().Cancel(slowAfter);
    using (var cancelled = await slowReply.WaitAsync(TimeSpan.FromSeconds(6))) Check(cancelled.StatusCode == HttpStatusCode.ServiceUnavailable, "Stop did not cancel manual After.");
    Check((await Load(slowAfter)).IsWaitingForRoute, "Cancelled After advanced run.");
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var runs = scope.ServiceProvider.GetRequiredService<IProcessRunRepository>(); var run = (await runs.GetForProjectTaskAsync(slowAfter, default))!;
        run.RequestStop(); run.RecordStopResult(null); await runs.SaveAsync(slowAfter, run, default);
    }
    await Sync();
    await ConfigureAfter(null);

    if (args.Contains("--browser"))
    {
        var browserTask = await Ready();
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var repository = scope.ServiceProvider.GetRequiredService<IProcessRepository>();
            var definition = (await repository.GetByIdAsync(processId, default))!;
            var workflow = Workflow();
            definition.Blocks[0].ConfigureStageBehavior(stageId, "Контекст работы, не выбор агента", new(workflow.Transitions, workflow.Fields, workflow.Actions, null, StageRouting.Conditions));
            await repository.SaveChangesAsync(default);
        }
        var start = new ProcessStartInfo("node") { UseShellExecute = false };
        foreach (var value in new[] { "tests/ProcessManualRoutesSmoke/browser.cjs", baseUrl, projectId.ToString(), browserTask.ToString(), processId.ToString(), stageId.ToString(), output, args.FirstOrDefault(arg => arg.StartsWith("http://")) ?? baseUrl }) start.ArgumentList.Add(value);
        using var browser = System.Diagnostics.Process.Start(start)!; await browser.WaitForExitAsync(); Check(browser.ExitCode == 0, "Manual Chrome scenario failed.");
        Check((await Load(browserTask)).Status == ProcessRunStatus.Completed, "Chrome choice did not complete its actual run.");
    }
    Console.WriteLine($"PASS manual routes: actual worker genuine question/resume then saved result; addressed real HTTP AInbox adapter/SQLite; no routing LLM call; exact approval/current docs/cross-origin, stale/duplicate/lost resolve/reply/restart, stop/resume, next Stage, unavailable Inbox/archived task, automatic64 unchanged/manual64 rejected; pinned After hooks run only after choice, once, fail-closed and stop-cancellable. Evidence: {output}");
}
finally { await app.StopAsync(); }

ProcessStageWorkflow Workflow() => new([
    new StageTransition("finish", "Принять результат и завершить процесс", null) { Condition = "Результат проверен и соответствует согласованным требованиям.", RequiresApproval = true },
    new StageTransition("other", "Завершить по отдельному основанию", null) { Condition = "Пользователь явно принимает другое основание завершения.", RequiresApproval = true },
    new StageTransition("loop", "Продолжить работу в следующем выполнении", stageId) { Condition = "Осталась конкретная работа в согласованном объёме.", RequiresApproval = false }], [],
    [new("approve-finish", "Одобрить эту связь и текущие документы", true) { ApprovalTransitionId = "finish" },
     new("approve-other", "Одобрить отдельное основание", true) { ApprovalTransitionId = "other" }], null, StageRouting.Conditions, StageRouteSelection.Manual);
async Task<ProcessRun> Load(Guid id)
{
    await using var scope = app.Services.CreateAsyncScope(); return (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(id, default))!;
}
async Task<ProcessRun> Until(Guid id, Func<ProcessRun, bool> predicate)
{
    var until = DateTimeOffset.UtcNow.AddSeconds(25);
    while (true) { var run = await Load(id); if (predicate(run)) return run; if (run.Status == ProcessRunStatus.Blocked || DateTimeOffset.UtcNow > until) throw new Exception("Unexpected worker state: " + run.Status + "; " + run.Error); await Task.Delay(50); }
}
async Task Sync()
{
    await using var scope = app.Services.CreateAsyncScope(); await ActivatorUtilities.CreateInstance<AInboxRouteBridge>(scope.ServiceProvider).SynchronizeAsync(default);
}
InboxChoiceRequest Pending(Guid id) => fixture.Requests.Values.Single(request => request.Status == "pending" && RouteChoiceAddress.TryParse(request.ExternalId, out var address) && address.TaskId == id);
string RoutePath(Guid id) => $"/api/projects/{projectId}/tasks/{id}/process-run/route-choice";
ManualRouteEndpoints.ChooseRoute Request(ProcessRun run, string route, string? action, IReadOnlyList<Guid>? ids = null) => new(run.Id, run.CurrentStageExecutionId!.Value, run.PendingInteractionId!.Value, route, action, new Dictionary<string, string>(), ids ?? run.LatestMarkdownArtifactIds());
async Task Submit(Guid id, string route, string? action, IReadOnlyList<Guid>? ids = null)
{
    using var response = await http.PostAsJsonAsync(RoutePath(id), Request(await Load(id), route, action, ids));
    if (!response.IsSuccessStatusCode) throw new InvalidOperationException($"Choose returned {response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
}
async Task GenericReply(Guid id)
{
    await using var scope = app.Services.CreateAsyncScope(); await scope.ServiceProvider.GetRequiredService<ProcessRunHandler>().SubmitUserResponseAsync(projectId, id, "Продолжить", default);
}
async Task<Guid> Ready()
{
    await using var scope = app.Services.CreateAsyncScope(); var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>();
    var project = (await projects.GetByIdAsync(projectId, default))!; var task = project.CreateTask("Ручной выбор по результату " + Guid.NewGuid().ToString("N")[..6], []);
    await projects.SaveChangesAsync(default); var handler = scope.ServiceProvider.GetRequiredService<ProcessRunHandler>();
    await handler.StartAsync(projectId, task.Id, processId, default);
    var started = (await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().GetForProjectTaskAsync(task.Id, default))!;
    Check(await scope.ServiceProvider.GetRequiredService<StageAutomationRunner>().EnsureAsync(projectId, task.Id, started, "Before", default), "Could not capture Stage script plan.");
    await handler.SubmitStageResultAsync(projectId, task.Id, new(null, null, null, "# Готовый результат\n\nРабота сохранена до ручного выбора.", null)
        { Decision = new(null, "Решение принимает пользователь", null), Artifacts = [new("Result.md", "# Current result")] }, default);
    return task.Id;
}
static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
async Task ConfigureAfter(string? command)
{
    await using var scope = app.Services.CreateAsyncScope(); var store = scope.ServiceProvider.GetRequiredService<StageAutomationStore>();
    var view = await store.ReadAsync(projectId, default);
    var scriptId = Guid.NewGuid();
    await store.SaveAsync(projectId, new(view.Revision, command is null ? StageAutomationDefinition.Empty :
        new([new(scriptId, "Manual After fixture", command, 10)], [new(scriptId, processId, stageId, "After")])), default);
}
static async Task Rejected(Func<Task> action)
{
    try { await action(); } catch (ArgumentException) { return; } catch (InvalidOperationException) { return; }
    throw new Exception("Expected a rejected stale/invalid action.");
}
