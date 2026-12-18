using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using GitWorkspaces;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Applications;
using ModuleContracts.Plugins;
using TodoGraph.Api.Applications;
using TodoGraph.Api.Worktrees;
using TodoGraph.Domain.Projects;
using TodoGraph.Infrastructure;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Plugins.Host;
using TodoGraph.PluginSupport;

internal static class GuardedRemovalChecks
{
    private const string Owner = "mutation-owner", Consumer = "git-worktrees";
    internal static async Task RunAsync(string removalBinary, string ownerBinary, bool lockRepairOnly = false, bool localFailuresOnly = false)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromMinutes(5)); var token = budget.Token;
        var root = Path.GetFullPath(Path.Combine("artifacts/guarded-worktree-removal", Guid.NewGuid().ToString("N")));
        var repository = Path.Combine(root, "own repository"); Directory.CreateDirectory(repository);
        await Git(repository, "init", "--initial-branch=main");
        await Git(repository, "-c", "user.name=Removal fixture", "-c", "user.email=fixture@example.invalid", "commit", "--allow-empty", "-m", "Own baseline");
        var common = Path.Combine(repository, ".git"); var head = await Git(repository, "rev-parse", "HEAD");
        var markers = Path.Combine(root, "markers"); Directory.CreateDirectory(markers);
        File.WriteAllText(Path.Combine(markers, "intent.txt"), "own guard worker");
        var project = Project.Create("Own guarded removals", repository);
        var packages = Path.Combine(root, "plugins"); Copy(removalBinary, Path.Combine(packages, Consumer)); Copy(ownerBinary, Path.Combine(packages, Owner));
        var ownerManifest = Path.Combine(packages, Owner, "plugin.json");
        File.WriteAllText(ownerManifest, JsonSerializer.Serialize(new { id = Owner, name = "Own guard", version = "1.0.0", apiVersion = 1, assembly = "RuntimeFixture.dll", runtimeMode = "isolated-v1", exports = new[] { IPluginWorktreeMutationGuard.ContractId }, contributions = Array.Empty<object>() }));
        // The reused generic fixture worker has a fixed own ProjectId; keep it outside this project's ownership.
        // Its early ownership refusal is intentional; the actual removal worker belongs to the project below.
        foreach (var id in new[] { Consumer, Owner }) File.WriteAllText(Path.Combine(packages, id, PluginInstallation.FileName), JsonSerializer.Serialize(new PluginInstallation(project.Id, "Own guarded-removal project"), new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        var settings = new Settings(); var profiles = new ApplicationProfileStore(Path.Combine(root, "profiles"));
        var profile = profiles.Write(project, new([new("Web", ".", "throw 'Never executed'", [])]));
        WebApplication Build()
        {
            var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
            builder.Configuration["Plugins:DataDirectory"] = Path.Combine(root, "data");
            builder.Configuration["WorktreeRemovalQueue:DataDirectory"] = Path.Combine(root, "queue");
            builder.Configuration["Fixture:MutationMarkers"] = markers;
            builder.Services.AddTodoGraphInfrastructure(Path.Combine(root, "fixture.db")); builder.Services.AddGitWorkspaces();
            builder.Services.AddSingleton(profiles); builder.Services.AddSingleton<ApplicationLaunchBindings>(); builder.Services.AddSingleton<ApplicationLaunchAttempts>();
            builder.Services.AddSingleton(provider => new TaskApplicationRuntime(profiles, provider.GetRequiredService<ApplicationLaunchBindings>(), attempts: provider.GetRequiredService<ApplicationLaunchAttempts>()));
            builder.Services.AddScoped<IPluginProjectContext, PluginProjectContext>(); builder.Services.AddSingleton<IPluginProjectSettings>(settings);
            builder.Services.AddScoped<IWorktreeMutationAdmission, WorktreeMutationAdmission>();
            using var logs = LoggerFactory.Create(options => options.ClearProviders());
            var catalog = PluginCatalog.Discover(builder.Services, packages, logs.CreateLogger("Plugins")); var app = builder.Build(); catalog.Map(app); return app;
        }
        async Task<JsonObject> Request(string name, bool permanent = false, bool archive = false, bool missing = false, string guard = "normal")
        {
            var directory = Path.Combine(root, name); var branch = "fixture/" + name;
            await Git(repository, "worktree", "add", "--no-track", "-b", branch, directory);
            if (permanent || archive) File.WriteAllText(Path.Combine(directory, "own-untracked.txt"), "save for archive, explicit own permanent fixture otherwise");
            if (missing) Directory.Move(directory, directory + "-relocated");
            var id = Guid.NewGuid(); File.WriteAllText(Path.Combine(markers, id.ToString("N") + ".mode"), guard);
            return new() { ["requestId"] = id.ToString(), ["directory"] = directory, ["expectedHead"] = head, ["expectedBranch"] = branch,
                ["permanent"] = permanent, ["archiveWorktree"] = archive, ["cleanupMissing"] = missing };
        }
        string Mark(JsonObject request, string suffix) => Path.Combine(markers, Guid.Parse(request["requestId"]!.GetValue<string>()).ToString("N") + suffix);
        string DirectoryOf(JsonObject request) => request["directory"]!.GetValue<string>();
        async Task<JsonObject> QueueItem(HttpClient http, JsonObject request)
        {
            var json = await http.GetFromJsonAsync<JsonObject>($"/api/plugins/{Consumer}/projects/{project.Id}/removal-queue", token) ?? throw new Exception("Empty removal queue");
            return json["items"]!.AsArray().Select(value => value!.AsObject()).Single(value => value["requestId"]!.GetValue<string>() == request["requestId"]!.GetValue<string>());
        }
        async Task<JsonObject> Finished(HttpClient http, JsonObject request)
        {
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(token); wait.CancelAfter(TimeSpan.FromSeconds(45));
            while (true)
            {
                var item = await QueueItem(http, request);
                if (item["state"]!.GetValue<string>() is not ("Waiting" or "Running")) return item;
                await Task.Delay(50, wait.Token);
            }
        }
        async Task Enqueue(HttpClient http, JsonObject request)
        {
            using var reply = await http.PostAsJsonAsync($"/api/plugins/{Consumer}/projects/{project.Id}/removal-queue", request, token);
            Check(reply.IsSuccessStatusCode, "Enqueue failed: " + await reply.Content.ReadAsStringAsync(token));
        }
        await using var app = Build();
        await using (var scope = app.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); await db.Database.MigrateAsync(token);
            db.Projects.Add(project); db.ProjectApplicationLaunchBindings.Add(new() { ProjectId = project.Id, PluginId = Owner, Revision = 1 }); await db.SaveChangesAsync(token);
        }
        await app.StartAsync(token); using var client = new HttpClient { BaseAddress = new(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(45) };
        var plugins = app.Services.GetRequiredService<IsolatedPluginRuntime>(); var runtime = app.Services.GetRequiredService<TaskApplicationRuntime>();
        Check(plugins.Read(Consumer)?.State == "Running" && plugins.Read(Owner)?.State == "Running", "Actual packages failed startup: " + await client.GetStringAsync("/api/plugins", token));
        var bindings = app.Services.GetRequiredService<ApplicationLaunchBindings>();
        try
        {
            if (lockRepairOnly) { await LockRepairChecks(); return; }
            if (localFailuresOnly) { await LocalFailureChecks(); return; }
            var held = await Request("held-normal", guard: "hold-enter"); await Enqueue(client, held);
            await Until(() => File.Exists(Mark(held, ".entered")), token);
            Check(Directory.Exists(DirectoryOf(held)) && bindings.Read(project.Id).WorktreeGuardContract is null, "Enqueue/guard acquisition deleted files or fabricated first-launch pin");
            Check(Refused(() => runtime.SaveProfile(project, profile)) && Refused(() => { using var lease = PluginGit.Lease(common); }), "Host project/repository admissions were not held during owner acquisition");
            File.WriteAllText(Mark(held, ".release"), "own release");
            Check((await Finished(client, held))["state"]!.GetValue<string>() == "Completed" && !Directory.Exists(DirectoryOf(held)), "Actual normal worker did not remove own worktree");
            using (var replay = await client.PostAsJsonAsync($"/api/plugins/{Consumer}/projects/{project.Id}/remove", held, token))
                Check(replay.IsSuccessStatusCode && !Directory.Exists(DirectoryOf(held)), "Original receipt could not be reconciled after successful removal");

            // Same supported host preparation path pins the contract WITHOUT starting an application.
            using (runtime.BeginCommandDispatch(project, Guid.NewGuid(), Owner, profile.Version, 1, IPluginWorktreeMutationGuard.ContractId, token)) { }
            var pinned = bindings.Read(project.Id); Check(pinned.WorktreeGuardContract == IPluginWorktreeMutationGuard.ContractId, "Expected durable pin absent");
            foreach (var mode in new[] { "permanent", "archive", "missing" })
            {
                var request = await Request(mode, permanent: mode == "permanent", archive: mode == "archive", missing: mode == "missing");
                await Enqueue(client, request); var result = await Finished(client, request);
                Check(result["state"]!.GetValue<string>() == "Completed", "Actual " + mode + " failed: " + result);
                Check(File.Exists(Mark(request, ".entered")) && File.Exists(Mark(request, ".scope-disposed")), "Actual " + mode + " bypassed native owner guard");
                Check(!Directory.Exists(DirectoryOf(request)) && await Git(repository, "rev-parse", "refs/heads/" + request["expectedBranch"]!.GetValue<string>()) == head, "Removal lost branch/history");
                if (mode == "archive") Check(result["archive"]?["archives"]?.AsArray().Count == 1, "Archive removal did not preserve its ZIP");
                if (mode == "missing") Check(Directory.Exists(DirectoryOf(request) + "-relocated"), "Missing cleanup touched the relocated own worktree");
            }
            var disabled = await Request("disabled-during-enter", guard: "hold-enter"); await Enqueue(client, disabled);
            await Until(() => File.Exists(Mark(disabled, ".entered")), token); await settings.SetEnabledAsync(project.Id, Owner, false, token);
            File.WriteAllText(Mark(disabled, ".release"), "own disabled release");
            var disabledResult = await Finished(client, disabled);
            Check(disabledResult["state"]!.GetValue<string>() == "Failed" && Directory.Exists(DirectoryOf(disabled)) && bindings.Read(project.Id) == pinned, "Disable during acquisition did not preserve a known pre-callback refusal: " + disabledResult);
            await settings.SetEnabledAsync(project.Id, Owner, true, token);

            var cleanup = await Request("cleanup-held", guard: "hold-dispose"); await Enqueue(client, cleanup);
            await Until(() => File.Exists(Mark(cleanup, ".lease-disposing")), token);
            Check(!Directory.Exists(DirectoryOf(cleanup)) && (await QueueItem(client, cleanup))["state"]!.GetValue<string>() == "Running", "Worker completed before guard cleanup");
            var published = false;
            try { await plugins.ReloadAsync(Consumer, plugins.Read(Consumer)!.Version, _ => { published = true; return Task.CompletedTask; }, TimeSpan.FromMilliseconds(150), token); throw new Exception("Actual consumer was unloaded during cleanup"); }
            catch (OperationCanceledException) { }
            Check(!published, "Actual removal cleanup permitted publication");
            File.WriteAllText(Mark(cleanup, ".release"), "own cleanup release");
            Check((await Finished(client, cleanup))["state"]!.GetValue<string>() == "Completed", "Delayed cleanup did not complete original request");

            await app.StopAsync(token);
            Directory.Move(Path.Combine(packages, Owner), Path.Combine(root, "own-owner-unavailable"));
            await using (var restart = Build())
            {
                await restart.StartAsync(token); using var restartedHttp = new HttpClient { BaseAddress = new(restart.Urls.Single()) };
                var denied = await Request("missing-owner-after-restart"); await Enqueue(restartedHttp, denied);
                Check((await Finished(restartedHttp, denied))["state"]!.GetValue<string>() == "Failed" && Directory.Exists(DirectoryOf(denied)) && restart.Services.GetRequiredService<ApplicationLaunchBindings>().Read(project.Id) == pinned, "Restart/missing owner cleared requirement or reached deletion");
                await restart.StopAsync(token);
            }
            await File.WriteAllTextAsync(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new
            {
                passed = true, actualPrivateGitWorktreesWorker = true, actualHostSqliteGitPolicy = true,
                normalPermanentArchiveMissing = true, sharedRepositoryAndProjectAdmission = true, selectedGuardBeforeFirstPin = true,
                originalReceiptReconciliation = true, guardedCleanupAndConsumerDrain = true, disabledDuringAcquisitionNoEffect = true,
                durableMissingOwnerAfterRestartNoEffect = true, branchHistoryPreserved = true, realServiceManagementStarted = false,
                realAInboxDecision = false, installed = false
            }), token);
            Console.WriteLine("PASS actual guarded removal/private worker/SQLite/Git/4modes/restart: " + root);
        }
        finally
        {
            foreach (var file in Directory.GetFiles(markers, "*.mode")) File.WriteAllText(file[..^".mode".Length] + ".release", "own final cleanup");
            await app.StopAsync(token);
        }
        Task<string> Git(string directory, params string[] args) => PluginGit.Required(directory, args, token);
        async Task LocalFailureChecks()
        {
            Check(app.Services.GetService<ModuleContracts.Inbox.IInboxChoiceRequests>() is null, "Local failure fixture must not register an AInbox service");
            var prefix = $"/api/plugins/{Consumer}/projects/{project.Id}/removal-queue";
            async Task<JsonObject> Post(HttpClient http, string path, object payload)
            {
                using var response = await http.PostAsJsonAsync(path, payload, token);
                var text = await response.Content.ReadAsStringAsync(token);
                Check(response.IsSuccessStatusCode, path + ": " + text); return JsonNode.Parse(text)!.AsObject();
            }
            async Task Denied(HttpClient http, string path, object payload, int status = 409)
            { using var response = await http.PostAsJsonAsync(path, payload, token); Check((int)response.StatusCode == status, "Expected local refusal: " + await response.Content.ReadAsStringAsync(token)); }
            async Task<JsonObject> Ready(HttpClient http, JsonObject request)
            {
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(token); wait.CancelAfter(TimeSpan.FromSeconds(35));
                while (true) { var item = await QueueItem(http, request); if (item["recovery"]?["state"]?.GetValue<string>() == "AwaitingDecision") return item; await Task.Delay(50, wait.Token); }
            }
            var pre = await Request("local-pre", permanent: true); var admin = await Git(DirectoryOf(pre), "rev-parse", "--path-format=absolute", "--git-dir");
            var gitLock = Path.Combine(admin, "index.lock"); File.WriteAllText(gitLock, "owned fixture only"); await Enqueue(client, pre);
            var preResult = await Finished(client, pre);
            Check(preResult["state"]!.GetValue<string>() == "Deferred" && preResult["archive"]!["canRetry"]!.GetValue<bool>() && preResult["archive"]!["inboxId"] is null, "Pre-delete failure required AInbox");
            await Post(client, prefix + "/" + pre["requestId"]!.GetValue<string>() + "/cancel", new { requestId = Guid.NewGuid() }); File.Delete(gitLock);

            var incomplete = await Request("local-incomplete", archive: true); incomplete["archiveWorktree"] = false; incomplete["archiveUnavailable"] = true;
            var incompleteDirectory = DirectoryOf(incomplete); File.Move(Path.Combine(incompleteDirectory, ".git"), Path.Combine(root, "own-incomplete-gitfile"));
            var unreadable = Path.Combine(incompleteDirectory, "own-untracked.txt");
            using (var held = new FileStream(unreadable, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                await Enqueue(client, incomplete); var paused = await Finished(client, incomplete);
                Check(paused["state"]!.GetValue<string>() == "AwaitingDecision" && paused["archive"]!["localDecision"]!.GetValue<bool>() && paused["archive"]!["inboxId"] is null && paused["archive"]!["mutationId"] is null && File.Exists(unreadable), "Incomplete archive inferred loss consent or required AInbox: " + paused);
                var choicePath = prefix + "/" + incomplete["requestId"]!.GetValue<string>() + "/decision";
                var choiceId = paused["archive"]!["decisionId"]!.GetValue<Guid>();
                await Denied(client, choicePath, new { requestId = Guid.NewGuid(), decisionId = Guid.NewGuid(), optionId = "delete-rest" });
                await Post(client, choicePath, new { requestId = Guid.NewGuid(), decisionId = choiceId, optionId = "delete-rest" });
                var partialResult = await Finished(client, incomplete);
                Check(partialResult["archive"]!["deletionStarted"]!.GetValue<bool>() && partialResult["archive"]!["localRetry"]!.GetValue<bool>(), "Explicit local incomplete-archive consent was not preserved");
                await Post(client, prefix + "/" + incomplete["requestId"]!.GetValue<string>() + "/cancel", new { requestId = Guid.NewGuid() });
            }
            Check(File.Exists(unreadable), "Cancellation lost remaining unarchived bytes");

            // Read sharing permits a complete ZIP but denies File.Delete on Windows.
            var partial = await Request("local-partial", archive: true); var directory = DirectoryOf(partial);
            var heldPath = Path.Combine(directory, "own-untracked.txt");
            using (var held = new FileStream(heldPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                await Enqueue(client, partial); var failed = await Finished(client, partial);
                Check(failed["state"]!.GetValue<string>() == "Deferred" && failed["archive"]!["localRetry"]!.GetValue<bool>() && failed["archive"]!["inboxId"] is null && failed["archive"]!["decisionKind"]!.GetValue<string>() == "partial", "Confirmed archive partial did not offer local retry: " + failed);
                var id = partial["requestId"]!.GetValue<string>(); var retry = prefix + "/" + id + "/retry"; var command = new { requestId = Guid.NewGuid() };
                await settings.SetEnabledAsync(project.Id, Consumer, false, token); await Denied(client, retry, command, 403); await settings.SetEnabledAsync(project.Id, Consumer, true, token);
                await Post(client, retry, command); await Post(client, retry, command); await Finished(client, partial);
                var queue = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(root, "queue", "queue.json"), token))!.AsArray();
                var current = queue.Single(value => value!["request"]!["requestId"]!.GetValue<string>() == id)!;
                Check(current["archive"]!["retryCommands"]!.AsArray().Count == 1 && current["archive"]!["previousMutations"]!.AsArray().Count == 1, "Duplicate retry created another mutation");
            }
            var before = await QueueItem(client, partial); var mutation = before["archive"]!["mutationId"]!.GetValue<Guid>();
            var receiptPath = Path.Combine(common, "todograph-plugin-receipts", Consumer, project.Id.ToString("N"), mutation.ToString("N") + ".json");
            var receiptBytes = await File.ReadAllTextAsync(receiptPath, token);
            await app.StopAsync(token);
            var queueFile = Path.Combine(root, "queue", "queue.json"); var seed = JsonNode.Parse(await File.ReadAllTextAsync(queueFile, token))!.AsArray();
            var saved = seed.Single(value => value!["request"]!["requestId"]!.GetValue<string>() == partial["requestId"]!.GetValue<string>())!;
            var legacyId = Guid.NewGuid(); saved["state"] = "Unknown";
            saved["recovery"] = new JsonObject { ["decisionId"] = legacyId.ToString(), ["state"] = "AwaitingDecision", ["message"] = "Owned legacy external reply must not apply", ["inboxId"] = 170017, ["choice"] = "permanent", ["choiceVersion"] = 2 };
            await File.WriteAllTextAsync(queueFile, seed.ToJsonString(), token);
            await using var restart = Build(); await restart.StartAsync(token); using var http = new HttpClient { BaseAddress = new(restart.Urls.Single()) };
            await Task.Delay(2300, token); var frozen = await QueueItem(http, partial);
            Check(frozen["state"]!.GetValue<string>() == "Unknown" && frozen["recovery"]!["state"]!.GetValue<string>() == "AwaitingDecision" && frozen["recovery"]!["deliveryError"] is null && frozen["recovery"]!["decisionId"]!.GetValue<Guid>() == legacyId && File.Exists(heldPath), "Legacy late reply resumed deletion or external delivery was attempted");
            await Git(repository, "worktree", "lock", "--", directory);
            var recoveryPath = prefix + "/" + partial["requestId"]!.GetValue<string>() + "/recovery"; var check = new { requestId = Guid.NewGuid() };
            await Post(http, recoveryPath, new { requestId = Guid.NewGuid() }); var repair = await Ready(http, partial);
            Check(!repair["recovery"]!["canContinue"]!.GetValue<bool>() && repair["recovery"]!["inboxId"] is null, "Failed reconciliation offered destructive bypass or required AInbox");
            await Git(repository, "worktree", "unlock", "--", directory);
            await Post(http, recoveryPath, check); var ready = await Ready(http, partial); var decision = ready["recovery"]!["decisionId"]!.GetValue<Guid>();
            await Post(http, recoveryPath, check); Check((await QueueItem(http, partial))["recovery"]!["decisionId"]!.GetValue<Guid>() == decision, "Duplicate check changed assessment");
            Check(ready["recovery"]!["localDecision"]!.GetValue<bool>() && ready["recovery"]!["inboxId"] is null && ready["recovery"]!["previousDecisions"]![0]!["decisionId"]!.GetValue<Guid>() == legacyId, "Local reconciliation lost history or required AInbox");
            // Changed contents invalidate consent and create a fresh assessment, never an automatic delete.
            File.WriteAllText(Path.Combine(directory, "new-after-check.txt"), "preserve changed content");
            await Post(http, recoveryPath + "/decision", new { requestId = Guid.NewGuid(), decisionId = decision, optionId = "permanent" });
            JsonObject fresh;
            do { await Task.Delay(100, token); fresh = await Ready(http, partial); } while (fresh["recovery"]!["decisionId"]!.GetValue<Guid>() == decision);
            Check(File.Exists(heldPath), "Changed assessment deleted files");
            decision = fresh["recovery"]!["decisionId"]!.GetValue<Guid>();
            var assessedJobs = JsonNode.Parse(await File.ReadAllTextAsync(queueFile, token))!.AsArray();
            var successor = assessedJobs.Single(value => value!["request"]!["requestId"]!.GetValue<string>() == partial["requestId"]!.GetValue<string>())!["recovery"]!["next"]!["requestId"]!.GetValue<Guid>();
            var history = assessedJobs.Single(value => value!["request"]!["requestId"]!.GetValue<string>() == partial["requestId"]!.GetValue<string>())!["recovery"]!["previousDecisions"]!.AsArray();
            Check(history[0]!["inboxId"]!.GetValue<int>() == 170017 && history[0]!["choice"]!.GetValue<string>() == "permanent", "Full legacy assessment history was not preserved");
            File.WriteAllText(Path.Combine(markers, successor.ToString("N") + ".mode"), "normal");
            var consent = new { requestId = Guid.NewGuid(), decisionId = decision, optionId = "permanent" };
            await Post(http, recoveryPath + "/decision", consent); await Post(http, recoveryPath + "/decision", consent);
            using (var wait = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                wait.CancelAfter(TimeSpan.FromSeconds(35));
                while ((await QueueItem(http, partial))["state"]!.GetValue<string>() != "Continued") await Task.Delay(50, wait.Token);
            }
            var parent = await QueueItem(http, partial); var childId = parent["recovery"]!["continuedBy"]!.GetValue<string>();
            var child = new JsonObject { ["requestId"] = childId }; var result = await Finished(http, child);
            Check(result["state"]!.GetValue<string>() == "Completed" && !Directory.Exists(directory) && result["recoveryOf"]!.GetValue<string>() == partial["requestId"]!.GetValue<string>(), "Fresh guarded linked continuation did not complete: " + result);
            await Post(http, recoveryPath + "/decision", consent); await Post(http, recoveryPath, check);
            var all = await http.GetFromJsonAsync<JsonObject>(prefix, token);
            Check(all!["items"]!.AsArray().Count(value => value?["recoveryOf"]?.GetValue<string>() == partial["requestId"]!.GetValue<string>()) == 1, "Late duplicate created a second continuation");
            Check(await File.ReadAllTextAsync(receiptPath, token) == receiptBytes, "Original receipt changed");
            Check(await Git(repository, "rev-parse", "refs/heads/" + partial["expectedBranch"]!.GetValue<string>()) == head, "Local continuation lost branch");
            await restart.StopAsync(token);
            await File.WriteAllTextAsync(Path.Combine(root, "local-failure-result.json"), JsonSerializer.Serialize(new { passed = true, actualPrivateOwner = true, actualHostAdmissionSqliteGit = true, noAInboxServiceRegistered = true,
                preDeleteLocalFailure = true, incompleteArchiveExplicitLocalConsent = true, reconciliationFailureLocalRepair = true, confirmedArchivePartialAndRetry = true, duplicateCheckRetryDecision = true, disabledRefused = true, legacyLateReplyFrozen = true, legacyHistoryPreserved = true,
                changedSnapshotRejected = true, freshLinkedContinuation = true, originalReceiptUnchanged = true, userWorktreesTouched = false }), token);
            Console.WriteLine("PASS local failed deletion / real private package and host / no AInbox / own Git only: " + root);
        }
        async Task LockRepairChecks()
        {
            var request = await Request("lock-repair", permanent: true);
            var directory = DirectoryOf(request);
            var admin = await Git(directory, "rev-parse", "--path-format=absolute", "--git-dir");
            var lockFile = Path.Combine(admin, "index.lock");
            await File.WriteAllTextAsync(lockFile, "own leftover lock", token);
            var index = await File.ReadAllBytesAsync(Path.Combine(admin, "index"), token);
            await Enqueue(client, request);
            var item = await Finished(client, request);
            Check(item["state"]!.GetValue<string>() == "Deferred" && item["archive"]!["localRetry"]!.GetValue<bool>() && item["archive"]!["canRetry"]!.GetValue<bool>(), "Git lock did not remain a local retry: " + item);
            Check(item["archive"]!["inboxId"] is null && item["archive"]!["mutationId"] is null && File.Exists(Path.Combine(directory, "own-untracked.txt")), "Lock error dispatched a decision/mutation or removed files");
            var id = request["requestId"]!.GetValue<string>();
            var api = $"/api/plugins/{Consumer}/projects/{project.Id}/removal-queue/{id}/git-lock";
            var retry = $"/api/plugins/{Consumer}/projects/{project.Id}/removal-queue/{id}/retry";
            async Task<JsonObject> Inspect() => (await client.GetFromJsonAsync<JsonObject>(api, token))!;
            async Task Refuse(string path, object payload, int status = 409)
            {
                using var response = await client.PostAsJsonAsync(path, payload, token);
                Check((int)response.StatusCode == status, "Expected refusal " + status + ": " + await response.Content.ReadAsStringAsync(token));
            }
            var view = await Inspect();
            Check(view["state"]!.GetValue<string>() == "Unconfirmed" && view["snapshot"]!.GetValue<string>().Length == 64, "Free file was falsely declared stale or no snapshot: " + view);
            var snapshot = view["snapshot"]!.GetValue<string>();
            var command = Guid.NewGuid();
            await File.WriteAllTextAsync(Path.Combine(markers, command.ToString("N") + ".mode"), "normal", token);
            var clear = new { requestId = command, snapshot, confirmGitStopped = true };
            await Refuse(api + "/clear", new { requestId = Guid.NewGuid(), snapshot, confirmGitStopped = false }, 400);
            await Refuse(api.Replace(project.Id.ToString(), Guid.NewGuid().ToString()) + "/clear", clear, 403);
            await settings.SetEnabledAsync(project.Id, Consumer, false, token);
            await Refuse(api + "/clear", clear, 403);
            await settings.SetEnabledAsync(project.Id, Consumer, true, token);
            using (var held = new FileStream(lockFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Check((await Inspect())["state"]!.GetValue<string>() == "Busy", "Exclusively held lock not distinguished");
                // A failed native open must never unlink the file.
                using var denied = await client.PostAsJsonAsync(api + "/clear", clear, token);
                Check(!denied.IsSuccessStatusCode && File.Exists(lockFile), "Busy lock was removed");
            }
            await File.WriteAllTextAsync(lockFile, "changed own lock", token);
            await Refuse(api + "/clear", clear);
            Check(File.Exists(lockFile), "Changed snapshot was removed");
            await Git(repository, "worktree", "lock", directory);
            await Refuse(api + "/clear", clear);
            await Git(repository, "worktree", "unlock", directory);
            var symlinkTarget = Path.Combine(root, "never-delete-target.txt");
            await File.WriteAllTextAsync(symlinkTarget, "preserve", token);
            File.Delete(lockFile); // Own fixture only; not a repair callback.
            File.CreateSymbolicLink(lockFile, symlinkTarget);
            Check((await Inspect())["state"]!.GetValue<string>() == "Unsafe", "Symlink was not distinguished");
            using (var denied = await client.PostAsJsonAsync(api + "/clear", clear, token)) Check(!denied.IsSuccessStatusCode, "Symlink accepted");
            Check(await File.ReadAllTextAsync(symlinkTarget, token) == "preserve", "Symlink target changed");
            File.Delete(lockFile); await File.WriteAllTextAsync(lockFile, "confirmed own leftover", token);
            snapshot = (await Inspect())["snapshot"]!.GetValue<string>();
            command = Guid.NewGuid();
            clear = new { requestId = command, snapshot, confirmGitStopped = true };
            // Hold the existing native owner guard. Another diagnostic and mutation must
            // both hit the SAME finite owner budget instead of creating parallel scans.
            var marker = Path.Combine(markers, command.ToString("N"));
            await File.WriteAllTextAsync(marker + ".mode", "hold-enter", token);
            var pending = client.PostAsJsonAsync(api + "/clear", clear, token);
            await Until(() => File.Exists(marker + ".entered"), token);
            using (var concurrent = await client.GetAsync(api, token)) Check((int)concurrent.StatusCode == 409, "Concurrent diagnostic bypassed owner budget");
            await Refuse(api + "/clear", new { requestId = Guid.NewGuid(), snapshot, confirmGitStopped = true });
            Check(Refused(() => { using var lease = PluginGit.Lease(common); }), "Clear bypassed actual repository admission");
            await File.WriteAllTextAsync(marker + ".release", "own release", token);
            using (var response = await pending) Check(response.IsSuccessStatusCode, "Clear failed: " + await response.Content.ReadAsStringAsync(token));
            Check(!File.Exists(lockFile) && Directory.Exists(directory) && File.Exists(Path.Combine(directory, "own-untracked.txt")), "Clear removed worktree or did not unlink exact lock");
            var afterIndex = await File.ReadAllBytesAsync(Path.Combine(admin, "index"), token);
            Check(index.SequenceEqual(afterIndex), "Repair changed Git index");
            Check((await QueueItem(client, request))["state"]!.GetValue<string>() == "Deferred", "Clear automatically resumed deletion");
            Check((await Inspect())["state"]!.GetValue<string>() == "Missing", "Removed lock not reported Missing");
            var receipt = await client.GetFromJsonAsync<JsonObject>(api + "/receipts/" + command, token);
            Check(receipt!["state"]!.GetValue<string>() == "Completed" && receipt["result"]!["removed"]!.GetValue<bool>(), "Original receipt missing");
            await File.WriteAllTextAsync(lockFile, "NEW lock must survive exact replay", token);
            using (var replay = await client.PostAsJsonAsync(api + "/clear", clear, token)) Check(replay.IsSuccessStatusCode, "Exact replay did not return original receipt");
            Check(await File.ReadAllTextAsync(lockFile, token) == "NEW lock must survive exact replay", "Replay removed a replacement lock");
            var receiptFile = Path.Combine(common, "todograph-plugin-receipts", Consumer, project.Id.ToString("N"), "git-lock-repair", id.Replace("-", ""), command.ToString("N") + ".json");
            var savedReceipt = await File.ReadAllBytesAsync(receiptFile, token);
            var uncertain = JsonNode.Parse(savedReceipt)!; uncertain["state"] = "Unknown";
            await File.WriteAllTextAsync(receiptFile, uncertain.ToJsonString(), token); // Own fault injection, no native action.
            await Refuse(api + "/clear", clear);
            Check(await File.ReadAllTextAsync(lockFile, token) == "NEW lock must survive exact replay", "Unknown receipt replay removed replacement");
            await File.WriteAllBytesAsync(receiptFile, savedReceipt, token);
            await Refuse(api + "/clear", new { requestId = command, snapshot = new string('a', 64), confirmGitStopped = true });
            File.Delete(lockFile); // Explicit fixture teardown; actual deletion continuation below.
            var retryId = Guid.NewGuid();
            using (var response = await client.PostAsJsonAsync(retry, new { requestId = retryId }, token)) Check(response.IsSuccessStatusCode, "Local retry failed");
            Check((await Finished(client, request))["state"]!.GetValue<string>() == "Completed" && !Directory.Exists(directory), "Actual guarded retry did not complete own deletion");
            Check(await Git(repository, "rev-parse", "refs/heads/" + request["expectedBranch"]!.GetValue<string>()) == head, "Local retry lost branch");
            using (var replay = await client.PostAsJsonAsync(retry, new { requestId = retryId }, token)) Check(replay.IsSuccessStatusCode, "Retry command replay failed");
            Check(File.Exists(marker + ".scope-disposed"), "Actual owner cleanup missing");
            await File.WriteAllTextAsync(Path.Combine(root, "lock-result.json"), JsonSerializer.Serialize(new { passed = true, actualHostSqliteGitPolicy = true, safeHandleUnlink = true,
                freeIsNotStale = true, busyChangedSymlinkDisabledForeignAndLockedRefused = true, sharedBudget = true, originalReceiptReplay = true, automaticRemovalAfterClear = false,
                ownWorktreeRetry = true, realServiceManagementStarted = false, realAInboxDecision = false }), token);
            Console.WriteLine("PASS native Git-lock repair / actual host admission / original receipt / local retry: " + root);
        }
    }
    private static void Copy(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(destination, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file, target, true);
        }
    }
    private static bool Refused(Action action) { try { action(); return false; } catch (InvalidOperationException) { return true; } }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static async Task Until(Func<bool> ready, CancellationToken token) { using var wait = CancellationTokenSource.CreateLinkedTokenSource(token); wait.CancelAfter(TimeSpan.FromSeconds(25)); while (!ready()) await Task.Delay(20, wait.Token); }
    private sealed class Settings : IPluginProjectSettings
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<(Guid, string), bool> disabled = new();
        public Task<IReadOnlySet<string>> DisabledAsync(Guid projectId, CancellationToken token) => Task.FromResult<IReadOnlySet<string>>(disabled.Where(item => item.Key.Item1 == projectId && item.Value).Select(item => item.Key.Item2).ToHashSet(StringComparer.Ordinal));
        public Task SetEnabledAsync(Guid projectId, string pluginId, bool enabled, CancellationToken token) { disabled[(projectId, pluginId)] = !enabled; return Task.CompletedTask; }
    }
}
