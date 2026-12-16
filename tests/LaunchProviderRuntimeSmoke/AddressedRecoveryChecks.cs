using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Diagnostics;
using GitWorkspaces;
using Inbox;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Applications;
using ModuleContracts.Inbox;
using ModuleContracts.Plugins;
using TodoGraph.Api.Applications;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.Worktrees;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;
using TodoGraph.Plugins.Host;
using TodoGraph.PluginSupport;

internal static class AddressedRecoveryChecks
{
    internal static async Task RunAsync(string binary, string? uiPackage = null, string uiElement = "tg-service-management-launch-summary")
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromMinutes(3)); var token = budget.Token;
        var root = Path.GetFullPath(Path.Combine("artifacts/addressed-launch-recovery", Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(root);
        var repository = Path.Combine(root, "repository"); Directory.CreateDirectory(repository);
        await PluginGit.Required(repository, ["init", "--initial-branch=main"], token);
        await PluginGit.Required(repository, ["-c", "user.name=Recovery fixture", "-c", "user.email=fixture@example.invalid", "commit", "--allow-empty", "-m", "Own recovery baseline"], token);
        var project = Project.Create("Own legacy recovery", repository);
        await RecoveryUpgradeChecks.RunAsync(root, repository, token);
        var profiles = new ApplicationProfileStore(Path.Combine(root, "profiles"));
        profiles.Write(project, new([new("Web", ".", "throw 'Never executed'", [])]) { IndependentComponents = true, StartComponents = [new("Web", [])] });
        var package = Path.Combine(root, "plugins", "command-only-fixture"); Directory.CreateDirectory(package);
        foreach (var file in Directory.GetFiles(binary)) File.Copy(file, Path.Combine(package, Path.GetFileName(file)));
        var manifest = CommandCatalogChecks.Manifest();
        manifest["api"]!["operations"]!.AsArray().Add(JsonNode.Parse("""{"id":"legacy.check","description":"Own read-only recovery fixture","method":"GET","path":"/projects/{projectId}/recovery","context":"worktree","readOnly":true,"parameters":[{"name":"directory","location":"query","required":true,"schema":{"type":"string"}},{"name":"ownerId","location":"query","required":true,"schema":{"type":"string"}},{"name":"profileVersion","location":"query","required":true,"schema":{"type":"string"}},{"name":"component","location":"query","required":true,"schema":{"type":"string"}}],"responseSchema":{"type":"object","properties":{"contract":{"type":"string","enum":["application-launch-recovery-v1"]}}},"permissions":[]}"""));
        await File.WriteAllTextAsync(Path.Combine(package, "plugin.json"), manifest.ToJsonString(), token);
        await File.WriteAllTextAsync(Path.Combine(package, PluginInstallation.FileName), JsonSerializer.Serialize(new PluginInstallation(project.Id, "Own fixture"), new JsonSerializerOptions(JsonSerializerDefaults.Web)), token);
        var evidence = Path.Combine(root, "evidence.txt"); await File.WriteAllTextAsync(evidence, "allow-v1", token);
        var settings = new Settings(); await using var inbox = new RecoveryInboxFixture(); await inbox.StartAsync(token);
        string? uiDirectory = null;
        WebApplication Build()
        {
            var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
            builder.Configuration["Fixture:RecoveryEvidence"] = evidence;
            builder.Services.AddTodoGraphInfrastructure(Path.Combine(root, "fixture.db")); builder.Services.AddGitWorkspaces();
            builder.Services.AddSingleton(profiles); builder.Services.AddSingleton<ApplicationLaunchBindings>(); builder.Services.AddSingleton<ApplicationLaunchAttempts>();
            builder.Services.AddSingleton(services => new TaskApplicationRuntime(profiles, services.GetRequiredService<ApplicationLaunchBindings>(), services.GetRequiredService<IApplicationLaunchProviders>(), services.GetRequiredService<ApplicationLaunchAttempts>()));
            builder.Services.AddSingleton(TimeProvider.System); builder.Services.AddSingleton<ApplicationLaunchRecovery>();
            builder.Services.AddSingleton<IInboxChoiceRequests>(new AInboxChoiceRequests(inbox.Client));
            builder.Services.AddScoped<IPluginProjectContext, PluginProjectContext>(); builder.Services.AddSingleton<IPluginProjectSettings>(settings);
            using var logs = LoggerFactory.Create(options => options.ClearProviders());
            var catalog = PluginCatalog.Discover(builder.Services, Path.GetDirectoryName(package)!, logs.CreateLogger("Plugins"));
            var app = builder.Build(); catalog.Map(app);
            var routes = app.MapGroup("/api/projects/{projectId:guid}");
            routes.AddEndpointFilter(async (context, next) =>
            {
                try { return await next(context); }
                catch (InvalidOperationException error) { return Microsoft.AspNetCore.Http.Results.Conflict(new { error = error.Message }); }
                catch (HttpRequestException error) { return Microsoft.AspNetCore.Http.Results.Problem(error.Message, statusCode: 503); }
                catch (Exception error) { return Microsoft.AspNetCore.Http.Results.Problem(error.ToString(), statusCode: 500); }
            });
            routes.MapApplicationLaunchRecovery();
            if (uiPackage is not null)
            {
                if (uiElement is not ("tg-service-management-launch-summary" or "tg-application-launch-summary")) throw new ArgumentException("Select an owned summary fixture element.");
                app.MapGet("/fixture/recovery", () => Results.Content("<!doctype html><meta charset=utf-8><title>Сверка старого запуска · fixture</title><style>@font-face{font-family:'Material Symbols Rounded';src:url('/fixture/symbols.woff2')}body{font-family:Arial,sans-serif;background:#f8faf9;padding:24px;color:#18342d}h1{font-size:1.5rem}</style><h1>Сверка старого запуска · изолированная проверка</h1><p>Учебная попытка и локальный AInbox fixture. Настоящие стенды не затрагиваются.</p><" + uiElement + "></" + uiElement + "><script type=module>await import('/fixture/bundle.js');document.querySelector('" + uiElement + "').context=" + JsonSerializer.Serialize(new { projectId = project.Id, directory = uiDirectory, tree = new { path = uiDirectory, exists = true, available = true } }) + ";</script>", "text/html; charset=utf-8"));
                app.MapGet("/fixture/bundle.js", () => Results.File(Path.Combine(Path.GetFullPath(uiPackage), "ui/main.js"), "text/javascript"));
                app.MapGet("/fixture/symbols.woff2", () => Results.File(Path.GetFullPath("src/TodoGraph.WebApp/public/fonts/material-symbols-rounded-10ecc147.woff2"), "font/woff2"));
                app.MapGet("/favicon.ico", () => Results.NoContent());
                app.MapGet($"/api/projects/{project.Id}/worktree/application/indicators", () => Results.Json(new { directory = uiDirectory,
                    observedAt = DateTimeOffset.UtcNow, launchPresentation = new[] { new { component = "Web" } }, services = new[] { new { name = "Web", state = "Unknown", actions = Array.Empty<object>() } } }));
                app.MapGet($"/api/projects/{project.Id}/worktree/application", async () =>
                {
                    await using var scope = app.Services.CreateAsyncScope();
                    var row = await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().ApplicationLaunchAttempts.AsNoTracking().SingleAsync(value => value.WorktreePath == uiDirectory);
                    return Results.Json(new { directory = uiDirectory, providerId = "command-only-fixture", profileVersion = "current-fixture", bindingRevision = 1,
                        independentComponents = true, observedAt = DateTimeOffset.UtcNow, canStart = false, canStop = false,
                        launchPresentation = new[] { new { component = "Web" } }, services = new[] { new { name = "Web", state = row.State == "Completed" ? "NotStarted" : "Unknown", processIds = Array.Empty<int>(),
                            ports = Array.Empty<object>(), output = Array.Empty<string>(), canStart = false, canStop = false, actions = Array.Empty<object>() } } });
                });
                app.MapPost("/fixture/synchronize", async () => { await app.Services.GetRequiredService<ApplicationLaunchRecovery>().SynchronizeAsync(CancellationToken.None); return Results.NoContent(); });
            }
            return app;
        }
        await using var first = Build();
        await using (var scope = first.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); await db.Database.MigrateAsync(token);
            db.Projects.Add(project); db.ProjectApplicationLaunchBindings.Add(new() { ProjectId = project.Id, PluginId = "command-only-fixture", Revision = 1 }); await db.SaveChangesAsync(token);
        }
        await first.StartAsync(token); using var http = new HttpClient { BaseAddress = new(first.Urls.Single()) };
        var delivered = TaskApplicationAgentAccess.Describe(first.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>(), project.Id, Guid.NewGuid());
        Require(delivered.Contains($"/api/projects/{project.Id}/worktree/application/recovery") && delivered.Contains("MUST NOT answer close") &&
            delivered.Contains("expectedRevision") && delivered.Contains("No automatic check or human reply"), "Actual task-agent description omitted addressed recovery boundaries");
        var recovery = first.Services.GetRequiredService<ApplicationLaunchRecovery>();
        string Route(Guid id, string action) => $"/api/projects/{project.Id}/worktree/application/recovery/{id}/{action}";
        async Task<ApplicationLaunchAttemptRecord> Seed(string name, bool currentRuntime = false)
        {
            var directory = Path.Combine(root, "linked-" + name); await PluginGit.Required(repository, ["worktree", "add", "--no-track", "-b", "fixture/" + name, directory], token);
            var workspace = RepositoryWorkspace.Create(project.Id, repository, directory, RepositoryWorkspaceService.Scope(repository, directory), "fixture/" + name);
            var owner = workspace.Id; var service = new ApplicationServiceLaunchRequest(project.Id, owner, "Own abandoned claim", directory, "old-profile", "Web", ".", "never-run.ps1", [], ["Web"]) { ComponentName = "Web" };
            var row = new ApplicationLaunchAttemptRecord { Id = Guid.NewGuid(), ProjectId = project.Id, TaskId = owner, RuntimeId = Guid.NewGuid(), PluginId = "command-only-fixture", BindingRevision = 1,
                ProfileVersion = service.ProfileVersion, WorktreePath = directory, ComponentKey = "Web", IntentJson = JsonSerializer.Serialize(new ApplicationLaunchIntent([service], null), new JsonSerializerOptions(JsonSerializerDefaults.Web)),
                State = "Managed", ReceivedHandles = 1, Revision = 3, Error = "Original fixture history preserved", CreatedAt = DateTimeOffset.UtcNow, UpdatedAt = DateTimeOffset.UtcNow };
            await using var scope = first.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); db.RepositoryWorkspaces.Add(workspace);
            if (!currentRuntime) db.ApplicationLaunchAttempts.Add(row);
            await db.SaveChangesAsync(token);
            if (currentRuntime)
            {
                await first.Services.GetRequiredService<ApplicationLaunchAttempts>().ReserveComponentAsync(row.PluginId, row.BindingRevision,
                    new([service], null), row.Id, token);
                return await Stored(row.Id);
            }
            return row;
        }
        async Task<ApplicationLaunchAttemptRecord> Stored(Guid id)
        { await using var scope = first.Services.CreateAsyncScope(); return await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().ApplicationLaunchAttempts.AsNoTracking().SingleAsync(row => row.Id == id, token); }
        async Task<ApplicationLaunchRecoveryView> Check(ApplicationLaunchAttemptRecord row, HttpClient? client = null)
        {
            using var reply = await (client ?? http).PostAsJsonAsync(Route(row.Id, "check"), new CheckApplicationLaunchRecovery(Guid.NewGuid(), (await Stored(row.Id)).Revision), token);
            Require(reply.IsSuccessStatusCode, "Check failed: " + await reply.Content.ReadAsStringAsync(token));
            return (await reply.Content.ReadFromJsonAsync<ApplicationLaunchRecoveryView>(token))!;
        }
        ApplicationLaunchRecoveryState State(ApplicationLaunchAttemptRecord row) => JsonSerializer.Deserialize<ApplicationLaunchRecoveryState>(row.RecoveryJson!, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        async Task<ApplicationLaunchRecoveryView> Read(ApplicationLaunchAttemptRecord row, HttpClient? client = null)
        {
            var list = await (client ?? http).GetFromJsonAsync<ApplicationLaunchRecoveryView[]>($"/api/projects/{project.Id}/worktree/application/recovery?directory={Uri.EscapeDataString(row.WorktreePath)}", token);
            return list!.Single(item => item.OperationId == row.Id);
        }
        var owned = await Seed("current-runtime", currentRuntime: true);
        var ownedView = await Read(owned);
        Require(!ownedView.CanCheck, "A current-runtime reservation offered abandoned recovery");
        using (var refused = await http.PostAsJsonAsync(Route(owned.Id, "check"), new CheckApplicationLaunchRecovery(Guid.NewGuid(), owned.Revision), token))
            Require(refused.StatusCode == HttpStatusCode.Conflict && (await Stored(owned.Id)).RecoveryJson is null && !File.Exists(evidence + ".reads") && inbox.Items.IsEmpty,
                "Current-runtime recovery reached evidence/Inbox or changed original reservation");
        await first.Services.GetRequiredService<ApplicationLaunchAttempts>().CompleteCleanupAsync(new(project.Id, owned.TaskId, owned.Id, owned.Revision), token);
        var original = await Seed("close");
        using (var stale = await http.PostAsJsonAsync(Route(original.Id, "check"), new CheckApplicationLaunchRecovery(Guid.NewGuid(), original.Revision - 1), token))
            Require(stale.StatusCode == HttpStatusCode.Conflict && (await Stored(original.Id)).RecoveryJson is null && !File.Exists(evidence + ".reads"), "Stale revision reached read-only owner or wrote recovery");
        await using (var scope = first.Services.CreateAsyncScope())
        {
            var workspace = await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().RepositoryWorkspaces.SingleAsync(row => row.Id == original.TaskId, token);
            var restored = await first.Services.GetRequiredService<TaskApplicationRuntime>().GetComponentApplicationAsync(project, workspace, original.WorktreePath, token);
            Require(restored.Services.Single().State == "Unknown", "Fixture did not restore actual prior-runtime Unknown projection");
        }
        var checkedRow = await Check(original);
        Require(checkedRow.Recovery?.State == "AwaitingDelivery" && (await Stored(original.Id)).State == "Managed", "Read-only check released claim before decision");
        inbox.LosePublish = true; await recovery.SynchronizeAsync(token); var delivery = State(await Stored(original.Id));
        Require(delivery.DeliveryError is not null && inbox.Items.Count == 1, "Lost publish not preserved");
        await recovery.SynchronizeAsync(token); var ready = await Read(original);
        Require(ready.Recovery?.InboxId > 0 && inbox.Items.Count == 1, "Stable external address was not reused");
        using (var staleReply = await http.PostAsJsonAsync(Route(original.Id, "reply"), new ReplyApplicationLaunchRecovery(ready.Recovery!.DecisionId, ready.Revision - 1, "close"), token))
            Require(staleReply.StatusCode == HttpStatusCode.Conflict && inbox.Items.Single().Value.Item.Reply is null, "Stale revision answered the addressed Inbox request");
        inbox.LoseReply = true;
        using (var lost = await http.PostAsJsonAsync(Route(original.Id, "reply"), new ReplyApplicationLaunchRecovery(ready.Recovery!.DecisionId, ready.Revision, "close"), token))
            Require(!lost.IsSuccessStatusCode && (await Stored(original.Id)).State == "Managed", "Lost reply falsely completed claim");
        await recovery.SynchronizeAsync(token); await recovery.SynchronizeAsync(token);
        var completed = await Stored(original.Id);
        Require(completed.State == "Completed" && completed.IntentJson == original.IntentJson && completed.RuntimeId == original.RuntimeId && completed.Error == original.Error && !completed.RecoveryPending, "Original history/runtime identity was overwritten or claim not closed exactly once");
        Require(inbox.Items.Single().Value.Item.Status == "applied", "AInbox resolution not synchronized");
        Require(first.Services.GetRequiredService<TaskApplicationRuntime>().RunningInstances(project.Id).Length == 0 &&
            (await first.Services.GetRequiredService<TaskApplicationRuntime>().ReadLaunchSelectionAsync(project.Id, token)).ChangeDisabledReason is null,
            "Closed abandoned row still pins old in-memory registry or binding admission");
        var changed = await Seed("changed"); await Check(changed); await recovery.SynchronizeAsync(token);
        var assessment = await Read(changed); inbox.TelegramReply(assessment.Recovery!.InboxId!.Value, "close"); await File.WriteAllTextAsync(evidence, "allow-v2", token);
        await recovery.SynchronizeAsync(token); await recovery.SynchronizeAsync(token);
        Require((await Stored(changed.Id)).State == "Managed" && State(await Stored(changed.Id)).State == "Changed", "Changed evidence applied old consent");
        var retry = await Check(changed); Require(retry.Recovery!.PreviousDecisions?.Single().DecisionId == assessment.Recovery.DecisionId, "Previous decision address lost on explicit recheck");
        await recovery.SynchronizeAsync(token); var deferred = await Read(changed); inbox.TelegramReply(deferred.Recovery!.InboxId!.Value, "defer");
        await recovery.SynchronizeAsync(token); await recovery.SynchronizeAsync(token); Require(State(await Stored(changed.Id)).State == "Deferred" && (await Stored(changed.Id)).State == "Managed", "Defer released claim");
        var disabled = await Seed("disabled"); await Check(disabled); await recovery.SynchronizeAsync(token); var beforeDisable = await Read(disabled);
        inbox.TelegramReply(beforeDisable.Recovery!.InboxId!.Value, "close"); settings.Disabled = true;
        await recovery.SynchronizeAsync(token); await recovery.SynchronizeAsync(token); settings.Disabled = false;
        Require((await Stored(disabled.Id)).State == "Managed" && State(await Stored(disabled.Id)).State == "Changed", "Disabled owner bypassed or old answer silently retried");
        var deny = await Seed("deny"); await File.WriteAllTextAsync(evidence, "deny", token); await Check(deny); await recovery.SynchronizeAsync(token);
        var denied = await Read(deny); Require(denied.Recovery?.Fingerprint is null && (await Stored(deny.Id)).State == "Managed", "Unconfirmed resource treated as absent");
        using (var refused = await http.PostAsJsonAsync(Route(deny.Id, "reply"), new ReplyApplicationLaunchRecovery(denied.Recovery!.DecisionId, denied.Revision, "close"), token)) Require(refused.StatusCode == HttpStatusCode.Conflict, "Blocked request allowed close");
        inbox.TelegramReply(denied.Recovery!.InboxId!.Value, "cancel"); await recovery.SynchronizeAsync(token); await recovery.SynchronizeAsync(token);
        Require(State(await Stored(deny.Id)).State == "Cancelled" && (await Stored(deny.Id)).State == "Managed", "Cancel released original claim");
        await File.WriteAllTextAsync(evidence, "allow-v3", token);
        var cas = await Seed("cas"); await File.WriteAllTextAsync(evidence + ".hold", "own", token);
        var casCheck = http.PostAsJsonAsync(Route(cas.Id, "check"), new CheckApplicationLaunchRecovery(Guid.NewGuid(), cas.Revision), token);
        while (!File.Exists(evidence + ".entered")) await Task.Delay(20, token);
        var beforeCas = await Stored(cas.Id);
        await using (var scope = first.Services.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE application_launch_attempts SET Revision = Revision + 1 WHERE Id = {cas.Id}", token);
        File.Delete(evidence + ".hold");
        using (var refused = await casCheck)
            Require(refused.StatusCode == HttpStatusCode.Conflict && (await Stored(cas.Id)).RecoveryJson == beforeCas.RecoveryJson && (await Stored(cas.Id)).State == cas.State,
                "Evidence completion overwrote an intervening journal revision");
        File.Delete(evidence + ".entered");
        await recovery.SynchronizeAsync(token); await recovery.SynchronizeAsync(token);
        var recoveredCas = await Read(cas);
        Require(recoveredCas.Recovery?.State == "AwaitingDecision", "Worker could not reconcile original Checking state after stale CAS");
        inbox.TelegramReply(recoveredCas.Recovery!.InboxId!.Value, "cancel"); await recovery.SynchronizeAsync(token); await recovery.SynchronizeAsync(token);
        if (uiPackage is not null)
        {
            var browser = await Seed("browser"); uiDirectory = browser.WorktreePath;
            var script = new ProcessStartInfo("node") { UseShellExecute = false, CreateNoWindow = true };
            script.ArgumentList.Add("tests/LaunchProviderRuntimeSmoke/recovery-chrome.mjs"); script.ArgumentList.Add(first.Urls.Single()); script.ArgumentList.Add(Path.Combine(root, "chrome")); script.ArgumentList.Add(uiElement);
            using var child = Process.Start(script)!; await child.WaitForExitAsync(token); Require(child.ExitCode == 0, "Visible Chrome recovery scenario failed");
            Require((await Stored(browser.Id)).State == "Completed", "UI confirmation did not complete only own fixture claim");
        }
        var held = await Seed("held"); var competing = await Seed("competing"); await File.WriteAllTextAsync(evidence + ".hold", "own", token);
        var waiting = Check(held);
        while (!File.Exists(evidence + ".entered")) await Task.Delay(20, token);
        using (var refused = await http.PostAsJsonAsync(Route(competing.Id, "check"), new CheckApplicationLaunchRecovery(Guid.NewGuid(), competing.Revision), token))
            Require(refused.StatusCode == HttpStatusCode.Conflict && (await Stored(competing.Id)).RecoveryJson is null, "Shared API limit admitted waiting work before side effects");
        await recovery.SynchronizeAsync(token); File.Delete(evidence + ".hold"); await waiting;
        using (var crossSite = new HttpRequestMessage(HttpMethod.Post, Route(competing.Id, "check")) { Content = JsonContent.Create(new CheckApplicationLaunchRecovery(Guid.NewGuid(), competing.Revision)) })
        { crossSite.Headers.Add("Origin", "http://example.invalid"); using var refused = await http.SendAsync(crossSite, token); Require(refused.StatusCode == HttpStatusCode.Forbidden, "Cross-origin recovery accepted"); }
        await recovery.SynchronizeAsync(token); var restartPending = await Read(held); inbox.TelegramReply(restartPending.Recovery!.InboxId!.Value, "close");
        await first.StopAsync(token);
        await using (var restarted = Build())
        {
            await restarted.StartAsync(token); var current = restarted.Services.GetRequiredService<ApplicationLaunchRecovery>();
            await current.SynchronizeAsync(token); await current.SynchronizeAsync(token);
            Require((await Stored(held.Id)).State == "Completed", "Restart lost addressed consent or required native replay");
            await restarted.StopAsync(token);
        }
        Require(!Directory.Exists(Path.Combine(root, "receipts")), "Recovery dispatched a native start/stop fixture command");
        await File.WriteAllTextAsync(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new { passed = true, actualPrivateOwnerPublicRead = true, actualSqliteHttpAInboxClient = true,
            originalUuidIntentRuntimeHistoryPreserved = true, lostPublishAndReplyNoDuplicate = true, changedEvidenceRejected = true, disabledRefused = true,
            priorSchemaUpgradePreservesOriginalClaim = true, currentRuntimeAndStaleRevisionRefusedBeforeEvidence = true, interveningRevisionCasPreserved = true,
            deferCancelRetainClaim = true, boundedOneActiveZeroQueue = true, restartReplyAppliedExactly = true, nativeStartStopCalls = 0, productionTouched = false }), token);
        Console.WriteLine("PASS addressed original launch recovery / private public-read owner / SQLite / AInbox HTTP / restart / no native commands: " + root);
    }
    private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
    private sealed class Settings : IPluginProjectSettings
    {
        internal bool Disabled;
        public Task<IReadOnlySet<string>> DisabledAsync(Guid projectId, CancellationToken token) => Task.FromResult<IReadOnlySet<string>>(Disabled ? new HashSet<string> { "command-only-fixture" } : new HashSet<string>());
        public Task SetEnabledAsync(Guid projectId, string pluginId, bool enabled, CancellationToken token) { Disabled = !enabled; return Task.CompletedTask; }
    }
}
