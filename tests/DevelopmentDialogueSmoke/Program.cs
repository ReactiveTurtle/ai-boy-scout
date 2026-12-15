using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using GitWorkspaces;
using Inbox;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModuleContracts.Sessions;
using ModuleContracts.Sessions.Transport;
using SessionManagement;
using TodoGraph.Api;
using TodoGraph.Api.Development;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.OpenCode;
using TodoGraph.Api.TaskSupplements;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Plugins.Host;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
if (args is ["--coordinator-native", var sourceSession, var authorizationId]) { await CoordinatorNativeFlow.Run(sourceSession, authorizationId); return; }
if (args.Contains("--native")) { await NativeFlow.RunAsync(args); return; }
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(10)); var token = deadline.Token;
var output = Path.GetFullPath(Path.Combine("artifacts", "development-dialogue", Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(output);
Console.WriteLine("Coordinator adoption evidence: " + output);
var packageRoot = Environment.GetEnvironmentVariable("DEVELOPMENT_CHAT_PACKAGE_ROOT") ?? "artifacts/plugins-development";
if (!File.Exists(Path.Combine(packageRoot, "development-chat", "plugin.json"))) throw new Exception("Prepare the development-chat package before running the fixture.");
var directory = Path.Combine(output, "repository"); Directory.CreateDirectory(directory);
await Git("init", "--initial-branch=main"); await Git("config", "user.name", "Dialogue fixture"); await Git("config", "user.email", "fixture@example.invalid");
await File.WriteAllTextAsync(Path.Combine(directory, "marker.txt"), "baseline\n", token); await Git("add", "."); await Git("commit", "-m", "fixture baseline");
var backend = new Backend(); var coordinator = new CoordinatorWire(); var executor = new ExecutorWire();
var roleInbox = new RoleInbox();
coordinator.NativeBackend = backend;
var native = DispatchProxy.Create<IOpenCodeSessionClient, NativeWire>(); var wire = (NativeWire)(object)native;
Guid projectId = Guid.Empty, taskId = Guid.Empty, processId = Guid.Empty, workspaceId = Guid.Empty, emptyProjectId = Guid.Empty; long firstMessage; string endpoint = "";
var connectionRequest = Guid.NewGuid(); var existingSession = "ses_existing_coordinator";
await using (var app = Build())
{
    await app.Services.InitializeSessionManagementAsync(token); await app.Services.InitializeGitWorkspaceRegistryAsync(token);
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); await db.Database.MigrateAsync(token);
        Check(!db.Database.HasPendingModelChanges(), "EF migration snapshot matches current model");
        var project = Project.Create("Диалог: проверка полного пользовательского сценария", directory); projectId = project.Id;
        var task = project.CreateTask("Настоящая задача для проверки передачи этапу", []); taskId = task.Id;
        var process = TodoGraph.Domain.Processes.Process.Create("Штатный этап", "Не повторяй уже сделанное; сохрани human gates.");
        process.SetOpenCodeProfile("fixture/model", "Follow actual project policy.", null); processId = process.Id;
        await scope.ServiceProvider.GetRequiredService<IProcessRepository>().AddAsync(process, token);
        task.StartProcess(process);
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(project, token);
        var emptyProject = Project.Create("Чат по референсу — пустой Worktree", directory); emptyProjectId = emptyProject.Id;
        await scope.ServiceProvider.GetRequiredService<IProjectRepository>().AddAsync(emptyProject, token);
        await scope.ServiceProvider.GetRequiredService<IProcessRunRepository>().SaveAsync(task.Id, task.CurrentProcessRun!, token);
    }
    await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
    endpoint = $"/api/plugins/development-chat/projects/{projectId}/dialog";
    var query = "?directory=" + Uri.EscapeDataString(directory);
    var empty = await Read(http, query); Check(empty["ownerId"] is null && empty["runId"] is null && empty["messages"]!.AsArray().Count == 0, "Read of untouched worktree creates neither workspace nor process");
    var input = new { requestId = Guid.NewGuid(), directory, expectedRunId = (Guid?)null, text = "Обсудим, что можно проверить?", model = "fixture/model", variant = "careful" };
    var sent = await Post(http, endpoint, input); workspaceId = Guid.Parse(sent["ownerId"]!.GetValue<string>()); firstMessage = sent["messageId"]!.GetValue<long>();
    Check((await Post(http, endpoint, input))["messageId"]!.GetValue<long>() == firstMessage, "Exact HTTP replay returns the original message");
    using (var conflict = await http.PostAsJsonAsync(endpoint, input with { text = "Другое поручение" }, token)) Check(conflict.StatusCode == HttpStatusCode.Conflict, "Reused RequestId with different input rejected");
    await app.Services.GetRequiredService<DevelopmentDialogCoordinator>().CoordinateAsync(workspaceId, token);
    var view = await Read(http, query);
    var pinnedMessage = view["messages"]!.AsArray().Single(item => item!["id"]!.GetValue<long>() == firstMessage)!;
    Check(pinnedMessage["model"]!.GetValue<string>() == coordinator.LastModel && pinnedMessage["variant"]!.GetValue<string>() == coordinator.LastVariant && coordinator.LastVariant == "careful", "Read profile is the persisted profile actually sent to coordinator");
    using (var conflict = await http.PostAsJsonAsync(endpoint, input with { model = "fixture/other", variant = "fast" }, token)) Check(conflict.StatusCode == HttpStatusCode.Conflict, "Exact request cannot replace pinned message model");
    Check(view["messages"]![0]!["reply"]!.GetValue<string>().Contains("reply") && executor.Sends == 0, "Question produces product reply without executing tools");
    Check(coordinator.LastContract.Contains("not a native chat viewer") && coordinator.LastContract.Contains("not human quotes") && JsonNode.Parse(coordinator.LastContext)!["messages"]![0]!["text"]!.GetValue<string>().Contains("Обсудим"), "Actual pre-work coordinator instructions contain source, delegation and human-gate boundaries");
    backend.Sessions[existingSession] = new JsonObject { ["id"] = existingSession, ["title"] = "Продолжить прежний разговор", ["location"] = new JsonObject { ["directory"] = directory },
        ["time"] = new JsonObject { ["idle"] = 1d }, ["model"] = new JsonObject { ["providerID"] = "fixture", ["id"] = "model" },
        ["permissions"] = new JsonArray(new JsonObject { ["action"] = "*", ["resource"] = "*", ["effect"] = "ask" }), ["metadata"] = new JsonObject { ["original"] = true } };
    backend.History[existingSession] = new JsonArray(new JsonObject { ["id"] = "msg_prior", ["type"] = "user", ["text"] = "Прежний контекст разговора" },
        new JsonObject { ["id"] = "msg_prior_answer", ["type"] = "assistant", ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "Помню прежнее обсуждение" }) });
    var beforeConnect = coordinator.Sends; var sessionCount = backend.Sessions.Count;
    var externalLink = await app.Services.GetRequiredService<IExternalChatSessions>().AttachAsync("development-chat", projectId, directory, existingSession, token);
    var connect = new { requestId = connectionRequest, ownerId = workspaceId, sessionId = existingSession, acceptCoordinatorRole = true };
    using (var noConsent = await http.PostAsJsonAsync($"/api/plugins/development-chat/projects/{projectId}/coordinator/connection", connect with { acceptCoordinatorRole = false }, token))
        Check(noConsent.StatusCode == HttpStatusCode.BadRequest && backend.PolicyPatches == 0, "Role transition requires explicit addressed consent before policy mutation");
    var connection = await Post(http, $"/api/plugins/development-chat/projects/{projectId}/coordinator/connection", connect);
    Check(connection["state"]!.GetValue<string>() == "Ready" && coordinator.Sends == beforeConnect && backend.Sessions.Count == sessionCount && backend.PolicyPatches == 1, "Existing native session adopted without model call or new session");
    await Post(http, $"/api/plugins/development-chat/projects/{projectId}/coordinator/connection", connect);
    Check(backend.PolicyPatches == 1 && backend.Sessions[existingSession]["metadata"]!["original"]!.GetValue<bool>() && backend.History[existingSession].Count == 2, "Same-request adoption does not repeat policy update or alter provenance/history");
    var history = await http.GetFromJsonAsync<JsonObject>($"/api/plugins/development-chat/projects/{projectId}/coordinator/history?ownerId={workspaceId}", token);
    Check(history!["messages"]!.AsArray().Count == 2 && (await Read(http, query))["messages"]!.AsArray().Count == 1, "Native history is read as context without importing old input as product tasks");
    try { await app.Services.GetRequiredService<IExternalChatSessions>().SendAsync("development-chat", projectId, externalLink.LinkId, Guid.NewGuid(), "Do not bypass coordinator", token); throw new Exception("Raw bypass was allowed"); }
    catch (InvalidOperationException error) { Check(error.Message.Contains("координатор"), "Old direct-send API cannot bypass adopted coordinator policy"); }
    await CoordinatorConnectionChecks.Run(app.Services, http, backend, roleInbox, projectId, workspaceId, directory, existingSession, token);
    coordinator.Decision = "assign";
    await Post(http, endpoint, input with { requestId = Guid.NewGuid(), text = "Поручи исполнителю проверить маркер" });
    await app.Services.GetRequiredService<DevelopmentDialogCoordinator>().CoordinateAsync(workspaceId, token);
    view = await Read(http, query); var jobId = view["assignments"]![0]!["assignment"]!["id"]!.GetValue<long>();
    Check(coordinator.LastSession == existingSession && coordinator.LastContract.Contains("This session is now the coordinator") && backend.Sessions[existingSession]["permissions"]![0]!["effect"]!.GetValue<string>() == "deny", "New message uses the attached session with real coordinator instructions and restrictive policy");
    var past = await http.GetFromJsonAsync<JsonObject>($"/api/plugins/development-chat/projects/{projectId}/coordinator/history?ownerId={workspaceId}", token);
    Check(past!["messages"]!.AsArray().Count == 2, "History through the exact adoption boundary excludes new service JSON without guessing a native reply parent");
    var driver = app.Services.GetRequiredService<DevelopmentAssignmentDriver>();
    using (var operation = app.Services.GetRequiredService<ProcessRunCancellation>().Register(workspaceId, token)) await driver.TryRunAsync(projectId, workspaceId, operation, operation.Token);
    view = await Read(http, query);
    Check(view["assignments"]![0]!["assignment"]!["status"]!.GetValue<string>() == "Completed" && view["runId"] is null && executor.LastModel == "fixture/model", "No-ProcessRun standalone assignment completes with pinned dialogue model");
    Check(view["assignments"]![0]!["assignment"]!["model"]!.GetValue<string>() == executor.LastModel && view["assignments"]![0]!["assignment"]!["variant"]!.GetValue<string>() == executor.LastVariant && executor.LastVariant == "careful", "Executor reply carries its own persisted admission profile");
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        Check(await db.Projects.SelectMany(item => item.Tasks).CountAsync(token) == 1 && (await db.RepositoryWorkspaces.SingleAsync(item => item.Id == workspaceId, token)).Description == "", "First message creates only worktree context, not a fake task or description");
    }
    // A newer real message must invalidate an older model action, including after a long model call.
    coordinator.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously); coordinator.Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    var old = await Post(http, endpoint, input with { requestId = Guid.NewGuid(), text = "Старое поручение" });
    var reviewing = app.Services.GetRequiredService<DevelopmentDialogCoordinator>().CoordinateAsync(workspaceId, token); await coordinator.Started.Task.WaitAsync(token);
    var activeView = await Read(http, query + "&before=" + old["messageId"]!.GetValue<long>());
    Check(activeView["processing"]!["id"]!.GetValue<long>() == old["messageId"]!.GetValue<long>() && activeView["processing"]!["status"]!.GetValue<string>() == "Reviewing" && activeView["processing"]!["variant"]!.GetValue<string>() == "careful", "Active coordinator is visible independently of historical page");
    await Post(http, endpoint, input with { requestId = Guid.NewGuid(), text = "Новые вводные, предыдущее не выполнять" });
    coordinator.Hold.TrySetResult(); await reviewing; coordinator.Hold = null;
    view = await Read(http, query);
    Check(view["messages"]!.AsArray().Single(item => item!["id"]!.GetValue<long>() == old["messageId"]!.GetValue<long>())!["status"]!.GetValue<string>() == "Failed" && view["assignments"]!.AsArray().Count == 1, "Newer human input fences stale model action without creating another assignment");
    Check(view["processing"] is null, "Finished/fenced coordinator is not reported as still running");
    coordinator.Decision = "reply"; await app.Services.GetRequiredService<DevelopmentDialogCoordinator>().CoordinateAsync(workspaceId, token);
    // Stage request uses existing handoff, not a separate executor or a completed/approved Stage.
    var taskQuery = "?ownerId=" + taskId; var taskView = await Read(http, taskQuery); var runId = Guid.Parse(taskView["runId"]!.GetValue<string>());
    coordinator.Decision = "stage";
    await Post(http, endpoint, new { requestId = Guid.NewGuid(), ownerId = taskId, expectedRunId = runId, text = "Передай текущему этапу: проверь только оставшуюся часть", model = "fixture/model" });
    await app.Services.GetRequiredService<DevelopmentDialogCoordinator>().CoordinateAsync(taskId, token);
    taskView = await Read(http, taskQuery);
    Check(taskView["messages"]![0]!["status"]!.GetValue<string>() == "Applied" && taskView["assignments"]!.AsArray().Count == 0 && executor.Sends == 1, "Stage instruction is applied through original executor handoff without a second assignment executor");
    wire.HumanWait = true;
    using (var worker = new OpenCodeProcessRunWorker(app.Services.GetRequiredService<IServiceScopeFactory>(), native, app.Services.GetRequiredService<ProcessRunCancellation>(), app.Services.GetRequiredService<ILogger<OpenCodeProcessRunWorker>>()))
    {
        await worker.StartAsync(token); await Until(async () => (await Read(http, taskQuery))["current"]?["status"]?.GetValue<string>() == "WaitingForUser"); await worker.StopAsync(token);
    }
    taskView = await Read(http, taskQuery);
    Check(taskView["current"]!["currentUserPrompt"]!.GetValue<string>() == "Выберите дальнейшее действие" && !taskView["notifications"]!.AsArray().Any(item => item!["kind"]!.GetValue<string>() == "Completed"), "Question is visible; arbitrary StageConclusion is not a confirmed completion notification");
    var stageSends = wire.StageCalls;
    await Post(http, endpoint, new { requestId = Guid.NewGuid(), ownerId = taskId, expectedRunId = runId, text = "Продолжай этап", model = "fixture/model" });
    await app.Services.GetRequiredService<DevelopmentDialogCoordinator>().CoordinateAsync(taskId, token);
    Check((await Read(http, taskQuery))["current"]!["status"]!.GetValue<string>() == "WaitingForUser" && wire.StageCalls == stageSends, "Dialogue never answers or resumes pending human Stage interaction");
    await Post(http, $"/api/projects/{projectId}/tasks/{taskId}/process-run/user-response", new { response = "Явный ответ человека", expectedRunId = runId });
    wire.HumanWait = false;
    using (var worker = new OpenCodeProcessRunWorker(app.Services.GetRequiredService<IServiceScopeFactory>(), native, app.Services.GetRequiredService<ProcessRunCancellation>(), app.Services.GetRequiredService<ILogger<OpenCodeProcessRunWorker>>()))
    {
        await worker.StartAsync(token); await Until(async () => (await Read(http, taskQuery))["current"]?["status"]?.GetValue<string>() == "Completed"); await worker.StopAsync(token);
    }
    Check((await Read(http, taskQuery))["notifications"]!.AsArray().Count(item => item!["kind"]!.GetValue<string>() == "Completed") == 1, "Confirmed host transition emits one persisted completion event");
    // Stop queued work, replay same control, then validate that a poll cannot launch it.
    coordinator.Decision = "assign";
    await Post(http, endpoint, input with { requestId = Guid.NewGuid(), text = "Отдельное поручение для остановки" });
    await app.Services.GetRequiredService<DevelopmentDialogCoordinator>().CoordinateAsync(workspaceId, token);
    view = await Read(http, query); var job = view["assignments"]!.AsArray().Last()!["assignment"]!;
    using (var activeDisable = await http.PostAsJsonAsync($"/api/plugins/projects/{projectId}/development-chat/enabled", new { enabled = false }, token))
        Check(activeDisable.StatusCode == HttpStatusCode.Conflict, "Disabling plugin cannot strand admitted assignment work");
    var control = new { requestId = Guid.NewGuid(), ownerId = workspaceId, assignmentId = job["id"]!.GetValue<long>(), action = "stop", expectedRevision = job["revision"]!.GetValue<int>() };
    var controlPath = $"/api/plugins/development-chat/projects/{projectId}/assignments/control";
    Check((await Post(http, controlPath, control))["status"]!.GetValue<string>() == "Cancelled" && (await Post(http, controlPath, control))["status"]!.GetValue<string>() == "Cancelled", "Stop control is exact-request idempotent");
    var sends = executor.Sends;
    using (var operation = app.Services.GetRequiredService<ProcessRunCancellation>().Register(workspaceId, token)) await driver.TryRunAsync(projectId, workspaceId, operation, operation.Token);
    Check(executor.Sends == sends, "Cancelled queued work cannot race into a new executor");
    await Post(http, endpoint, input with { requestId = Guid.NewGuid(), text = "Поручение для остановки во время работы" });
    await app.Services.GetRequiredService<DevelopmentDialogCoordinator>().CoordinateAsync(workspaceId, token);
    executor.Hold = new(TaskCreationOptions.RunContinuationsAsynchronously); executor.Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    async Task Work()
    {
        using var operation = app.Services.GetRequiredService<ProcessRunCancellation>().Register(workspaceId, token);
        await driver.TryRunAsync(projectId, workspaceId, operation, operation.Token);
    }
    var working = Work(); await executor.Started.Task.WaitAsync(token);
    view = await Read(http, query); job = view["assignments"]!.AsArray().Last()!["assignment"]!;
    var runningControl = control with { requestId = Guid.NewGuid(), assignmentId = job["id"]!.GetValue<long>(), expectedRevision = job["revision"]!.GetValue<int>() };
    Check((await Post(http, controlPath, runningControl))["status"]!.GetValue<string>() == "Cancelled", "Stop active assignment cancels work and awaits drain without stopping the process");
    await working; executor.Hold = null;
    // Persisted in-flight coordinator turn; restart must observe exact response without another send.
    coordinator.Decision = "reply";
    await Post(http, endpoint, input with { requestId = Guid.NewGuid(), text = "Ответ после перезапуска" });
    await app.Services.GetRequiredService<DevelopmentDialogCoordinator>().CoordinateAsync(workspaceId, token);
    await using (var scope = app.Services.CreateAsyncScope())
    {
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); var row = await db.TaskSupplements.OrderByDescending(item => item.Id).FirstAsync(token);
        row.Status = "Reviewing"; row.Reason = null; await db.SaveChangesAsync(token);
    }
    await app.StopAsync(token);
}
var beforeRestart = coordinator.Sends;
await using (var app = Build())
{
    await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
    await app.Services.GetRequiredService<DevelopmentDialogCoordinator>().CoordinateAsync(workspaceId, token);
    Check(coordinator.Sends == beforeRestart, "Restart observes saved coordinator answer without re-sending or creating a native chat");
    Check((await Read(http, "?directory=" + Uri.EscapeDataString(directory)))["coordinator"]!["sessionId"]!.GetValue<string>() == existingSession && coordinator.LastSession == existingSession, "Coordinator connection survives host restart and exact response recovery");
    var view = await Read(http, "?directory=" + Uri.EscapeDataString(directory));
    Check(view["messages"]![0]!["status"]!.GetValue<string>() == "Recorded" && view["assignments"]!.AsArray().Count == 3, "Product messages and executor results survive real host restart");
    Check(view["messages"]!.AsArray().Single(item => item!["id"]!.GetValue<long>() == firstMessage)!["variant"]!.GetValue<string>() == "careful", "Pinned message profile survives real host restart");
    using (var disabled = await http.PostAsJsonAsync($"/api/plugins/projects/{projectId}/development-chat/enabled", new { enabled = false }, token)) Check(disabled.IsSuccessStatusCode, "Idle dialogue plugin can be disabled");
    using (var denied = await http.GetAsync(endpoint + "?ownerId=" + workspaceId, token)) Check(denied.StatusCode == HttpStatusCode.Forbidden, "Disabled plugin direct API is blocked by host policy");
    using (var bypass = await http.PostAsJsonAsync($"/api/projects/{projectId}/tasks/{taskId}/supplements", new { requestId = Guid.NewGuid(), expectedRunId = Guid.NewGuid(), text = "Не обходить отключённый чат", source = "TaskChat" }, token))
        Check(bypass.StatusCode == HttpStatusCode.Conflict, "Legacy composer endpoint cannot bypass disabled chat package");
    await Post(http, $"/api/plugins/projects/{projectId}/development-chat/enabled", new { enabled = true });
    Check((await Read(http, "?ownerId=" + workspaceId))["messages"]!.AsArray().Count > 0, "Re-enabled package retains original dialogue history");
    await File.WriteAllTextAsync(Path.Combine(output, "coordinator-backend-result.json"), JsonSerializer.Serialize(new { passed = true, existingSession, sameSessionCoordinator = true, roleAndInboxRecovery = true, restart = true, actualIsolatedPluginHttp = true }), token);
    if (args.Contains("--coordinator-browser"))
    {
        backend.Sessions["ses_ui_coordinator"] = backend.Sessions[existingSession].DeepClone().AsObject();
        backend.Sessions["ses_ui_coordinator"]["id"] = "ses_ui_coordinator";
        backend.Sessions["ses_ui_coordinator"]["permissions"] = new JsonArray(new JsonObject { ["action"] = "*", ["resource"] = "*", ["effect"] = "ask" });
        backend.History["ses_ui_coordinator"] = new JsonArray(backend.History[existingSession].Take(2).Select(item => item?.DeepClone()).ToArray());
        using var worker = new TaskSupplementWorker(app.Services.GetRequiredService<IServiceScopeFactory>(), app.Services.GetRequiredService<TaskSupplementCoordinator>(), app.Services.GetRequiredService<ILogger<TaskSupplementWorker>>());
        await worker.StartAsync(token);
        var start = new ProcessStartInfo("node") { UseShellExecute = false };
        foreach (var arg in new[] { "tests/DevelopmentDialogueSmoke/coordinator-browser.mjs", app.Urls.Single(), output }) start.ArgumentList.Add(arg);
        using var browser = System.Diagnostics.Process.Start(start)!; await browser.WaitForExitAsync(token);
        await worker.StopAsync(token); Check(browser.ExitCode == 0, "Visible Chrome: adopted coordinator session, shared context, one composer and lost-response recovery");
    }
    if (args.Contains("--browser"))
    {
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            db.TaskSupplements.Add(new() { ProjectId = projectId, TaskId = workspaceId, RequestId = Guid.NewGuid(), Text = "Историческое сообщение без закреплённой модели", Source = "Unknown", Status = "Recorded", CreatedAt = DateTimeOffset.UtcNow, TurnId = Guid.NewGuid() });
            await db.SaveChangesAsync(token);
        }
        using var inputWorker = new TaskSupplementWorker(app.Services.GetRequiredService<IServiceScopeFactory>(), app.Services.GetRequiredService<TaskSupplementCoordinator>(), app.Services.GetRequiredService<ILogger<TaskSupplementWorker>>());
        await inputWorker.StartAsync(token);
        var start = new ProcessStartInfo("node") { UseShellExecute = false };
        foreach (var arg in new[] { "tests/DevelopmentDialogueSmoke/browser.mjs", app.Urls.Single(), projectId.ToString(), directory, taskId.ToString(), output, emptyProjectId.ToString() }) start.ArgumentList.Add(arg);
        using var browser = System.Diagnostics.Process.Start(start)!; await browser.WaitForExitAsync(token); Check(browser.ExitCode == 0, "Visible Chrome end-to-end checks");
        await inputWorker.StopAsync(token);
    }
    await app.StopAsync(token);
}
Check(await File.ReadAllTextAsync(Path.Combine(directory, "marker.txt"), token) == "baseline\n" && await Git("status", "--porcelain=v1") == "", "Controlled tests do not alter repository files/index");
await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, projectId, workspaceId, taskId, coordinatorSends = coordinator.Sends, executorSends = executor.Sends, stageSends = wire.StageCalls }), token);
Console.WriteLine("PASS: real HTTP/SQLite/plugins/workspace/coordinator/assignment/stage handoff/restart/Stop/human gates. Controlled model transport, not native tools. Evidence: " + output);

