using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text.Json;
using GitWorkspaces;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Applications;
using ModuleContracts.Inbox;
using ModuleContracts.Plugins;
using TodoGraph.Api.Applications;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.Projects;
using TodoGraph.Api.Worktrees;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Plugins.Host;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Native Windows Job proof.");
if (args.Contains("--command-admission")) { await CommandAdmissionChecks.RunAsync(); return; }
if (args is ["--public-command-admission", var admissionFixture]) { await PublicCommandAdmissionChecks.RunAsync(admissionFixture); return; }
if (args is ["--durable-worktree-guard", var ownerFixture, var callerFixture]) { await DurableWorktreeGuardChecks.RunAsync(ownerFixture, callerFixture); return; }
if (args is ["--guarded-removal", var removalFixture, var removalOwner]) { await GuardedRemovalChecks.RunAsync(removalFixture, removalOwner); return; }
if (args is ["--git-lock-repair", var lockFixture, var lockOwner]) { await GuardedRemovalChecks.RunAsync(lockFixture, lockOwner, lockRepairOnly: true); return; }
if (args is ["--local-removal-failures", var failureFixture, var failureOwner]) { await GuardedRemovalChecks.RunAsync(failureFixture, failureOwner, localFailuresOnly: true); return; }
if (args is ["--command-catalog", var commandCatalogFixture, var commandCatalogCaller]) { await CommandCatalogChecks.RunAsync(commandCatalogFixture, commandCatalogCaller); return; }
if (args is ["--command-catalog-compatibility"]) { CommandCatalogChecks.CheckCompatibility(); return; }
if (args is ["--addressed-recovery", var recoveryOwner]) { await AddressedRecoveryChecks.RunAsync(recoveryOwner); return; }
if (args is ["--addressed-recovery", var recoveryUiOwner, var recoveryUiPackage]) { await AddressedRecoveryChecks.RunAsync(recoveryUiOwner, recoveryUiPackage); return; }
if (args is ["--addressed-recovery", var recoveryUiOwner2, var recoveryUiPackage2, var recoveryUiElement]) { await AddressedRecoveryChecks.RunAsync(recoveryUiOwner2, recoveryUiPackage2, recoveryUiElement); return; }
if (args is ["--legacy-recovery-evidence", var legacyOwner]) { await LegacyRecoveryEvidenceChecks.RunAsync(legacyOwner); return; }
if (args is ["--recovery-owned-child", var recoveryRelease]) { await LegacyRecoveryEvidenceChecks.Child(recoveryRelease); return; }
if (args.Length > 0 && args[0] == "ps") { LegacyRecoveryEvidenceChecks.Docker(args); return; }
if (args.Contains("--fast-indicators")) { await WorktreeLaunchUiChecks.RunAsync(components: true, actions: true, fastIndicators: true); return; }
if (args.Contains("--observations-browser")) { await WorktreeLaunchUiChecks.RunAsync(components: true, componentBrowser: true, summaryBrowser: true, observationsBrowser: true); return; }
if (args.Contains("--summary-actions-browser")) { await WorktreeLaunchUiChecks.RunAsync(components: true, componentBrowser: true, summaryBrowser: true, summaryActionsBrowser: true); return; }
if (args.Contains("--summary-browser")) { await WorktreeLaunchUiChecks.RunAsync(components: true, componentBrowser: true, summaryBrowser: true); return; }
if (args.Contains("--actions-decision-race")) { await WorktreeLaunchUiChecks.RunAsync(components: true, actions: true, decisionRace: true); return; }
if (args.Contains("--identity-worktree")) { await WorktreeRuntimeChecks.RunAsync(identityOnly: true); return; }
if (args.Contains("--identity-actions")) { await WorktreeLaunchUiChecks.RunAsync(components: true, actions: true, identityOnly: true); return; }
if (args.Contains("--identity-browser")) { await WorktreeLaunchUiChecks.RunAsync(components: true, componentBrowser: true, actions: true, identityOnly: true); return; }
if (args.Contains("--actions-runtime")) { await WorktreeLaunchUiChecks.RunAsync(components: true, actions: true); return; }
if (args.Contains("--actions-recovery")) { await WorktreeLaunchUiChecks.RunAsync(components: true, actions: true, actionRecovery: true); return; }
if (args.Contains("--actions-shutdown")) { await WorktreeLaunchUiChecks.RunAsync(components: true, actions: true, actionShutdown: true); return; }
if (args.Contains("--actions-browser")) { await WorktreeLaunchUiChecks.RunAsync(components: true, componentBrowser: true, actions: true); return; }
if (args.Contains("--component-contract")) { ComponentContractChecks.Run(); return; }
if (args.Contains("--component-journal")) { await ComponentJournalChecks.RunAsync(); return; }
if (args.Contains("--maintenance-boundary")) { await WorktreeRuntimeChecks.RunAsync(maintenanceOnly: true); return; }
if (args.Contains("--restart-root-admission")) { await WorktreeRuntimeChecks.RunAsync(restartRootOnly: true); return; }
if (args.Contains("--components-runtime")) { await WorktreeLaunchUiChecks.RunAsync(components: true); return; }
if (args.Contains("--components-browser")) { await WorktreeLaunchUiChecks.RunAsync(components: true, componentBrowser: true); return; }
if (args.Contains("--links-browser")) { await WorktreeLaunchUiChecks.RunAsync(components: true, componentBrowser: true, linksBrowser: true); return; }
if (args.Contains("--progress-browser")) { await WorktreeLaunchUiChecks.RunAsync(progress: true); return; }
if (args.Contains("--worktree-browser")) { await WorktreeLaunchUiChecks.RunAsync(); return; }
if (args.Contains("--worktree")) { await WorktreeRuntimeChecks.RunAsync(); return; }
if (args.Contains("--no-launch-requests")) { await WorktreeRuntimeChecks.RunAsync(); return; }
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(6)); var token = deadline.Token;
var output = Path.GetFullPath(Path.Combine("artifacts", "launch-provider-runtime", Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(output);
var packages = Path.Combine(output, "plugins"); var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
foreach (var (source, id) in new[] { ("artifacts/application-launch-progress-20261126-c7a46e/application-launch", "application-launch"), ("artifacts/launch-runtime-packages-c7a46e/provider", "launch-runtime-proof") })
{
    var destination = Path.Combine(packages, id); Directory.CreateDirectory(destination);
    foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
    { var target = Path.Combine(destination, Path.GetRelativePath(source, file)); Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file, target); }
}
var profiles = new ApplicationProfileStore(Path.Combine(output, "legacy")); var settings = new Settings(); var inbox = new InboxRequests(); var checks = new List<string>();
Guid recoveryProject = default, recoveryTask = default; string? recoveryDirectory = null; int recoveryCallbacks = 0;
await using (var app = Build())
{
    await using (var scope = app.Services.CreateAsyncScope()) await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.MigrateAsync(token);
    await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()), Timeout = TimeSpan.FromMinutes(3) };
    var runtime = app.Services.GetRequiredService<TaskApplicationRuntime>(); var journal = app.Services.GetRequiredService<ApplicationLaunchAttempts>();
    var deniedWrite = await Create("reserve-write-failure");
    await using (var scope = app.Services.CreateAsyncScope())
    {
        // Deterministic mid-operation disk/write refusal: reads and all preflight checks still work.
        await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.ExecuteSqlRawAsync("""
            CREATE TRIGGER fixture_reject_reservation BEFORE INSERT ON application_launch_attempts
            WHEN NEW.ProjectId IN (SELECT Id FROM projects WHERE Name = 'reserve-write-failure')
            BEGIN SELECT RAISE(ABORT, 'owned fixture reserve write denied'); END;
            """, token);
    }
    using (var response = await http.PostAsJsonAsync(Url(deniedWrite) + "/start", new StartTaskApplicationRequest(null), token))
    {
        Console.WriteLine("Owned reservation INSERT fault: HTTP " + (int)response.StatusCode);
        Check(response.StatusCode == HttpStatusCode.ServiceUnavailable, "Pre-callback journal write refusal must return a recoverable 503, not a permanent in-memory claim");
    }
    var afterDeniedWrite = await Status(deniedWrite);
    Check(afterDeniedWrite.CanStart && !afterDeniedWrite.CanStop && Callbacks(deniedWrite) == 0 && await journal.ReadActiveAsync(deniedWrite.Project.Id, deniedWrite.Task.Id, token) is null,
        "Rejected reservation left an unowned claim or dispatched a callback");
    await using (var scope = app.Services.CreateAsyncScope()) await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.ExecuteSqlRawAsync("DROP TRIGGER fixture_reject_reservation", token);
    await Start(deniedWrite); await Owned(deniedWrite); await Stop(deniedWrite);
    checks.Add("journal insert fails after successful read/preflight: no callback, HTTP503, no phantom admission; explicit retry works after storage repair");
    var happy = await Create("happy", composition: true); var presetId = Guid.NewGuid();
    await Panel(happy.Project, presetId, happy.Port, 1);
    await File.WriteAllTextAsync(Path.Combine(happy.Task.WorktreePath!, "api.mode"), "wait", token);
    var pending = http.PostAsJsonAsync(Url(happy) + "/launch-preset", new StartApplicationPreset(presetId, 1, happy.Profile.Version), token);
    await Until(() => Callbacks(happy) == 1);
    var starting = await Status(happy);
    Check(starting.CanStop && !starting.CanStart && starting.Services[0].State == "Starting", "Pending start not reserved/visible");
    var repeated = await http.PostAsJsonAsync(Url(happy) + "/launch-preset", new StartApplicationPreset(presetId, 1, happy.Profile.Version), token);
    Check(repeated.IsSuccessStatusCode && Callbacks(happy) == 1, "Repeated pending Start invoked provider twice");
    Refuses(() => runtime.SaveProfile(happy.Project, happy.Profile), "profile change during pending callback");
    Refuses(() => runtime.BindLaunchProvider(happy.Project, "launch-runtime-proof", 1), "binding change during pending callback");
    using (var conflict = await http.PostAsJsonAsync(Url(happy) + "/start", new StartTaskApplicationRequest(["Api"]), token))
        Check(conflict.StatusCode == HttpStatusCode.Conflict, "Different composition/preset admitted while pending");
    var other = await Create("independent");
    await Start(other); await Owned(other); await Stop(other); // Must finish while happy provider remains suspended.
    Check(!pending.IsCompleted && Callbacks(happy) == 1, "Provider wait held global runtime admission");
    await File.WriteAllTextAsync(Path.Combine(happy.Task.WorktreePath!, "api.release"), "release", token);
    using (var response = await pending) Check(response.IsSuccessStatusCode, "Preset Start failed");
    var running = await Owned(happy);
    Check(running.LaunchPreset == new ApplicationPresetOrigin(presetId, "Fixture preset", 1) && running.SelectedComponents!.SequenceEqual(["Api", "Web"]), "Origin/composition snapshot lost");
    using (var readiness = await http.PostAsJsonAsync(Url(happy) + "/check-readiness", new CheckApplicationReadiness(1, happy.Profile.Version, running.InstanceId!.Value), token))
        Check(readiness.IsSuccessStatusCode && (await readiness.Content.ReadFromJsonAsync<ApplicationReadinessReport>(token))!.State == "Passed", "Actual owned HTTP readiness failed");
    settings.Disabled.Add("launch-runtime-proof");
    using (var response = await http.PostAsJsonAsync(Url(happy) + "/launch-preset", new StartApplicationPreset(presetId, 1, happy.Profile.Version), token))
        Check(response.IsSuccessStatusCode && Callbacks(happy) == 1, "Disabled provider duplicated/lost existing instance");
    await Stop(happy); settings.Disabled.Clear();
    Check(await journal.ReadActiveAsync(happy.Project.Id, happy.Task.Id, token) is null, "Known Stop did not close journal");
    checks.Add("actual preset HTTP Start/Status/owned readiness/Stop; pending idempotency/composition/profile/binding fences; unrelated start while callback suspended; cleanup after disable");

    var unavailable = await Create("unavailable"); settings.Disabled.Add("application-launch");
    await Start(unavailable);
    var waiting = await Status(unavailable);
    Check(!waiting.CanStart && !waiting.StartDisabledReason!.Contains("AInbox", StringComparison.Ordinal) && Callbacks(unavailable) == 0, "Unavailable provider bypassed guard or still depends on AInbox");
    var requestCount = inbox.Requests.Count; await Status(unavailable); await Start(unavailable);
    Check(inbox.Requests.Count == requestCount && Callbacks(unavailable) == 0, "Waiting duplicated AInbox request/callback");
    Check(requestCount == 0, "Launch created a request");
    inbox.Fail = true; var undelivered = await Status(unavailable);
    Check(!undelivered.CanStart && !undelivered.StartDisabledReason!.Contains("AInbox", StringComparison.Ordinal), "Launch depends on AInbox availability"); inbox.Fail = false;
    await Stop(unavailable); settings.Disabled.Clear();
    Check(inbox.Requests.Values.All(item => item.Request.Status == "cancelled"), "Known pre-callback cancellation left the addressed request pending");
    await Start(unavailable); await Owned(unavailable); await Stop(unavailable);
    checks.Add("host dependency disable refuses unchecked DLL callback; durable intent/request idempotency; honest AInbox transport failure; explicit cancel then fresh authorized start after re-enable");

    var partial = await Create("partial", multi: true);
    await File.WriteAllTextAsync(Path.Combine(partial.Task.WorktreePath!, "web.mode"), "throw", token);
    await Start(partial);
    var unknown = await Status(partial);
    Check(!unknown.CanStart && !unknown.StartDisabledReason!.Contains("AInbox", StringComparison.Ordinal) && inbox.Requests.Count == 0, "Unknown outcome creates a request or lost its fence");
    await Until(() => Free(partial.Port) && Free(partial.SecondPort));
    Check((await journal.ReadActiveAsync(partial.Project.Id, partial.Task.Id, token)) is { State: "Unknown", ReceivedHandles: 1 }, "Partial callback failure lost durable uncertainty/known receipt");
    var callbackCount = Callbacks(partial); await Start(partial); await Stop(partial);
    Check(Callbacks(partial) == callbackCount && await journal.ReadActiveAsync(partial.Project.Id, partial.Task.Id, token) is not null, "Unknown repeated or Stop cleared its admission");
    recoveryProject = partial.Project.Id; recoveryTask = partial.Task.Id; recoveryDirectory = partial.Task.WorktreePath; recoveryCallbacks = callbackCount;
    checks.Add("partial callback failure cleans earlier native job, retains Unknown, publishes addressed wait, no repeated callback or ordinary Stop release");

    var canceled = await Create("request-cancel"); await File.WriteAllTextAsync(Path.Combine(canceled.Task.WorktreePath!, "api.mode"), "wait", token);
    using (var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token))
    {
        var canceledStart = http.PostAsJsonAsync(Url(canceled) + "/start", new StartTaskApplicationRequest(null), cancellation.Token);
        await Until(() => File.Exists(Path.Combine(canceled.Task.WorktreePath!, "api.waiting")));
        cancellation.Cancel();
        try { using var response = await canceledStart; } catch (OperationCanceledException) { }
    }
    while ((await journal.ReadActiveAsync(canceled.Project.Id, canceled.Task.Id, token)) is not { State: "Unknown" }) await Task.Delay(30, token);
    Check(inbox.Requests.Count == 0, "Cancelled startup created a request");
    checks.Add("caller cancellation does not suppress saved unknown outcome or addressed wait publication; no native process/retry after cooperative cancellation");

    var late = await Create("late"); await File.WriteAllTextAsync(Path.Combine(late.Task.WorktreePath!, "api.mode"), "late", token);
    var lateStart = http.PostAsJsonAsync(Url(late) + "/start", new StartTaskApplicationRequest(null), token);
    await Until(() => File.Exists(Path.Combine(late.Task.WorktreePath!, "api.waiting")));
    var lateStop = http.PostAsync(Url(late) + "/stop", null, token);
    await Status(other); // Independent status remains usable during Stop/callback.
    await File.WriteAllTextAsync(Path.Combine(late.Task.WorktreePath!, "api.release"), "release", token);
    using (var response = await lateStart) Check(response.IsSuccessStatusCode, "Late Start response failed");
    using (var response = await lateStop) Check(response.IsSuccessStatusCode, "Late Stop response failed");
    await Until(() => Free(late.Port));
    Check(File.Exists(Path.Combine(late.Task.WorktreePath!, "api.created")), "Late callback did not actually return a created native handle");
    var latePid = int.Parse(await File.ReadAllTextAsync(Path.Combine(late.Task.WorktreePath!, "api.created"), token));
    await Until(() => !Alive(latePid));
    Check(Callbacks(late) == 1 && (await journal.ReadActiveAsync(late.Project.Id, late.Task.Id, token)) is { State: "Unknown" }, "Late/cancelled callback lost fence");
    checks.Add("Stop during suspended cancellation-ignoring callback; returned late handle is disposed by guarded host, native port free, no retry/global lock");

    var bad = await Create("bad-owner"); await File.WriteAllTextAsync(Path.Combine(bad.Task.WorktreePath!, "api.mode"), "bad-owner", token);
    await Start(bad); await Until(() => Free(bad.Port));
    Check(File.Exists(Path.Combine(bad.Task.WorktreePath!, "api.disposed")) && (await journal.ReadActiveAsync(bad.Project.Id, bad.Task.Id, token)) is { State: "Unknown" }, "Mismatched returned handle leaked or was accepted");
    var disposal = await Create("cleanup", multi: true); await File.WriteAllTextAsync(Path.Combine(disposal.Task.WorktreePath!, "api.mode"), "cleanup-throw", token);
    await Start(disposal); await Owned(disposal); await Stop(disposal);
    await Until(() => Free(disposal.Port) && Free(disposal.SecondPort));
    Check((await journal.ReadActiveAsync(disposal.Project.Id, disposal.Task.Id, token)) is { State: "Unknown" }, "Throwing cleanup claimed complete");
    checks.Add("owner-mismatched handle adopted for cleanup then refused; one Dispose exception does not skip other native handles, cleanup uncertainty retained");

    var portOwner = await Create("port-owner"); await Start(portOwner); await Owned(portOwner);
    var plan = runtime.PreviewPortStop(portOwner.Project, portOwner.OtherTask, [portOwner.Task.WorktreePath!]);
    Check(plan.Targets is [{ Kind: "Managed" }] && plan.Targets[0].TaskId == portOwner.Task.Id, "Provider handle absent from common port registry");
    runtime.ConfirmPortStop(portOwner.Project, portOwner.OtherTask, portOwner.OtherTask.WorktreePath, [portOwner.Task.WorktreePath!], new(plan.ConfirmationId, true));
    await Until(() => Free(portOwner.Port)); await Status(portOwner);
    Check(await journal.ReadActiveAsync(portOwner.Project.Id, portOwner.Task.Id, token) is null, "Port Stop/exited job did not retire provider journal");
    checks.Add("existing native port-stop preview/confirmation recognizes provider job in same registry; naturally exited handle cleanup retires admission");

    var shutdownKnown = await Create("shutdown-known"); await Start(shutdownKnown); await Owned(shutdownKnown);
    var shutdownLate = await Create("shutdown-late"); await File.WriteAllTextAsync(Path.Combine(shutdownLate.Task.WorktreePath!, "api.mode"), "late", token);
    var duringDispose = runtime.StartApplicationAsync(shutdownLate.Project, shutdownLate.Task, shutdownLate.Task.WorktreePath, token: token);
    await Until(() => File.Exists(Path.Combine(shutdownLate.Task.WorktreePath!, "api.waiting")));
    runtime.Dispose();
    await File.WriteAllTextAsync(Path.Combine(shutdownLate.Task.WorktreePath!, "api.release"), "release", token);
    await duringDispose;
    await Until(() => Free(shutdownKnown.Port) && Free(shutdownLate.Port));
    var shutdownPid = int.Parse(await File.ReadAllTextAsync(Path.Combine(shutdownLate.Task.WorktreePath!, "api.created"), token));
    await Until(() => !Alive(shutdownPid));
    await app.StopAsync(token);
    Check(await journal.ReadActiveAsync(shutdownKnown.Project.Id, shutdownKnown.Task.Id, token) is null, "Graceful host Stop left a known disposed instance admitted");
    Check((await journal.ReadActiveAsync(shutdownLate.Project.Id, shutdownLate.Task.Id, token)) is { State: "Unknown" }, "Shutdown silently released an in-flight callback");
    checks.Add("runtime Dispose during cancellation-ignoring callback cleans a late native handle; graceful host Stop closes known cleanup receipts, preserves in-flight uncertainty");

    async Task<TaskApplicationStatus> Status(Case item) => (await http.GetFromJsonAsync<TaskApplicationStatus>(Url(item), token))!;
    async Task Start(Case item) { using var response = await http.PostAsJsonAsync(Url(item) + "/start", new StartTaskApplicationRequest(null), token); Check(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(token)); }
    async Task Stop(Case item) { using var response = await http.PostAsync(Url(item) + "/stop", null, token); Check(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(token)); await Until(() => Free(item.Port) && (item.SecondPort == 0 || Free(item.SecondPort))); }
    async Task<TaskApplicationStatus> Owned(Case item)
    {
        TaskApplicationStatus result;
        do { result = await Status(item); if (result.Services.All(service => service.Ports.All(port => port.State == "Owned") && service.ProcessIds.Length > 0)) return result; await Task.Delay(30, token); } while (true);
    }
    async Task<Case> Create(string name, bool multi = false, bool composition = false)
    {
        var root = Path.Combine(output, name); Directory.CreateDirectory(root); await Git(root, "init", "--initial-branch=main");
        await Git(root, "config", "user.name", "Runtime fixture"); await Git(root, "config", "user.email", "fixture@example.invalid");
        await File.WriteAllTextAsync(Path.Combine(root, "fixture.txt"), "fixture", token); await Git(root, "add", "."); await Git(root, "commit", "-m", "fixture");
        var worktree = Path.Combine(output, name + "-worktree"); await Git(root, "worktree", "add", "--detach", worktree);
        var project = Project.Create(name, root); var task = project.CreateTask(name, []); task.SetWorktree(worktree, "fixture/task");
        var otherTask = project.CreateTask("Port-stop requester", []); otherTask.SetWorktree(worktree, "fixture/other");
        var port = Port(); var secondPort = multi ? Port() : 0;
        var profile = profiles.Write(project, new ApplicationProfile(multi ? [new("api", ".", "& node.exe (Join-Path $PSScriptRoot 'files/server.mjs')", [port]), new("web", ".", "& node.exe (Join-Path $PSScriptRoot 'files/server.mjs')", [secondPort])]
            : [new("api", ".", "& node.exe (Join-Path $PSScriptRoot 'files/server.mjs')", [port])])
        { StartComponents = composition ? [new("Api", []), new("Web", ["Api"])] : null,
            Files = [new("server.mjs", "import http from 'node:http'; console.log('owned fixture'); http.createServer((req,res)=>{res.writeHead(204);res.end();}).listen(Number(process.env.FIXTURE_PORT),'127.0.0.1');")] });
        await using (var scope = app.Services.CreateAsyncScope()) { var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); db.Projects.Add(project); await db.SaveChangesAsync(token); }
        runtime.BindLaunchProvider(project, "launch-runtime-proof", 0);
        return new(project, task, otherTask, profile, port, secondPort);
    }
    async Task Panel(Project project, Guid id, int port, long revision)
    {
        await using var scope = app.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        db.ProjectApplicationPanels.Add(new() { ProjectId = project.Id, Revision = revision,
            DefinitionJson = JsonSerializer.Serialize(new ApplicationPanelDefinition([new(id, "Fixture preset", ["Api", "Web"])])
                { Checks = [new(Guid.NewGuid(), "Owned HTTP", "api", "Api", port, "/", 204, 3)] }, json) }); await db.SaveChangesAsync(token);
    }
}
await using (var reopened = Build())
{
    await reopened.StartAsync(token); using var http = new HttpClient { BaseAddress = new(reopened.Urls.Single()) };
    var status = (await http.GetFromJsonAsync<TaskApplicationStatus>($"/api/projects/{recoveryProject}/tasks/{recoveryTask}/application", token))!;
    Check(!status.CanStart && !status.StartDisabledReason!.Contains("AInbox", StringComparison.Ordinal) && inbox.Requests.Count == 0 && File.ReadAllLines(Path.Combine(recoveryDirectory!, "api.callbacks")).Length + File.ReadAllLines(Path.Combine(recoveryDirectory!, "web.callbacks")).Length == recoveryCallbacks, "Restart resumed or lost the abandoned attempt or created an appeal");
    await reopened.StopAsync(token);
}
checks.Add("host reconstruction sees same saved uncertain intent and AInbox address without callback replay/fabricated ownership");
await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, checks, productionPackagesInstalled = false, serviceManagementStarted = false, ainboxTransport = "owned contract fixture, not real notification" }, json), token);
Console.WriteLine("PASS provider managed runtime/native HTTP: " + output);