WebApplication Build()
{
    var database = Path.Combine(output, "test.db"); var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Warning);
    builder.Configuration["WorktreeRemovalQueue:DataDirectory"] = Path.Combine(output, "worktree-removal-queue");
    builder.Services.AddSessionManagement(database).AddGitWorkspaces().AddGitWorkspaceRegistry(database).AddInboxModule(database).AddTodoGraphModule(builder.Configuration, database);
    builder.Services.RemoveAll<IHostedService>(); builder.Services.AddSingleton(backend).AddSingleton<ISessionBackend>(backend).AddSingleton<ISessionTransport, Transport>();
    builder.Services.AddSingleton<IExternalSessionBackend>(backend);
    builder.Services.AddSingleton<ModuleContracts.Inbox.IInboxChoiceRequests>(roleInbox);
    builder.Services.AddSingleton(native).AddSingleton<ITextAgentSessions>(coordinator).AddSingleton<IDevelopmentExecutorAgent>(executor);
    using var logger = LoggerFactory.Create(options => options.SetMinimumLevel(LogLevel.Critical));
    var plugins = PluginCatalog.Discover(builder.Services, Path.GetFullPath(packageRoot), logger.CreateLogger("Plugins"));
    // Application workers were removed before discovery; retain the plugin's mandatory isolated lifecycle.
    var app = builder.Build(); app.MapProjectEndpoints(); app.MapProcessRunEndpoints(); app.MapRepositoryGitEndpoints(); app.MapRepositoryWorkspaceEndpoints(); app.MapRepositoryReviewEndpoints(); app.MapTaskSupplementEndpoints();
    app.MapApplicationEndpoints(); app.MapStageAutomationEndpoints(); plugins.Map(app);
    app.MapGet("/api/processes", () => Array.Empty<object>());
    app.MapPost("/_fixture/release-coordinator", () => { coordinator.BrowserHold.TrySetResult(); return Results.Ok(); });
    app.MapGet("/_fixture/coordinator-state", () => new { backend.PolicyPatches, coordinator.LastSession, coordinator.Sends, nativeSessions = backend.Sessions.Count });
    app.MapGet("/_fixture/chrome-simple", () => Results.Content("<!doctype html><html lang=ru><meta charset=utf-8><title>Простая страница стенда</title><h1>ASP.NET отвечает</h1></html>", "text/html"));
    app.MapGet("/_fixture/coordinator-ui", () => Results.Content($$"""
        <!doctype html><html lang="ru"><head><meta charset="utf-8"><style>@font-face{font-family:'Material Symbols Rounded';src:url('/fonts/material-symbols-rounded-10ecc147.woff2')}html{font-size:100%}body{margin:0;font-family:Arial,sans-serif;background:#f3f8f5}main{box-sizing:border-box;height:100dvh;padding:1rem;display:flex;flex-direction:column}tg-development-chat{flex:1;min-height:0}</style></head>
        <body><main><tg-development-chat></tg-development-chat></main><script type="module">import '/api/plugins/development-chat/assets/ui/main.js';document.querySelector('tg-development-chat').context={{JsonSerializer.Serialize(new { projectId = emptyProjectId, directory }, DevelopmentDialogGateway.Json)}};</script></body></html>
        """, "text/html"));
    app.MapGet("/api/opencode/models", () => native.ListAvailableModelsAsync(token)); app.MapGet("/api/opencode/status", () => new { state = "Connected" });
    app.MapGet("/api/inbox/entries", () => new { items = Array.Empty<object>(), sourceErrors = Array.Empty<string>(), nextNotificationsBefore = (long?)null });
    var ui = Path.GetFullPath("src/TodoGraph.Api/wwwroot"); app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(ui) });
    app.MapFallback((HttpContext context) => context.Request.Path.StartsWithSegments("/api") ? Results.NotFound() : (IResult)Results.File(Path.Combine(ui, "index.html"), "text/html")); return app;
}
async Task<JsonObject> Read(HttpClient http, string query) => (await http.GetFromJsonAsync<JsonObject>(endpoint + query, token))!;
async Task<JsonObject> Post(HttpClient http, string path, object body)
{ using var response = await http.PostAsJsonAsync(path, body, token); var text = await response.Content.ReadAsStringAsync(token); Check(response.IsSuccessStatusCode, path + " " + response.StatusCode + " " + text); return JsonNode.Parse(text)!.AsObject(); }
async Task Until(Func<Task<bool>> test) { for (var attempt = 0; attempt < 150; attempt++) { if (await test()) return; await Task.Delay(100, token); } throw new Exception("Host state did not settle in 15 seconds"); }
void Check(bool value, string message) { if (!value) throw new Exception(message); Console.WriteLine("PASS: " + message); }
async Task<string> Git(params string[] arguments)
{
    var start = new ProcessStartInfo("git") { WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var arg in arguments) start.ArgumentList.Add(arg); using var child = System.Diagnostics.Process.Start(start)!;
    var stdout = child.StandardOutput.ReadToEndAsync(token); var stderr = child.StandardError.ReadToEndAsync(token); await child.WaitForExitAsync(token);
    if (child.ExitCode != 0) throw new Exception(await stderr); return (await stdout).TrimEnd();
}