WebApplication Build()
{
    var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Critical);
    builder.Services.AddTodoGraphInfrastructure(Path.Combine(output, "fixture.db")); builder.Services.AddGitWorkspaces();
    builder.Services.AddScoped<IPluginProjectContext, PluginProjectContext>(); builder.Services.AddSingleton<IPluginProjectSettings>(settings);
    builder.Services.AddSingleton<IInboxTextRequests>(inbox); builder.Services.AddSingleton(profiles); builder.Services.AddSingleton<ApplicationLaunchBindings>();
    builder.Services.AddSingleton<ApplicationLaunchAttempts>();
    builder.Services.AddSingleton(provider => new TaskApplicationRuntime(profiles, provider.GetRequiredService<ApplicationLaunchBindings>(),
        provider.GetRequiredService<IApplicationLaunchProviders>(), provider.GetRequiredService<ApplicationLaunchAttempts>()));
    builder.Services.AddHostedService(provider => provider.GetRequiredService<TaskApplicationRuntime>());
    builder.Services.AddSingleton<ProjectApplicationHandles>(); builder.Services.AddScoped<ApplicationPanelStore>(); builder.Services.AddSingleton<ApplicationReadinessService>();
    using var logger = LoggerFactory.Create(options => options.SetMinimumLevel(LogLevel.Critical));
    var catalog = PluginCatalog.Discover(builder.Services, packages, logger.CreateLogger("Plugins")); var app = builder.Build(); app.MapApplicationEndpoints(); catalog.Map(app); return app;
}
async Task Git(string directory, params string[] arguments)
{ var start = new ProcessStartInfo("git") { WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true }; foreach (var arg in arguments) start.ArgumentList.Add(arg); using var process = Process.Start(start)!; var stdout = process.StandardOutput.ReadToEndAsync(token); var stderr = process.StandardError.ReadToEndAsync(token); await process.WaitForExitAsync(token); _ = await stdout; Check(process.ExitCode == 0, await stderr); }
async Task Until(Func<bool> predicate) { while (!predicate()) await Task.Delay(30, token); }
static string Url(Case item) => $"/api/projects/{item.Project.Id}/tasks/{item.Task.Id}/application";
static int Callbacks(Case item) => Directory.GetFiles(item.Task.WorktreePath!, "*.callbacks").Sum(file => File.ReadAllLines(file).Length);
static int Port() { var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start(); var value = ((IPEndPoint)listener.LocalEndpoint).Port; listener.Stop(); return value; }
static bool Alive(int pid) { try { using var process = Process.GetProcessById(pid); return !process.HasExited; } catch (ArgumentException) { return false; } }
static bool Free(int port) { try { var listener = new TcpListener(IPAddress.Loopback, port); listener.Start(); listener.Stop(); return true; } catch (SocketException) { return false; } }
static void Refuses(Action operation, string name) { try { operation(); } catch (InvalidOperationException) { return; } throw new Exception("Accepted " + name); }
static void Check(bool value, string message) { if (!value) throw new Exception(message); }
sealed record Case(Project Project, ProjectTask Task, ProjectTask OtherTask, ApplicationProfile Profile, int Port, int SecondPort);
sealed class Settings : IPluginProjectSettings
{
    public HashSet<string> Disabled { get; } = [];
    public Task<IReadOnlySet<string>> DisabledAsync(Guid projectId, CancellationToken token) => Task.FromResult<IReadOnlySet<string>>(Disabled.ToHashSet());
    public Task SetEnabledAsync(Guid projectId, string pluginId, bool enabled, CancellationToken token) => throw new NotSupportedException();
}
sealed class InboxRequests : IInboxTextRequests
{
    public Dictionary<string, (PublishTextRequest Draft, InboxTextRequest Request)> Requests { get; } = [];
    public volatile bool Fail;
    public bool HasTask(Guid taskId) { lock (Requests) return Requests.Values.Any(item => item.Draft.Message.Contains(taskId.ToString(), StringComparison.Ordinal)); }
    public void Reply(string text)
    {
        lock (Requests)
            foreach (var key in Requests.Keys.ToArray()) { var row = Requests[key]; if (row.Request.Status == "pending") Requests[key] = (row.Draft, row.Request with { Status = "answered", Reply = new(text, "owned fixture") }); }
    }
    public Task<InboxTextRequest> PublishAsync(PublishTextRequest draft, CancellationToken token)
    {
        lock (Requests)
        {
            if (Fail) throw new IOException("Owned fixture AInbox unavailable");
            if (Requests.TryGetValue(draft.ExternalId, out var existing)) { if (existing.Draft != draft) throw new IOException("Immutable AInbox payload changed"); return Task.FromResult(existing.Request); }
            var request = new InboxTextRequest(Requests.Count + 1, draft.ExternalId, "pending", null); Requests[draft.ExternalId] = (draft, request); return Task.FromResult(request);
        }
    }
    public Task<IReadOnlyList<InboxTextRequest>> ListAsync(string status, CancellationToken token) => Task.FromResult<IReadOnlyList<InboxTextRequest>>(Requests.Values.Select(row => row.Request).Where(row => row.Status == status).ToArray());
    public Task ResolveAsync(long id, string outcome, string? message, CancellationToken token) => throw new NotSupportedException();
    public Task CancelAsync(long id, CancellationToken token)
    {
        lock (Requests) { var entry = Requests.Single(item => item.Value.Request.Id == id); Requests[entry.Key] = (entry.Value.Draft, entry.Value.Request with { Status = "cancelled" }); }
        return Task.CompletedTask;
    }
}
