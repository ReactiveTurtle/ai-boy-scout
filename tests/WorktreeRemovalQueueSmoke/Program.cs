using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using GitWorkspaces;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Inbox;
using ModuleContracts.Plugins;
using TodoGraph.Plugins.Host;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
if (args is ["--source-baseline", var sourcePdb]) { SourceBaseline.Read(sourcePdb); return; }
if (args is ["--retry-source-baseline", var retrySourcePdb]) { SourceBaseline.Read(retrySourcePdb, ["ArchivedRemoval.cs", "RemovalQueue.cs", "RemovalQueueStore.cs", "WorktreesPlugin.cs"]); return; }
if (args is ["--hold-directory-users", var heldDirectory]) { Environment.CurrentDirectory = Path.GetFullPath(heldDirectory); Console.WriteLine("READY"); await Console.In.ReadLineAsync(); return; }
if (args is ["--hold-directory-window", var windowDirectory]) { DirectoryWindowFixture.Run(windowDirectory); return; }
if (args is ["--read-only-timing", var timingRoot, var timingWorktree]) { await ReadOnlyRemovalTiming.RunAsync(timingRoot, timingWorktree); return; }
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(7)); var token = deadline.Token;
var missingBrowser = args.Contains("--missing-browser");
var browserOnly = args.Contains("--browser-only") || missingBrowser;
var missingOnly = args.Contains("--missing-only");
var archiveSettingsOnly = args.Contains("--archive-settings-only");
var archiveInlineOnly = args.Contains("--archive-inline-only");
var directoryUsersOnly = args.Contains("--directory-users-only");
var processStopsOnly = args.Contains("--process-stops-only");
var permanentOnly = args.Contains("--permanent-only");
var knownRetryOnly = args.Contains("--known-retry-only");
var guiHttpOnly = args.Contains("--gui-http-only");
var guiBrowser = args.Contains("--gui-browser") || guiHttpOnly;
var pathGuardsOnly = args.Contains("--path-guards-only");
var archiveLifecycleOnly = args.Contains("--archive-lifecycle-only") || args.Contains("--archive-lifecycle-browser");
var nestedLayout = args.Contains("--nested-layout");
var archiveRemovalOnly = args.Contains("--archive-removal-only") || archiveInlineOnly || directoryUsersOnly || processStopsOnly || permanentOnly || knownRetryOnly || pathGuardsOnly || archiveLifecycleOnly;
var recoveryOnly = args.Contains("--recovery-only");
var retentionOnly = args.Contains("--retention-only");
var output = Path.GetFullPath(Path.Combine("artifacts", "worktree-removal-queue", Guid.NewGuid().ToString("N"))); Directory.CreateDirectory(output);
if (retentionOnly) AppDomain.CurrentDomain.FirstChanceException += (_, failure) =>
{ if (failure.Exception is UnauthorizedAccessException) Console.Error.WriteLine("Owned retention fixture access diagnostic (no retry or ACL change): " + failure.Exception); };
var root = Path.Combine(output, "репозиторий & основной"); Directory.CreateDirectory(root);
await Git(root, "init", "--initial-branch=main"); await Git(root, "config", "user.name", "Queue fixture"); await Git(root, "config", "user.email", "fixture@example.invalid");
// Nested worktrees are infrastructure, not untracked contents of the main tree.
// In particular, its status must not traverse MissingChecks' dangling junction;
// the target's own address/link guards are still exercised through the API.
if (nestedLayout) await File.AppendAllTextAsync(Path.Combine(root, ".git", "info", "exclude"), "\n.worktrees/\n", token);
await File.WriteAllTextAsync(Path.Combine(root, "file.txt"), "original\n", token); await Git(root, "add", "."); await Git(root, "commit", "-m", "baseline");
var head = await Git(root, "rev-parse", "HEAD"); var config = await File.ReadAllTextAsync(Path.Combine(root, ".git", "config"), token);
var projectId = Guid.NewGuid(); var otherId = Guid.NewGuid();
var gate = new ControlledProjects(projectId, otherId, root); var settings = new Settings();
var choices = new ChoiceFixture();
var clock = new ArchiveFixtureClock();
var packages = Path.Combine(output, "plugins");
var sourcePackage = Environment.GetEnvironmentVariable("WORKTREE_REMOVAL_TEST_PACKAGE") ?? (args.Contains("--installed") ? "artifacts/todo-graph/plugins/git-worktrees" : "artifacts/plugins-development/git-worktrees");
foreach (var file in Directory.EnumerateFiles(sourcePackage, "*", SearchOption.AllDirectories))
{
    var destination = Path.Combine(packages, "git-worktrees", Path.GetRelativePath(sourcePackage, file));
    Directory.CreateDirectory(Path.GetDirectoryName(destination)!); File.Copy(file, destination);
}
if (archiveSettingsOnly)
{
    foreach (var id in new[] { "fixture-settings-other", "fixture-settings-owned" })
    {
        var package = Path.Combine(packages, id); Directory.CreateDirectory(Path.Combine(package, "ui"));
        await File.WriteAllTextAsync(Path.Combine(package, "plugin.json"), JsonSerializer.Serialize(new { id, name = id, version = "1.0.0", apiVersion = 1, contributions = new[] { new { slot = "plugin.settings", entry = "ui/main.js", element = "tg-" + id, order = 1 } } }), token);
        await File.WriteAllTextAsync(Path.Combine(package, "ui", "main.js"), id.EndsWith("owned") ? "throw new Error('Project-owned settings must not load globally');" : "customElements.define('tg-fixture-settings-other', class extends HTMLElement { connectedCallback() { this.textContent = 'Настройки другого пакета'; } });", token);
        if (id.EndsWith("owned")) await File.WriteAllTextAsync(Path.Combine(package, ".todograph-installation.json"), JsonSerializer.Serialize(new { projectId = otherId, projectName = "Другой проект" }), token);
    }
}
var store = Path.Combine(output, "queue"); var checks = new List<string>();
var fixtureWrites = new ConcurrentQueue<string>();
var fixtureUiRequests = new ConcurrentQueue<string>();
var trees = new Dictionary<string, string>();
foreach (var name in retentionOnly || recoveryOnly || archiveRemovalOnly || archiveSettingsOnly || missingOnly || missingBrowser ? Array.Empty<string>() : browserOnly ? new[] { "browser-first", "browser-cancel", "browser-third", "browser-ignored" } : new[] { "first", "canceled", "third", "dirty", "ignored", "ignored-large", "stale", "locked", "active", "recreated", "paused", "browser-first", "browser-cancel", "browser-third", "browser-ignored" }) trees[name] = await Tree(name);
var prefix = $"/api/plugins/git-worktrees/projects/{projectId}";
WebApplication app = await Start(); var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
try
{
    if (archiveLifecycleOnly) await ArchiveLifecycleChecks();
    else if (archiveRemovalOnly) await ArchiveRemovalChecks();
    if (recoveryOnly) await RecoveryChecks();
    if (retentionOnly) await RetentionChecks();
    if (archiveSettingsOnly)
    {
        const string api = "/api/plugins/git-worktrees/settings";
        async Task<JsonElement> ReadSettings() => (await http.GetFromJsonAsync<JsonElement>(api, token));
        async Task<JsonElement> SaveSettings(object value, HttpStatusCode status = HttpStatusCode.OK)
        { using var response = await http.PutAsJsonAsync(api, value, token); Check(response.StatusCode == status, "Archive settings HTTP: " + await response.Content.ReadAsStringAsync(token)); return await response.Content.ReadFromJsonAsync<JsonElement>(token); }
        var initial = await ReadSettings(); Check(initial.GetProperty("archiveRetentionDays").GetInt32() == 30 && initial.GetProperty("revision").GetString() == "default", "Archive settings default");
        Check(!File.Exists(Path.Combine(store, "archive-settings.json")), "Reading default must not create settings");
        foreach (var value in new[] { 0, -1, 3651 }) await SaveSettings(new { archiveRetentionDays = value, expectedRevision = "default" }, HttpStatusCode.BadRequest);
        using (var response = await http.PutAsJsonAsync(api, new { archiveRetentionDays = 1.5, expectedRevision = "default" }, token)) Check(response.StatusCode == HttpStatusCode.BadRequest, "Fractional days rejected");
        using (var response = await http.PutAsJsonAsync(api, new { archiveRetentionDays = 30, expectedRevision = "default", unexpected = true }, token)) Check(response.StatusCode == HttpStatusCode.BadRequest, "Unknown settings fields rejected");
        using (var cross = new HttpRequestMessage(HttpMethod.Put, api) { Content = JsonContent.Create(new { archiveRetentionDays = 15, expectedRevision = "default" }) })
        { cross.Headers.Add("Origin", "https://foreign.example.invalid"); using var response = await http.SendAsync(cross, token); Check(response.StatusCode == HttpStatusCode.Forbidden, "Foreign settings write rejected"); }
        var saved = await SaveSettings(new { archiveRetentionDays = 45, expectedRevision = "default" }); var revision = saved.GetProperty("revision").GetString();
        Check(saved.GetProperty("archiveRetentionDays").GetInt32() == 45 && revision != "default", "Confirmed settings save");
        await SaveSettings(new { archiveRetentionDays = 7, expectedRevision = "default" }, HttpStatusCode.Conflict);
        await app.StopAsync(token); await app.DisposeAsync(); http.Dispose(); app = await Start(); http = new() { BaseAddress = new(app.Urls.Single()) };
        var restarted = await ReadSettings(); Check(restarted.GetProperty("revision").GetString() == revision && restarted.GetProperty("archiveRetentionDays").GetInt32() == 45, "Settings survive real restart");
        var file = Path.Combine(store, "archive-settings.json"); var bytes = await File.ReadAllBytesAsync(file, token);
        await File.WriteAllTextAsync(file, "{broken", token);
        using (var response = await http.GetAsync(api, token)) Check(response.StatusCode == HttpStatusCode.ServiceUnavailable, "Corruption is not a default");
        await SaveSettings(new { archiveRetentionDays = 30, expectedRevision = revision }, HttpStatusCode.ServiceUnavailable);
        Check(await File.ReadAllTextAsync(file, token) == "{broken", "Corruption not overwritten"); await File.WriteAllBytesAsync(file, bytes, token);
        await SaveSettings(new { archiveRetentionDays = 30, expectedRevision = revision });
        checks.Add("plugin-owned archive settings: default/no write, integer/range/strict JSON/origin/stale revision, atomic save and real restart, corrupt state fail-closed");
        if (args.Contains("--browser"))
        {
            var start = new ProcessStartInfo("node") { UseShellExecute = false };
            foreach (var argument in new[] { "tests/WorktreeRemovalQueueSmoke/settings-browser.mjs", app.Urls.Single(), output }) start.ArgumentList.Add(argument);
            using var process = Process.Start(start)!; await process.WaitForExitAsync(token); Check(process.ExitCode == 0, "Visible Chrome embedded archive settings failed");
            checks.Add("visible Chrome embedded settings: preload/error/retry/save/reload, draft preserved, selected plugin only, wide/narrow");
        }
        Check((await Items()).Length == 0 && !Directory.Exists(Path.Combine(root, ".git", "todograph-plugin-receipts")), "Settings must not queue worktree removal or create mutation receipts");
        Check(head == await Git(root, "rev-parse", "HEAD"), "Settings changed Git HEAD");
    }
    if (!retentionOnly && !recoveryOnly && !archiveRemovalOnly && !archiveSettingsOnly && !browserOnly && !missingOnly)
    {
    // Hold only our fixture's mutation lease; admission must remain usable while Git is busy.
    using var gitLease = new FileStream(Path.Combine(root, ".git", "todograph-plugin-mutation.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    gate.Hold(trees["first"]);
    var first = Request("first"); var cancel = Request("canceled"); var third = Request("third");
    await Post(prefix + "/removal-queue", first);
    await Post(prefix + "/removal-queue", cancel); await Post(prefix + "/removal-queue", third);
    Check((await Items()).Length == 3, "Admission lost queued operations");
    await Post(prefix + "/removal-queue", cancel);
    Check((await Items()).Length == 3, "Admission replay duplicated a job");
    await Reject(prefix + "/removal-queue", cancel with { ExpectedBranch = "other" }, HttpStatusCode.Conflict);
    await Reject(prefix + "/removal-queue", Request("first"), HttpStatusCode.Conflict);
    await Reject(prefix + "/removal-queue", Request("first") with { IncludeIgnored = true }, HttpStatusCode.Conflict);
    await Reject(prefix + "/removal-queue", new RemovalRequest(Guid.NewGuid(), root, head, "main"), HttpStatusCode.Conflict);
    await Reject(prefix + "/removal-queue", new RemovalRequest(Guid.NewGuid(), output, head, "main"), HttpStatusCode.Conflict);
    await Reject($"/api/plugins/git-worktrees/projects/{otherId}/removal-queue/{cancel.RequestId}/cancel", new { requestId = Guid.NewGuid() }, HttpStatusCode.NotFound);
    await Post(prefix + $"/removal-queue/{cancel.RequestId}/cancel", new { requestId = Guid.NewGuid() });
    await Post(prefix + $"/removal-queue/{cancel.RequestId}/cancel", new { requestId = Guid.NewGuid() });
    Check(await State(cancel.RequestId) == "Canceled" && Directory.Exists(trees["canceled"]), "Cancellation removed a directory");
    using (var foreign = new HttpRequestMessage(HttpMethod.Post, prefix + "/removal-queue") { Content = JsonContent.Create(Request("canceled")) })
    { foreign.Headers.Add("Origin", "https://foreign.example.invalid"); using var response = await http.SendAsync(foreign, token); Check(response.StatusCode == HttpStatusCode.Forbidden, "Foreign origin admitted destructive intent"); }
    gitLease.Dispose();
    await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(30), token);
    Check(await State(first.RequestId) == "Running" && Directory.Exists(trees["third"]), "Queue started a second deletion concurrently");
    await Reject(prefix + $"/removal-queue/{first.RequestId}/cancel", new { requestId = Guid.NewGuid() }, HttpStatusCode.Conflict);
    checks.Add("durable FIFO admission/replay, duplicate/path/primary/foreign/origin guards, cancel waiting vs running");

    // Stop during a real pre-delete check. Waiting survives; uncertain work must not retry.
    await app.StopAsync(token); await app.DisposeAsync(); http.Dispose();
    var queueFile = Path.Combine(store, "queue.json"); var jobs = JsonNode.Parse(await File.ReadAllTextAsync(queueFile, token))!.AsArray();
    jobs.Single(node => node!["request"]!["requestId"]!.GetValue<Guid>() == first.RequestId)!["state"] = "Running"; // abrupt-stop recovery fixture
    await File.WriteAllTextAsync(queueFile, jobs.ToJsonString(), token);
    gate.Release(); app = await Start(); http = new() { BaseAddress = new(app.Urls.Single()) };
    await WaitState(first.RequestId, "Unknown"); await WaitState(third.RequestId, "Completed");
    Check(Directory.Exists(trees["first"]) && Directory.Exists(trees["canceled"]) && !Directory.Exists(trees["third"]), "Restart replayed uncertain/canceled work or lost Waiting");
    await Reject(prefix + "/removal-queue", Request("first"), HttpStatusCode.Conflict);
    await Post(prefix + $"/removal-queue/{first.RequestId}/acknowledge", new { requestId = Guid.NewGuid() });
    Check(await State(first.RequestId) == "Acknowledged" && Directory.Exists(trees["first"]), "Manual acknowledgment performed Git deletion");
    await Git(root, "worktree", "add", "--", trees["third"], "feature/third");
    await Post(prefix + "/removal-queue", third);
    Check(Directory.Exists(trees["third"]) && await State(third.RequestId) == "Completed", "Completed admission replay deleted replacement");
    checks.Add("restart resumes Waiting; interrupted Running is Unknown without replay; explicit acknowledgment and completed replay preserve replacement");

    using (var lease = new FileStream(Path.Combine(root, ".git", "todograph-plugin-mutation.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
    {
        foreach (var name in new[] { "dirty", "ignored", "ignored-large", "stale", "locked", "active", "recreated" }) await Post(prefix + "/removal-queue", Request(name));
        await File.WriteAllTextAsync(Path.Combine(trees["dirty"], "untracked.txt"), "keep", token);
        await File.WriteAllTextAsync(Path.Combine(root, ".git", "info", "exclude"), "ignored.txt\nignored-large/\n", token);
        await File.WriteAllTextAsync(Path.Combine(trees["ignored"], "ignored.txt"), "keep ignored", token);
        // More than 4 MiB of real ignored paths, without needing tens of thousands of files.
        var largeDirectory = Path.Combine(trees["ignored-large"], "ignored-large");
        for (var level = 0; level < 8; level++) largeDirectory = Path.Combine(largeDirectory, new string((char)('a' + level), 100));
        Directory.CreateDirectory(largeDirectory);
        for (var file = 0; file < 5200; file++) await File.WriteAllTextAsync(Path.Combine(largeDirectory, $"{file:D5}.txt"), "keep ignored", token);
        var largeOutput = await Git(trees["ignored-large"], "-c", "core.longpaths=true", "ls-files", "--others", "--ignored", "--exclude-standard", "-z");
        Check(largeOutput.Length > 4 * 1024 * 1024, "Fixture did not exceed the Git output limit");
        await File.WriteAllTextAsync(Path.Combine(trees["stale"], "file.txt"), "changed head\n", token); await Git(trees["stale"], "add", "."); await Git(trees["stale"], "commit", "-m", "new head");
        await Git(root, "worktree", "lock", "--", trees["locked"]); gate.Busy.Add(trees["active"]);
        await Git(root, "worktree", "remove", "--", trees["recreated"]); await Git(root, "worktree", "add", "--", trees["recreated"], "feature/recreated");
    }
    foreach (var name in new[] { "dirty", "ignored", "ignored-large", "stale", "locked", "active", "recreated" })
    {
        await WaitFor(async () => (await Items()).Any(job => job.GetProperty("directory").GetString() == trees[name] && job.GetProperty("state").GetString() == "Failed"), "guard " + name);
        Check(Directory.Exists(trees[name]), "Unsafe queued worktree deleted: " + name);
    }
    checks.Add("execution-time dirty/ignored/changed HEAD/locked/active/recreated incarnation guards preserve contents");

    var largeJob = (await Items()).Single(job => job.GetProperty("directory").GetString() == trees["ignored-large"]);
    Check(largeJob.GetProperty("message").GetString()!.Contains("игнорируемые файлы"), "Large ignored output did not explain the safety refusal");
    var largeRequest = Request("ignored-large");
    await Reject(prefix + "/remove", largeRequest, HttpStatusCode.Conflict);
    using (var receipt = await http.GetAsync(prefix + $"/receipts/{largeRequest.RequestId}", token))
        Check(receipt.StatusCode == HttpStatusCode.NotFound, "Ignored preflight reached the mutation journal");
    Check((await Git(trees["ignored-large"], "rev-parse", "HEAD")) == head, "Ignored preflight changed HEAD");
    var preservedFiles = Directory.EnumerateFiles(Path.Combine(trees["ignored-large"], "ignored-large"), "*.txt", SearchOption.AllDirectories).ToArray();
    Check(preservedFiles.Length == 5200 && await File.ReadAllTextAsync(preservedFiles[0], token) == "keep ignored", "Ignored preflight lost file contents");
    checks.Add("ignored paths over 4 MiB: queued Failed with safety reason, direct remove rejected before mutation receipt, worktree/HEAD preserved");

    // Ignored consent must not broaden other guards or a prior request.
    await Reject(prefix + "/removal-queue", new RemovalRequest(largeJob.GetProperty("requestId").GetGuid(), trees["ignored-large"], head, "feature/ignored-large", true), HttpStatusCode.Conflict);
    foreach (var name in new[] { "dirty", "stale", "locked", "active" })
    {
        await Reject(prefix + "/remove", Request(name) with { IncludeIgnored = true }, HttpStatusCode.Conflict);
        Check(Directory.Exists(trees[name]), "Ignored consent bypassed guard " + name);
    }
    await Reject(prefix + "/remove", new RemovalRequest(Guid.NewGuid(), root, head, "main", true), HttpStatusCode.Conflict);
    var directIgnored = Request("ignored") with { IncludeIgnored = true };
    var directReceipt = await Post(prefix + "/remove", directIgnored);
    Check(directReceipt.GetProperty("state").GetString() == "Completed" && !Directory.Exists(trees["ignored"]), "Explicit ignored deletion did not complete");
    await Git(root, "worktree", "add", "--", trees["ignored"], "feature/ignored");
    await File.WriteAllTextAsync(Path.Combine(trees["ignored"], "ignored.txt"), "replacement must survive replay", token);
    await Post(prefix + "/remove", directIgnored);
    await Reject(prefix + "/remove", directIgnored with { IncludeIgnored = false }, HttpStatusCode.Conflict);
    Check(await File.ReadAllTextAsync(Path.Combine(trees["ignored"], "ignored.txt"), token) == "replacement must survive replay", "Replay deleted ignored replacement");
    var legacyFile = Path.Combine(root, ".git", "todograph-plugin-receipts", "git-worktrees", projectId.ToString("N"), third.RequestId.ToString("N") + ".json");
    using (var legacy = JsonDocument.Parse(await File.ReadAllTextAsync(legacyFile, token)))
    using (var payload = JsonDocument.Parse(legacy.RootElement.GetProperty("payload").GetString()!))
        Check(!payload.RootElement.TryGetProperty("includeIgnored", out _) && !payload.RootElement.TryGetProperty("cleanupMissing", out _), "Default false changed the legacy receipt payload");
    checks.Add("explicit direct ignored deletion; consent cannot change a RequestId, bypass dirty/main/locked/active/HEAD guards, replay deletion, or alter default legacy JSON");

    var paused = Request("paused");
    var largeAllowed = Request("ignored-large") with { IncludeIgnored = true };
    using (var lease = new FileStream(Path.Combine(root, ".git", "todograph-plugin-mutation.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
    { await Post(prefix + "/removal-queue", largeAllowed); await Post(prefix + "/removal-queue", paused); settings.Disabled = true; }
    await Task.Delay(3000, token);
    Check(Directory.Exists(trees["paused"]) && Directory.Exists(trees["ignored-large"]), "Project-disabled plugin executed queued deletion");
    await app.StopAsync(token); await app.DisposeAsync(); http.Dispose();
    app = await Start(); http = new() { BaseAddress = new(app.Urls.Single()) };
    using (var disabledQueue = await http.GetAsync(prefix + "/removal-queue", token))
        Check(disabledQueue.StatusCode == HttpStatusCode.Forbidden, "Disabled plugin exposed queue API");
    settings.Disabled = false;
    Check((await Items()).Single(job => job.GetProperty("requestId").GetGuid() == largeAllowed.RequestId).GetProperty("includeIgnored").GetBoolean(), "Restart lost explicit ignored consent");
    await WaitState(largeAllowed.RequestId, "Completed"); await WaitState(paused.RequestId, "Completed");
    Check(!Directory.Exists(trees["ignored-large"]), "Explicit queued large ignored deletion did not remove worktree");
    checks.Add("project disable pauses pending work; re-enable resumes without new intent");
    checks.Add("explicit ignored consent survives queue restart and removes over 4 MiB of ignored paths without force; branches preserved");

    // Simulate a crash after Git receipt commit but before queue completion was written.
    await app.StopAsync(token); await app.DisposeAsync(); http.Dispose();
    jobs = JsonNode.Parse(await File.ReadAllTextAsync(queueFile, token))!.AsArray();
    jobs.Single(node => node!["request"]!["requestId"]!.GetValue<Guid>() == third.RequestId)!["state"] = "Running";
    await File.WriteAllTextAsync(queueFile, jobs.ToJsonString(), token);
    app = await Start(); http = new() { BaseAddress = new(app.Urls.Single()) };
    await WaitState(third.RequestId, "Completed"); Check(Directory.Exists(trees["third"]), "Recovery repeated a completed native removal");
    checks.Add("restart resolves Running from durable Completed receipt without executing Git again");
    await File.WriteAllTextAsync(Path.Combine(output, "native-result.json"), JsonSerializer.Serialize(new { passed = true, checks, projectId, root, output }), token);
    }

    if (!retentionOnly && !recoveryOnly && !archiveRemovalOnly && !archiveSettingsOnly && !browserOnly) await MissingChecks();
    if (missingBrowser)
    {
        foreach (var name in new[] { "browser-missing", "browser-missing-locked" }) { trees[name] = await Tree(name); if (name.EndsWith("locked")) await Git(root, "worktree", "lock", "--", trees[name]); Directory.Move(trees[name], trees[name] + "-moved"); }
        trees["browser-unavailable"] = await Tree("browser-unavailable");
        File.Move(Path.Combine(trees["browser-unavailable"], ".git"), Path.Combine(output, "unavailable-gitfile-backup.txt"));
        var start = new ProcessStartInfo("node") { UseShellExecute = false };
        foreach (var argument in new[] { "tests/WorktreeRemovalQueueSmoke/missing-browser.mjs", app.Urls.Single(), projectId.ToString(), output, trees["browser-missing"], trees["browser-missing-locked"], trees["browser-unavailable"] }) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!; await process.WaitForExitAsync(token); Check(process.ExitCode == 0, "Visible Chrome missing registration failed");
        Check((await File.ReadAllTextAsync(Path.Combine(trees["browser-missing"] + "-moved", "file.txt"), token)).Replace("\r\n", "\n") == "original\n", "UI cleanup changed moved files");
        Check(File.Exists(Path.Combine(trees["browser-unavailable"], "file.txt")), "Unavailable existing directory was deleted");
        checks.Add("visible Chrome missing registration: explicit confirmation, no ignored consent, locked guard, archive/history, wide/narrow");
    }
    else if (!retentionOnly && !recoveryOnly && !archiveRemovalOnly && !archiveSettingsOnly && (args.Contains("--browser") || browserOnly))
    {
        await File.AppendAllTextAsync(Path.Combine(root, ".git", "info", "exclude"), "\nignored.txt\n", token);
        await File.WriteAllTextAsync(Path.Combine(trees["browser-ignored"], "ignored.txt"), "owned browser fixture only", token);
        gate.Hold(trees["browser-first"]);
        var start = new ProcessStartInfo("node") { UseShellExecute = false };
        foreach (var argument in new[] { "tests/WorktreeRemovalQueueSmoke/browser.mjs", app.Urls.Single(), projectId.ToString(), output, trees["browser-first"], trees["browser-cancel"], trees["browser-third"], trees["browser-ignored"] }) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!; await process.WaitForExitAsync(token); Check(process.ExitCode == 0, "Visible Chrome queue scenario failed");
        Check(!Directory.Exists(trees["browser-first"]) && Directory.Exists(trees["browser-cancel"]) && !Directory.Exists(trees["browser-third"]) && !Directory.Exists(trees["browser-ignored"]), "UI completion/cancellation diverged from native Git");
        checks.Add("visible Chrome queue/cancel/reload/navigation and background native removal");
    }
    Check(config == await File.ReadAllTextAsync(Path.Combine(root, ".git", "config"), token), "Queue changed repository config/tracking");
    foreach (var name in trees.Keys) Check(!string.IsNullOrWhiteSpace(await Git(root, "rev-parse", "refs/heads/feature/" + name)), "Deletion lost branch " + name);
    await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, browserOnly, nestedLayout, sourcePackage, checks, projectId, root, output }), token);
    Console.WriteLine("PASS server worktree removal queue: " + string.Join("; ", checks) + ". " + output);
}
finally { gate.Release(); await app.StopAsync(CancellationToken.None); await app.DisposeAsync(); http.Dispose(); }

async Task<WebApplication> Start()
{
    var builder = WebApplication.CreateBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Warning);
    builder.Configuration["WorktreeRemovalQueue:DataDirectory"] = store;
    builder.Configuration["Plugins:DataDirectory"] = Path.Combine(output, "plugin-data");
    builder.Configuration["BackgroundReadCache:DataDirectory"] = Path.Combine(output, "background-snapshots");
    builder.Configuration["BackgroundReadCache:IntervalSeconds"] = "2";
    builder.Services.AddGitWorkspaces().AddGitWorkspaceRegistry(Path.Combine(output, "registry.db"));
    if (args.Contains("--trace-preflight")) PreflightTrace.Add(builder.Services, Path.Combine(output, "preflight.jsonl"));
    if (knownRetryOnly) TargetedAdmissionReader.Add(builder.Services);
    builder.Services.AddSingleton<IPluginProjectContext>(gate); builder.Services.AddSingleton<IPluginProjectSettings>(settings);
    builder.Services.AddSingleton<IInboxChoiceRequests>(choices);
    builder.Services.AddSingleton<TimeProvider>(clock);
    builder.Services.AddSingleton<IPluginWorktreePlanningAgent, ForbiddenPlanningAgent>();
    using var logs = LoggerFactory.Create(_ => { }); var catalog = PluginCatalog.Discover(builder.Services, packages, logs.CreateLogger("Plugins"));
    var host = builder.Build();
    host.Use(async (context, next) =>
    {
        if (guiBrowser && context.Request.Path.StartsWithSegments("/api") && context.Request.Method is not ("GET" or "HEAD" or "OPTIONS"))
        { if (fixtureWrites.Count >= 1000) throw new InvalidOperationException("Owned fixture write log exceeded its bound."); fixtureWrites.Enqueue(context.Request.Method + " " + context.Request.Path); }
        if (guiBrowser && fixtureUiRequests.Count < 1000) fixtureUiRequests.Enqueue(context.Request.Method + " " + context.Request.Path + " started");
        await next(context);
        if (guiBrowser && fixtureUiRequests.Count < 1000) fixtureUiRequests.Enqueue(context.Request.Method + " " + context.Request.Path + " " + context.Response.StatusCode);
    });
    catalog.Map(host);
    host.MapGet("/fixture/api-writes", () => new { items = fixtureWrites.ToArray() });
    host.MapGet("/fixture/ui-requests", () => new { items = fixtureUiRequests.ToArray() });
    host.MapGet("/api/projects", () => new[] { new { id = projectId, name = "Очередь — isolated fixture", fullPath = root } });
    host.MapGet("/api/projects/{id:guid}/git/worktrees", async (Guid id, IGitWorktreeSummaryReader reader, CancellationToken ct) =>
    { var snapshot = await reader.ReadAsync(await gate.RepositoryAsync(id, ct), ct); return new { snapshot.RepositoryPath, snapshot.ObservedAt, snapshot.Worktrees, canOpenFolder = false }; });
    host.MapGet("/api/inbox/entries", () => new { items = Array.Empty<object>(), sourceErrors = Array.Empty<string>(), nextNotificationsBefore = (long?)null });
    host.MapGet("/api/opencode/status", () => new { state = "Connected" });
    if (archiveLifecycleOnly) host.MapGet("/fixture/archives", () => Results.Content("""
        <!doctype html><html lang="ru"><meta charset="utf-8"><title>Worktree archive lifecycle — isolated fixture</title>
        <style>@font-face{font-family:'Material Symbols Rounded';font-style:normal;font-weight:100 700;src:url('/fonts/material-symbols-rounded-10ecc147.woff2') format('woff2')}html{font-size:100%}body{margin:24px;font-family:'Segoe UI',sans-serif;background:#f4f8f5;color:#183b2c}h1{font-size:1.5rem}tg-worktree-catalog{display:block;max-width:100%}</style>
        <h1>Архивы worktree · изолированный тестовый репозиторий</h1><p>Это fixture, не пользовательский проект. Проверяются настоящие API/Git/ZIP действия только над своими данными.</p>
        <tg-worktree-catalog></tg-worktree-catalog><script type="module">
        import '/api/plugins/git-worktrees/assets/ui/main.js';
        document.querySelector('tg-worktree-catalog').context =
        """ + JsonSerializer.Serialize(new { projectId, repositoryPath = root, active = true }) + ";</script></html>", "text/html"));
    host.MapPost("/fixture/release", () => { gate.Release(); return Results.Ok(); });
    host.MapPost("/fixture/inbox/available/{available:bool}", (bool available) => { choices.FailDelivery = !available; return Results.Ok(); });
    host.MapPost("/fixture/inbox/hold/{hold:bool}", (bool hold) => { choices.HoldDelivery = hold; return Results.Ok(); });
    host.MapPost("/fixture/clock/{days:int}", (int days) => { clock.Set(DateTimeOffset.UtcNow.AddDays(days)); return Results.Ok(); });
    var ui = Path.GetFullPath("src/TodoGraph.Api/wwwroot"); host.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(ui) }); host.MapFallback(() => Results.File(Path.Combine(ui, "index.html"), "text/html"));
    await host.Services.InitializeGitWorkspaceRegistryAsync(token); await host.StartAsync(token); return host;
}
async Task ArchiveLifecycleChecks()
{
    var originals = new Dictionary<string, RemovalRequest>();
    async Task<(RemovalRequest Request, JsonElement File)> Archive(string name)
    {
        trees[name] = await Tree(name);
        await File.WriteAllTextAsync(Path.Combine(trees[name], "file.txt"), "staged " + name + "\n", token);
        await Git(trees[name], "add", "file.txt");
        await File.WriteAllTextAsync(Path.Combine(trees[name], "file.txt"), "working " + name + "\n", token);
        await File.WriteAllTextAsync(Path.Combine(trees[name], "локальный файл.txt"), "untracked " + name, token);
        await File.WriteAllTextAsync(Path.Combine(trees[name], "ignored.dat"), "ignored " + name, token);
        Directory.CreateDirectory(Path.Combine(trees[name], "empty"));
        var request = Request(name) with { ArchiveWorktree = true }; originals[name] = request;
        await Post(prefix + "/removal-queue", request); await Post(prefix + "/removal-queue", request);
        await WaitState(request.RequestId, "Completed");
        Check(!Directory.Exists(request.Directory), "Archive left original working directory");
        Check(!(await Git(root, "worktree", "list", "--porcelain", "-z")).Split('\0').Any(value => value.StartsWith("worktree ") && Path.GetFullPath(value[9..]) == Path.GetFullPath(request.Directory)), "Archive left Git registration");
        var file = await ArchiveFile(request.RequestId);
        Check(file.GetProperty("complete").GetBoolean() && File.Exists(file.GetProperty("path").GetString()), "No complete plugin-owned ZIP");
        Check(file.GetProperty("keepUntil").GetDateTimeOffset() - file.GetProperty("createdAt").GetDateTimeOffset() == TimeSpan.FromDays(7), "Wrong pinned archive retention");
        Check(await Git(root, "rev-parse", "refs/heads/" + request.ExpectedBranch) == head, "Archive lost branch or history");
        return (request, file);
    }
    async Task<JsonElement> ArchiveFile(Guid id) => (await Items()).Single(value => value.GetProperty("requestId").GetGuid() == id).GetProperty("archive").GetProperty("archives").EnumerateArray().Last().Clone();
    string CommandPath(RemovalRequest request, JsonElement file, string action) => prefix + $"/removal-queue/{request.RequestId}/archives/{file.GetProperty("id").GetGuid()}/{action}";
    async Task<JsonElement> Command(Guid removal, Guid id)
    {
        var file = await ArchiveFile(removal);
        return file.GetProperty("commands").EnumerateArray().Single(value => value.GetProperty("requestId").GetGuid() == id).Clone();
    }
    Task WaitCommand(Guid removal, Guid id, string state) => WaitFor(async () => (await Command(removal, id)).GetProperty("state").GetString() == state, "archive " + id + " → " + state);
    async Task<Guid> Run(RemovalRequest request, JsonElement file, string action, string state = "Completed")
    {
        var id = Guid.NewGuid(); await Post(CommandPath(request, file, action), new { requestId = id }); await WaitCommand(request.RequestId, id, state); return id;
    }
    async Task VerifyRestored(string name)
    {
        var request = originals[name];
        Check(await File.ReadAllTextAsync(Path.Combine(request.Directory, "file.txt"), token) == "working " + name + "\n", "Working version not restored");
        Check((await Git(request.Directory, "show", ":file.txt")).Replace("\r\n", "\n") == "staged " + name, "Staged version not restored independently");
        Check(await File.ReadAllTextAsync(Path.Combine(request.Directory, "ignored.dat"), token) == "ignored " + name, "Ignored data not restored");
        Check(await File.ReadAllTextAsync(Path.Combine(request.Directory, "локальный файл.txt"), token) == "untracked " + name && Directory.Exists(Path.Combine(request.Directory, "empty")), "Untracked/empty folder lost");
        Check(await Git(request.Directory, "symbolic-ref", "--short", "HEAD") == request.ExpectedBranch && await Git(request.Directory, "rev-parse", "HEAD") == head, "Restored wrong branch/HEAD");
        Check(string.IsNullOrWhiteSpace(await Git(root, "for-each-ref", "--format=%(upstream)", "refs/heads/" + request.ExpectedBranch)), "Restore configured tracking");
    }
    await File.WriteAllTextAsync(Path.Combine(root, ".git", "info", "exclude"), "ignored.dat\n", token);
    var preference = await http.GetFromJsonAsync<JsonElement>("/api/plugins/git-worktrees/settings", token);
    using (var saved = await http.PutAsJsonAsync("/api/plugins/git-worktrees/settings", new { archiveRetentionDays = 7, expectedRevision = preference.GetProperty("revision").GetString() }, token))
        Check(saved.IsSuccessStatusCode, "Archive preference not saved");
    var full = await Archive("lifecycle-full");
    await Reject(prefix + "/remove", full.Request, HttpStatusCode.BadRequest);
    await Reject(CommandPath(full.Request, full.File, "restore").Replace(projectId.ToString(), otherId.ToString()), new { requestId = Guid.NewGuid() }, HttpStatusCode.NotFound);
    using (var foreign = new HttpRequestMessage(HttpMethod.Post, CommandPath(full.Request, full.File, "restore")) { Content = JsonContent.Create(new { requestId = Guid.NewGuid() }) })
    { foreign.Headers.Add("Origin", "https://foreign.example.invalid"); using var response = await http.SendAsync(foreign, token); Check(response.StatusCode == HttpStatusCode.Forbidden, "Foreign origin restored an archive"); }
    await Reject(CommandPath(full.Request, full.File, "restore"), new { requestId = Guid.NewGuid(), force = true }, HttpStatusCode.BadRequest);
    var restoreId = await Run(full.Request, full.File, "restore"); await VerifyRestored("lifecycle-full");
    Check((await ArchiveFile(full.Request.RequestId)).GetProperty("restoredAt").ValueKind == JsonValueKind.String, "Restore confirmation not durable");
    await File.WriteAllTextAsync(Path.Combine(full.Request.Directory, "after-restore.txt"), "preserve replacement effects", token);
    await Post(CommandPath(full.Request, full.File, "restore"), new { requestId = restoreId });
    await Reject(CommandPath(full.Request, full.File, "delete"), new { requestId = restoreId }, HttpStatusCode.Conflict);
    await Reject(CommandPath(full.Request, full.File, "restore"), new { requestId = Guid.NewGuid() }, HttpStatusCode.Conflict);
    Check(await File.ReadAllTextAsync(Path.Combine(full.Request.Directory, "after-restore.txt"), token) == "preserve replacement effects", "Restore replay overwrote worktree");
    await Run(full.Request, full.File, "delete");
    Check(!File.Exists(full.File.GetProperty("path").GetString()) && File.Exists(Path.Combine(full.Request.Directory, "after-restore.txt")), "Delete ZIP changed restored worktree");
    checks.Add("native HTTP Archive deletes folder/registration only after checked plugin ZIP; full staged/working/ignored/untracked/empty restore; strict/origin/project/replay/tracking guards; manual ZIP delete preserves restored worktree");

    var occupied = await Archive("lifecycle-occupied");
    Directory.CreateDirectory(occupied.Request.Directory); await File.WriteAllTextAsync(Path.Combine(occupied.Request.Directory, "foreign.txt"), "do not overwrite", token);
    var refused = await Run(occupied.Request, occupied.File, "restore", "Failed");
    Check(!(await Command(occupied.Request.RequestId, refused)).GetProperty("mutationStarted").GetBoolean() && await File.ReadAllTextAsync(Path.Combine(occupied.Request.Directory, "foreign.txt"), token) == "do not overwrite", "Occupied path overwritten or armed");
    File.Delete(Path.Combine(occupied.Request.Directory, "foreign.txt")); Directory.Delete(occupied.Request.Directory, false);
    await Run(occupied.Request, occupied.File, "restore"); await VerifyRestored("lifecycle-occupied");

    var tampered = await Archive("lifecycle-tampered");
    await using (var modified = new FileStream(tampered.File.GetProperty("path").GetString()!, FileMode.Append, FileAccess.Write)) await modified.WriteAsync(new byte[] { 1, 2, 3 }, token);
    await Run(tampered.Request, tampered.File, "restore", "Failed");
    Check(!Directory.Exists(tampered.Request.Directory) && File.Exists(tampered.File.GetProperty("path").GetString()), "Changed ZIP was restored or deleted");
    await Run(tampered.Request, tampered.File, "delete", "Failed");
    Check(File.Exists(tampered.File.GetProperty("path").GetString()), "Manual delete bypassed archive identity");

    var branchBusy = await Archive("lifecycle-branch-busy");
    var otherPath = Path.Combine(output, "archive-branch-occupied");
    await Git(root, "worktree", "add", "--", otherPath, branchBusy.Request.ExpectedBranch!);
    await Run(branchBusy.Request, branchBusy.File, "restore", "Failed");
    Check(!Directory.Exists(branchBusy.Request.Directory) && Directory.Exists(otherPath), "Busy branch was force checked out");
    await File.WriteAllTextAsync(Path.Combine(otherPath, "new-commit.txt"), "branch advanced", token); await Git(otherPath, "add", "."); await Git(otherPath, "commit", "-m", "branch advance fixture");
    var advancedHead = await Git(otherPath, "rev-parse", "HEAD"); await Git(root, "worktree", "remove", "--", otherPath);
    await Run(branchBusy.Request, branchBusy.File, "restore", "Failed");
    Check(await Git(root, "rev-parse", "refs/heads/" + branchBusy.Request.ExpectedBranch) == advancedHead && !Directory.Exists(branchBusy.Request.Directory), "Restore reset an advanced branch");
    checks.Add("occupied path/branch, changed branch and tampered ZIP fail before mutation with data retained; explicit fresh retry after fixing a path restores safely");

    var held = await Archive("lifecycle-held"); var queued = await Archive("lifecycle-queued");
    gate.Hold(held.Request.Directory);
    var heldId = Guid.NewGuid(); await Post(CommandPath(held.Request, held.File, "restore"), new { requestId = heldId });
    await gate.Entered.Task.WaitAsync(token);
    var queuedId = Guid.NewGuid(); await Post(CommandPath(queued.Request, queued.File, "restore"), new { requestId = queuedId });
    await Reject(CommandPath(queued.Request, queued.File, "delete"), new { requestId = Guid.NewGuid() }, HttpStatusCode.Conflict);
    await Task.Delay(2500, token);
    Check((await Command(held.Request.RequestId, heldId)).GetProperty("state").GetString() == "Running" && (await Command(queued.Request.RequestId, queuedId)).GetProperty("state").GetString() == "Waiting", "A second heavy archive action ran while one was held");
    // The isolated runtime correctly does not inherit the host's arbitrary
    // TimeProvider fixture. Seed only stopped scratch metadata with a past pinned
    // deadline; never add a production clock override or edit a live queue.
    await app.StopAsync(token); await app.DisposeAsync(); http.Dispose(); gate.Release();
    var pendingFile = Path.Combine(store, "queue.json"); var pendingJobs = JsonNode.Parse(await File.ReadAllTextAsync(pendingFile, token))!.AsArray();
    foreach (var request in new[] { held.Request, queued.Request })
    {
        var oldArchive = pendingJobs.Single(value => value!["request"]!["requestId"]!.GetValue<Guid>() == request.RequestId)!["archive"]!["archives"]!.AsArray().Last()!;
        oldArchive["createdAt"] = DateTimeOffset.UtcNow.AddDays(-8); oldArchive["keepUntil"] = DateTimeOffset.UtcNow.AddDays(-1);
    }
    await File.WriteAllTextAsync(pendingFile, pendingJobs.ToJsonString(), token); gate.Hold(held.Request.Directory);
    app = await Start(); http = new() { BaseAddress = new(app.Urls.Single()) }; await gate.Entered.Task.WaitAsync(token);
    Check(File.Exists(held.File.GetProperty("path").GetString()) && File.Exists(queued.File.GetProperty("path").GetString()), "Pending restore lost ZIP to retention");
    gate.Release();
    await WaitCommand(held.Request.RequestId, heldId, "Completed"); await WaitCommand(queued.Request.RequestId, queuedId, "Completed");
    await VerifyRestored("lifecycle-held"); await VerifyRestored("lifecycle-queued");

    var restart = await Archive("lifecycle-restart"); gate.Hold(restart.Request.Directory);
    var restartId = Guid.NewGuid(); await Post(CommandPath(restart.Request, restart.File, "restore"), new { requestId = restartId }); await gate.Entered.Task.WaitAsync(token);
    await app.StopAsync(token); await app.DisposeAsync(); http.Dispose(); gate.Release(); settings.Disabled = true;
    app = await Start(); http = new() { BaseAddress = new(app.Urls.Single()) }; await Task.Delay(2200, token);
    Check(!Directory.Exists(restart.Request.Directory) && File.Exists(restart.File.GetProperty("path").GetString()), "Disabled plugin resumed restore");
    settings.Disabled = false; await WaitCommand(restart.Request.RequestId, restartId, "Completed"); await VerifyRestored("lifecycle-restart");
    checks.Add("owner-wide max1 across concurrent API commands; late element retains later jobs; pending restore protected from past pinned deadlines seeded only in stopped scratch metadata; pre-mutation shutdown/restart and disabled fence");

    var interrupted = await Archive("lifecycle-unknown");
    await app.StopAsync(token); await app.DisposeAsync(); http.Dispose();
    var queueFile = Path.Combine(store, "queue.json"); var jobs = JsonNode.Parse(await File.ReadAllTextAsync(queueFile, token))!.AsArray();
    var savedFile = jobs.Single(value => value!["request"]!["requestId"]!.GetValue<Guid>() == interrupted.Request.RequestId)!["archive"]!["archives"]!.AsArray().Last()!;
    savedFile["createdAt"] = DateTimeOffset.UtcNow.AddDays(-8); savedFile["keepUntil"] = DateTimeOffset.UtcNow.AddDays(-1);
    var unknownId = Guid.NewGuid(); savedFile["commands"] = new JsonArray(new JsonObject { ["requestId"] = unknownId, ["action"] = "restore", ["createdAt"] = DateTimeOffset.UtcNow, ["state"] = "Running", ["mutationStarted"] = true });
    await File.WriteAllTextAsync(queueFile, jobs.ToJsonString(), token);
    app = await Start(); http = new() { BaseAddress = new(app.Urls.Single()) }; await WaitCommand(interrupted.Request.RequestId, unknownId, "Unknown");
    await Task.Delay(2500, token);
    Check(!Directory.Exists(interrupted.Request.Directory) && File.Exists(interrupted.File.GetProperty("path").GetString()), "Unknown restore was replayed or its ZIP expired");
    await Reject(CommandPath(interrupted.Request, interrupted.File, "restore"), new { requestId = Guid.NewGuid() }, HttpStatusCode.Conflict);
    await Reject(CommandPath(interrupted.Request, interrupted.File, "delete"), new { requestId = Guid.NewGuid() }, HttpStatusCode.Conflict);
    await WaitFor(async () => (await ArchiveFile(queued.Request.RequestId)).GetProperty("retention").GetProperty("state").GetString() == "Deleted", "normal expiry after restore");
    Check(Directory.Exists(queued.Request.Directory), "Retention deleted restored directory");
    checks.Add("armed interruption reconstructs Unknown without replay; exact archive remains protected from expiry/delete; normal configured ZIP expiry leaves restored files/branch intact");
    await File.WriteAllTextAsync(Path.Combine(output, "archive-native-result.json"), JsonSerializer.Serialize(new { passed = true, nativeGitAndHttp = true, browserPassed = false, realUserWorktreesChanged = false, checks }), token);
    if (args.Contains("--archive-lifecycle-browser"))
    {
        trees["lifecycle-browser"] = await Tree("lifecycle-browser");
        originals["lifecycle-browser"] = Request("lifecycle-browser") with { ArchiveWorktree = true };
        await File.WriteAllTextAsync(Path.Combine(trees["lifecycle-browser"], "file.txt"), "staged lifecycle-browser\n", token); await Git(trees["lifecycle-browser"], "add", "file.txt");
        await File.WriteAllTextAsync(Path.Combine(trees["lifecycle-browser"], "file.txt"), "working lifecycle-browser\n", token);
        await File.WriteAllTextAsync(Path.Combine(trees["lifecycle-browser"], "ignored.dat"), "ignored lifecycle-browser", token);
        await File.WriteAllTextAsync(Path.Combine(trees["lifecycle-browser"], "локальный файл.txt"), "untracked lifecycle-browser", token); Directory.CreateDirectory(Path.Combine(trees["lifecycle-browser"], "empty"));
        trees["lifecycle-browser-permanent"] = await Tree("lifecycle-browser-permanent");
        var start = new ProcessStartInfo("node") { UseShellExecute = false };
        foreach (var argument in new[] { "tests/WorktreeRemovalQueueSmoke/archive-lifecycle-browser.mjs", app.Urls.Single(), projectId.ToString(), output, trees["lifecycle-browser"], trees["lifecycle-browser-permanent"] }) start.ArgumentList.Add(argument);
        using var browser = Process.Start(start)!;
        try { await browser.WaitForExitAsync(token); Check(browser.ExitCode == 0, "Visible Chrome actual archive/restore/delete failed"); }
        finally
        {
            // This process handle belongs to the runner we just created, never a
            // user browser selected by name. Do not leave an expired Node runner.
            if (!browser.HasExited) { browser.Kill(entireProcessTree: true); await browser.WaitForExitAsync(CancellationToken.None); }
        }
        await VerifyRestored("lifecycle-browser"); Check(!Directory.Exists(trees["lifecycle-browser-permanent"]), "Browser permanent action did not remove own fixture");
        checks.Add("visible maximized Chrome actual Archive → archived row/retention date → Restore → Delete ZIP; separate red permanent confirmation; wide/narrow screens");
    }
    await File.WriteAllTextAsync(Path.Combine(output, "archive-lifecycle-result.json"), JsonSerializer.Serialize(new { passed = true, nativeGitAndHttp = true, realUserWorktreesChanged = false, checks }), token);
}
async Task RetentionChecks()
{
    var requests = new Dictionary<string, RemovalRequest>(); var files = new Dictionary<string, JsonElement>();
    async Task Preference(int days)
    {
        var saved = await http.GetFromJsonAsync<JsonElement>("/api/plugins/git-worktrees/settings", token);
        using var response = await http.PutAsJsonAsync("/api/plugins/git-worktrees/settings", new { archiveRetentionDays = days, expectedRevision = saved.GetProperty("revision").GetString() }, token);
        Check(response.IsSuccessStatusCode, "Cannot change isolated retention preference");
    }
    async Task Create(string name)
    {
        trees[name] = await Tree(name); File.Move(Path.Combine(trees[name], ".git"), Path.Combine(output, name + "-gitfile.txt"));
        var request = Request(name) with { ArchiveUnavailable = true }; requests[name] = request;
        await Post(prefix + "/removal-queue", request); await WaitState(request.RequestId, "Completed");
        files[name] = (await Items()).Single(item => item.GetProperty("requestId").GetGuid() == request.RequestId).GetProperty("archive").GetProperty("archives")[0].Clone();
    }
    string PathOf(string name) => files[name].GetProperty("path").GetString()!;
    string Api(string name) => prefix + $"/removal-queue/{requests[name].RequestId}/archives/{files[name].GetProperty("id").GetGuid()}/cleanup";
    async Task<JsonElement> FileView(string name) => (await Items()).Single(item => item.GetProperty("requestId").GetGuid() == requests[name].RequestId).GetProperty("archive").GetProperty("archives")[0].Clone();
    async Task WaitCleanup(string name, string state) => await WaitFor(async () => (await FileView(name)).GetProperty("retention").GetProperty("state").GetString() == state, name + " cleanup → " + state);
    async Task Choose(string name, string option)
    {
        await WaitCleanup(name, "AwaitingDecision"); var view = (await FileView(name)).GetProperty("retention");
        await Post(Api(name) + "/decision", new { requestId = Guid.NewGuid(), decisionId = view.GetProperty("decisionId").GetGuid(), optionId = option });
    }
    await Preference(7);
    foreach (var name in new[] { "expiry", "canceled-expiry", "protected", "unknown-expiry", "legacy-confirm", "legacy-stale", "locked-expiry", "replaced-expiry", "missing-expiry", "wrong-path", "intent-present", "intent-missing", "link-expiry", "delivery-expiry", "browser-expiry" }) await Create(name);
    await Preference(1); await Create("short-expiry");
    Check(files["expiry"].GetProperty("keepUntil").GetDateTimeOffset() - files["expiry"].GetProperty("createdAt").GetDateTimeOffset() == TimeSpan.FromDays(7), "Existing deadline changed with preference");
    clock.Set(DateTimeOffset.UtcNow.AddDays(2)); await WaitCleanup("short-expiry", "Deleted");
    Check(File.Exists(PathOf("expiry")) && !File.Exists(PathOf("short-expiry")), "Configured 1-day vs pinned 7-day deadlines not honored");

    settings.Disabled = true; await app.StopAsync(token); await app.DisposeAsync(); http.Dispose();
    var queueFile = Path.Combine(store, "queue.json"); var jobs = JsonNode.Parse(await File.ReadAllTextAsync(queueFile, token))!.AsArray();
    JsonObject Job(string name) => jobs.Single(node => node!["request"]!["requestId"]!.GetValue<Guid>() == requests[name].RequestId)!.AsObject();
    JsonObject Archive(string name) => Job(name)["archive"]!["archives"]![0]!.AsObject();
    Job("canceled-expiry")["state"] = "Canceled";
    Job("protected")["state"] = "Deferred"; Job("unknown-expiry")["state"] = "Unknown";
    Archive("legacy-confirm").Remove("fileStamp"); Archive("browser-expiry").Remove("fileStamp");
    Archive("legacy-stale").Remove("fileStamp");
    Archive("delivery-expiry").Remove("fileStamp");
    Archive("intent-present")["cleanup"] = new JsonObject { ["state"] = "Deleting", ["reason"] = "Stopped fixture deletion intent" };
    Archive("intent-missing")["cleanup"] = new JsonObject { ["state"] = "Deleting", ["reason"] = "Stopped fixture deletion intent" };
    File.Delete(PathOf("intent-missing")); File.Delete(PathOf("missing-expiry"));
    var wrong = Path.Combine(output, "not-an-owned-archive.zip"); await File.WriteAllTextAsync(wrong, "must not be touched", token); Archive("wrong-path")["path"] = wrong;
    var originalReplacement = await File.ReadAllBytesAsync(PathOf("replaced-expiry"), token); await File.WriteAllTextAsync(PathOf("replaced-expiry"), "replacement must survive", token);
    var originalLegacy = await File.ReadAllBytesAsync(PathOf("legacy-stale"), token);
    string? linkTarget = null;
    if (OperatingSystem.IsWindows())
    {
        File.Move(PathOf("link-expiry"), PathOf("link-expiry") + ".owned-backup"); linkTarget = Path.Combine(output, "expiry-link-target"); Directory.CreateDirectory(linkTarget);
        await File.WriteAllTextAsync(Path.Combine(linkTarget, "keep.txt"), "link target must survive expiry", token);
        var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { "-NoProfile", "-Command", "New-Item -ItemType Junction -Path '" + PathOf("link-expiry").Replace("'", "''") + "' -Target '" + linkTarget.Replace("'", "''") + "' | Out-Null" }) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!; var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync(); await process.WaitForExitAsync(token); Check(process.ExitCode == 0, "Cannot create owned expiry junction: " + await stderr); await stdout;
    }
    var orphan = Path.Combine(store, "archives", projectId.ToString("N"), "orphan.zip"); await File.WriteAllTextAsync(orphan, "orphan must survive", token);
    var legacy = Path.Combine(root, ".git", "todograph-plugin-receipts", "git-worktrees", projectId.ToString("N"), "registration-backups", "legacy.zip"); Directory.CreateDirectory(Path.GetDirectoryName(legacy)!); await File.WriteAllTextAsync(legacy, "legacy metadata must survive", token);
    await File.WriteAllTextAsync(queueFile, jobs.ToJsonString(), token);
    clock.Set(DateTimeOffset.UtcNow.AddDays(8));
    using (var locked = new FileStream(PathOf("locked-expiry"), FileMode.Open, FileAccess.Read, FileShare.None))
    {
        app = await Start(); http = new() { BaseAddress = new(app.Urls.Single()) }; await Task.Delay(2300, token);
        Check(File.Exists(PathOf("expiry")), "Disabled plugin expired an archive"); choices.FailDelivery = true; settings.Disabled = false;
        await WaitCleanup("expiry", "Deleted"); await WaitCleanup("canceled-expiry", "Deleted");
        await WaitCleanup("intent-present", "Deleted"); await WaitCleanup("intent-missing", "Missing"); await WaitCleanup("missing-expiry", "Missing");
        Check(File.Exists(PathOf("protected")) && File.Exists(PathOf("unknown-expiry")), "Expired archive of unresolved operation was deleted");
        Check((await FileView("protected")).GetProperty("retention").GetProperty("state").GetString() == "Protected", "Protected-state reason absent from UI contract");
        await WaitFor(async () => { var value = (await FileView("delivery-expiry")).GetProperty("retention"); return value.GetProperty("state").GetString() == "AwaitingDelivery" && value.GetProperty("deliveryError").ValueKind == JsonValueKind.String; }, "cleanup undelivered decision");
        var undelivered = (await FileView("delivery-expiry")).GetProperty("retention");
        await Post(Api("delivery-expiry") + "/cancel", new { requestId = Guid.NewGuid(), decisionId = undelivered.GetProperty("decisionId").GetGuid() });
        Check((await FileView("delivery-expiry")).GetProperty("retention").GetProperty("state").GetString() == "Kept" && File.Exists(PathOf("delivery-expiry")), "Undelivered cleanup could not be canceled locally");
        choices.FailDelivery = false;
        await WaitFor(async () => !(await FileView("delivery-expiry")).GetProperty("retention").GetProperty("cancellationPending").GetBoolean(), "cleanup cancellation synchronized after delivery restored");
        await WaitCleanup("locked-expiry", "AwaitingDecision"); await Choose("locked-expiry", "keep"); await WaitCleanup("locked-expiry", "Kept");
        Check(File.Exists(PathOf("locked-expiry")), "Kept locked archive was deleted");
    }
    var kept = (await FileView("locked-expiry")).GetProperty("retention");
    await Post(Api("locked-expiry") + "/resume", new { requestId = Guid.NewGuid(), decisionId = kept.GetProperty("decisionId").GetGuid() }); await WaitCleanup("locked-expiry", "Deleted");
    await WaitCleanup("replaced-expiry", "AwaitingDecision");
    Check(!(await FileView("replaced-expiry")).GetProperty("retention").GetProperty("canConfirmCurrent").GetBoolean() && File.Exists(PathOf("replaced-expiry")), "Changed pinned ZIP was blindly adopted/deleted");
    await File.WriteAllBytesAsync(PathOf("replaced-expiry"), originalReplacement, token); await Choose("replaced-expiry", "retry"); await WaitCleanup("replaced-expiry", "Deleted");
    await WaitCleanup("wrong-path", "AwaitingDecision"); await Choose("wrong-path", "keep");
    Check(await File.ReadAllTextAsync(wrong, token) == "must not be touched", "Cleanup touched arbitrary path");
    await WaitCleanup("legacy-confirm", "AwaitingDecision");
    Check(File.Exists(PathOf("legacy-confirm")) && (await FileView("legacy-confirm")).GetProperty("retention").GetProperty("canConfirmCurrent").GetBoolean(), "Unpinned legacy ZIP did not require addressed consent");
    await Choose("legacy-confirm", "defer"); await WaitCleanup("legacy-confirm", "Deferred");
    var deferred = (await FileView("legacy-confirm")).GetProperty("retention");
    await Post(Api("legacy-confirm") + "/resume", new { requestId = Guid.NewGuid(), decisionId = deferred.GetProperty("decisionId").GetGuid() });
    await Choose("legacy-confirm", "confirm-current"); await WaitCleanup("legacy-confirm", "Deleted");
    await WaitCleanup("legacy-stale", "AwaitingDecision"); var previous = (await FileView("legacy-stale")).GetProperty("retention").GetProperty("decisionId").GetGuid();
    await File.WriteAllTextAsync(PathOf("legacy-stale"), "changed after legacy consent snapshot", token); await Choose("legacy-stale", "confirm-current");
    await WaitFor(async () => { var value = (await FileView("legacy-stale")).GetProperty("retention"); return value.GetProperty("state").GetString() == "AwaitingDecision" && value.GetProperty("decisionId").GetGuid() != previous; }, "legacy consent invalidated by new contents");
    Check(File.Exists(PathOf("legacy-stale")), "Legacy approval deleted changed data"); await File.WriteAllBytesAsync(PathOf("legacy-stale"), originalLegacy, token); await Choose("legacy-stale", "retry"); await WaitCleanup("legacy-stale", "Deleted");
    if (linkTarget is not null)
    { await WaitCleanup("link-expiry", "AwaitingDecision"); await Choose("link-expiry", "keep"); Check(await File.ReadAllTextAsync(Path.Combine(linkTarget, "keep.txt"), token) == "link target must survive expiry", "Archive expiry followed junction target"); }
    Check(await File.ReadAllTextAsync(orphan, token) == "orphan must survive" && await File.ReadAllTextAsync(legacy, token) == "legacy metadata must survive", "Retention scanned orphan/legacy metadata archives");
    checks.Add("native expiry: pinned configured 7/1 days, terminal Completed/Canceled only, protected Deferred/Unknown, disabled/re-enable and real restart, durable deleting intent present/absent, missing vs deleted, real sharing violation/keep/resume, changed file restore/retry, exact path guard, legacy explicit consent/defer, orphan and metadata preservation");
    if (args.Contains("--browser"))
    {
        var start = new ProcessStartInfo("node") { UseShellExecute = false };
        foreach (var argument in new[] { "tests/WorktreeRemovalQueueSmoke/retention-browser.mjs", app.Urls.Single(), projectId.ToString(), output, requests["expiry"].RequestId.ToString(), requests["browser-expiry"].RequestId.ToString(), requests["protected"].RequestId.ToString() }) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!; await process.WaitForExitAsync(token); Check(process.ExitCode == 0, "Visible Chrome archive retention failed");
        await WaitCleanup("browser-expiry", "Deleted"); checks.Add("visible Chrome archive expiry/status/legacy addressed consent and deferred resume, wide/narrow/125%, nonblocking delayed reply and navigation");
    }
}
async Task RecoveryChecks()
{
    // Seed only this stopped fixture's durable Unknown boundary. No live queue or user path is changed.
    var requests = new Dictionary<string, RemovalRequest>();
    using (var lease = new FileStream(Path.Combine(root, ".git", "todograph-plugin-mutation.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
    {
        foreach (var name in new[] { "recovery-full", "recovery-absent", "recovery-metadata", "recovery-stale", "recovery-partial", "recovery-cancel", "recovery-locked", "recovery-disabled", "recovery-replaced", "recovery-foreign", "recovery-check-cancel", "recovery-corrupt", "recovery-browser", "recovery-common-files", "recovery-common-missing", "recovery-overlap-parent", "recovery-overlap-child" })
        {
            var path = name.StartsWith("recovery-common-") ? Path.Combine(root, ".git", "owned-recovery-fixture", name) :
                name == "recovery-overlap-parent" ? Path.Combine(root, ".worktrees", "recovery-overlap") :
                name == "recovery-overlap-child" ? Path.Combine(root, ".worktrees", "recovery-overlap", "child") : null;
            trees[name] = await Tree(name, path); requests[name] = Request(name); await Post(prefix + "/removal-queue", requests[name]);
        }
        await app.StopAsync(token);
    }
    await app.DisposeAsync(); http.Dispose();
    var queueFile = Path.Combine(store, "queue.json"); var jobs = JsonNode.Parse(await File.ReadAllTextAsync(queueFile, token))!.AsArray();
    var receipts = Path.Combine(root, ".git", "todograph-plugin-receipts", "git-worktrees", projectId.ToString("N")); Directory.CreateDirectory(receipts);
    var originalReceipts = new Dictionary<string, string>();
    foreach (var (name, request) in requests)
    {
        var node = jobs.Single(node => node!["request"]!["requestId"]!.GetValue<Guid>() == request.RequestId)!;
        node["state"] = "Unknown"; node["message"] = "Fixture interrupted deletion: A task was canceled.";
        var receipt = JsonSerializer.Serialize(new { requestId = request.RequestId, payload = JsonSerializer.Serialize(request, new JsonSerializerOptions(JsonSerializerDefaults.Web)), state = "Unknown", message = "Fixture interruption; no replay", result = (object?)null });
        originalReceipts[name] = receipt; await File.WriteAllTextAsync(Path.Combine(receipts, request.RequestId.ToString("N") + ".json"), receipt, token);
        if (name == "recovery-absent") await Git(root, "worktree", "remove", "--", request.Directory);
        else if (name is "recovery-metadata" or "recovery-common-missing") Directory.Move(request.Directory, request.Directory + "-moved");
        else
        {
            File.Move(Path.Combine(request.Directory, ".git"), Path.Combine(output, name + "-gitfile.txt"));
            if (name == "recovery-locked") await Git(root, "worktree", "lock", "--", request.Directory);
        }
    }
    await File.WriteAllTextAsync(queueFile, jobs.ToJsonString(), token);
    app = await Start(); http = new() { BaseAddress = new(app.Urls.Single()) };
    async Task<JsonElement> Item(string name) => (await Items()).Single(item => item.GetProperty("requestId").GetGuid() == requests[name].RequestId);
    async Task CheckRecovery(string name) { await Post(prefix + $"/removal-queue/{requests[name].RequestId}/recovery", new { requestId = Guid.NewGuid() }); }
    async Task<JsonElement> Delivered(string name)
    {
        await WaitFor(async () => { var job = await Item(name); return job.TryGetProperty("recovery", out var value) && value.ValueKind == JsonValueKind.Object && value.GetProperty("state").GetString() == "AwaitingDecision"; }, "recovery delivered " + name);
        return (await Item(name)).GetProperty("recovery");
    }
    async Task Answer(string name, string choice)
    {
        var recovery = await Delivered(name);
        await Post(prefix + $"/removal-queue/{requests[name].RequestId}/recovery/decision", new { requestId = Guid.NewGuid(), decisionId = recovery.GetProperty("decisionId").GetGuid(), optionId = choice });
    }
    async Task<Guid> Continued(string name)
    {
        await WaitState(requests[name].RequestId, "Continued");
        var id = (await Item(name)).GetProperty("recovery").GetProperty("continuedBy").GetGuid();
        Check((await Items()).Single(item => item.GetProperty("requestId").GetGuid() == id).GetProperty("recoveryOf").GetGuid() == requests[name].RequestId, "Missing reverse recovery link"); return id;
    }
    await Reject(prefix + "/removal-queue", requests["recovery-full"] with { RequestId = Guid.NewGuid(), ArchiveUnavailable = true }, HttpStatusCode.Conflict);
    await CheckRecovery("recovery-absent"); await WaitState(requests["recovery-absent"].RequestId, "Reconciled");
    Check((await Item("recovery-absent")).GetProperty("recovery").GetProperty("continuedBy").ValueKind == JsonValueKind.Null, "Absent recovery created destructive intent");
    checks.Add("system reconciliation confirms absent directory/registration and preserved branch without replay or human acknowledgement");

    choices.FailDelivery = true; await CheckRecovery("recovery-full");
    await WaitFor(async () => { var item = await Item("recovery-full"); return item.GetProperty("recovery").GetProperty("deliveryError").ValueKind == JsonValueKind.String; }, "recovery undelivered");
    Check(Directory.Exists(trees["recovery-full"]), "Recovery deleted before addressed choice");
    choices.FailDelivery = false; choices.LosePublishResponse = true;
    var originalDecision = (await Delivered("recovery-full")).GetProperty("decisionId").GetGuid();
    await app.StopAsync(token); await app.DisposeAsync(); http.Dispose(); app = await Start(); http = new() { BaseAddress = new(app.Urls.Single()) };
    Check((await Delivered("recovery-full")).GetProperty("decisionId").GetGuid() == originalDecision, "Restart replaced durable recovery question");
    await Answer("recovery-full", "continue"); var fullId = await Continued("recovery-full"); await WaitState(fullId, "Completed");
    var full = (await Items()).Single(item => item.GetProperty("requestId").GetGuid() == fullId);
    Check(full.GetProperty("archive").GetProperty("archives")[0].GetProperty("complete").GetBoolean() && !Directory.Exists(trees["recovery-full"]), "Linked recovery did not archive and remove leftovers");
    await CheckRecovery("recovery-full"); // lost admission/recovery responses cannot create a second successor
    Check((await Items()).Count(item => item.TryGetProperty("recoveryOf", out var id) && id.ValueKind == JsonValueKind.String && id.GetGuid() == requests["recovery-full"].RequestId) == 1, "Recovery replay duplicated successor");
    checks.Add("partial native folder without .git: read-only assessment, undelivered/lost AInbox publish dedup, real restart, addressed consent, atomic single linked ZIP/removal; old receipt never replayed");

    await CheckRecovery("recovery-metadata"); Check((await Delivered("recovery-metadata")).GetProperty("cleanupMissing").GetBoolean(), "Absent folder must only propose metadata cleanup");
    await Answer("recovery-metadata", "continue"); var metadataId = await Continued("recovery-metadata"); await WaitState(metadataId, "Completed");
    Check(File.Exists(Path.Combine(trees["recovery-metadata"] + "-moved", "file.txt")), "Metadata continuation touched moved files");
    await CheckRecovery("recovery-stale"); var staleDecision = (await Delivered("recovery-stale")).GetProperty("decisionId").GetGuid();
    await File.WriteAllTextAsync(Path.Combine(trees["recovery-stale"], "new.txt"), "changed after assessment", token);
    await Answer("recovery-stale", "continue");
    await WaitFor(async () => { var item = (await Item("recovery-stale")).GetProperty("recovery"); return item.GetProperty("decisionId").GetGuid() != staleDecision && item.GetProperty("state").GetString() == "AwaitingDecision"; }, "stale recovery fresh decision");
    Check(File.Exists(Path.Combine(trees["recovery-stale"], "new.txt")), "Stale recovery approval deleted new bytes");
    await Answer("recovery-stale", "defer");
    await WaitFor(async () => (await Item("recovery-stale")).GetProperty("recovery").GetProperty("state").GetString() == "Deferred", "deferred recovery");
    await CheckRecovery("recovery-stale"); await Answer("recovery-stale", "cancel");
    await WaitFor(async () => (await Item("recovery-stale")).GetProperty("recovery").GetProperty("state").GetString() == "Canceled", "canceled recovery");
    Check(Directory.Exists(trees["recovery-stale"]), "Canceled recovery removed leftovers");
    await CheckRecovery("recovery-locked"); Check(!(await Delivered("recovery-locked")).GetProperty("canContinue").GetBoolean(), "Git lock offered destructive bypass");
    await Answer("recovery-locked", "cancel");
    checks.Add("metadata-only continuation preserves moved files; stale consent rejected with fresh addressed snapshot; defer/resume/cancel explicit; locked registration gives repair decision, never bypass");

    var protectedInventory = await Git(root, "worktree", "list", "--porcelain");
    foreach (var name in new[] { "recovery-common-files", "recovery-common-missing", "recovery-overlap-parent", "recovery-overlap-child" })
    {
        await CheckRecovery(name); var guarded = await Delivered(name);
        Check(!guarded.GetProperty("canContinue").GetBoolean(), "Recovery offered continuation for a protected path: " + name);
        Check(guarded.GetProperty("message").GetString()!.Contains(name.StartsWith("recovery-common-") ? "служебную область Git" : "пересекается"), "Unexpected recovery guard: " + guarded.GetRawText());
        var preserved = name == "recovery-common-missing" ? trees[name] + "-moved" : trees[name];
        Check(File.Exists(Path.Combine(preserved, "file.txt")) && (await Item(name)).GetProperty("archive").ValueKind == JsonValueKind.Null, "Protected recovery archived/deleted files");
        await Answer(name, "cancel");
    }
    Check(await Git(root, "worktree", "list", "--porcelain") == protectedInventory, "Protected recovery changed registrations");
    checks.Add("recovery protects shared Git files AND absent-path metadata cleanup; overlapping linked worktrees get repair decisions, never destructive continuation");

    await Reject($"/api/plugins/git-worktrees/projects/{otherId}/removal-queue/{requests["recovery-disabled"].RequestId}/recovery", new { requestId = Guid.NewGuid() }, HttpStatusCode.NotFound);
    await CheckRecovery("recovery-disabled"); var paused = await Delivered("recovery-disabled"); settings.Disabled = true;
    await Reject(prefix + $"/removal-queue/{requests["recovery-disabled"].RequestId}/recovery", new { requestId = Guid.NewGuid() }, HttpStatusCode.Forbidden);
    await choices.ReplyAsync(paused.GetProperty("inboxId").GetInt64(), "continue", token); // addressed human answer arrives while plugin is disabled
    await Task.Delay(4200, token);
    Check(Directory.Exists(trees["recovery-disabled"]) && (await File.ReadAllTextAsync(queueFile, token)).Contains("AwaitingDecision"), "Disabled project ran recovery continuation");
    settings.Disabled = false; var pausedId = await Continued("recovery-disabled"); await WaitState(pausedId, "Completed");
    await CheckRecovery("recovery-replaced"); var replacementDecision = (await Delivered("recovery-replaced")).GetProperty("decisionId").GetGuid();
    Directory.Move(trees["recovery-replaced"], trees["recovery-replaced"] + "-original"); Directory.CreateDirectory(trees["recovery-replaced"]);
    await File.WriteAllTextAsync(Path.Combine(trees["recovery-replaced"], "keep.txt"), "replacement requires new consent", token);
    await Answer("recovery-replaced", "continue");
    await WaitFor(async () => { var value = (await Item("recovery-replaced")).GetProperty("recovery"); return value.GetProperty("decisionId").GetGuid() != replacementDecision && value.GetProperty("state").GetString() == "AwaitingDecision"; }, "replacement invalidates recovery approval");
    Check(File.Exists(Path.Combine(trees["recovery-replaced"], "keep.txt")), "Replaced directory deleted by stale approval"); await Answer("recovery-replaced", "cancel");
    await Git(trees["recovery-foreign"], "init", "--initial-branch=foreign");
    await CheckRecovery("recovery-foreign"); Check(!(await Delivered("recovery-foreign")).GetProperty("canContinue").GetBoolean(), "Foreign repository offered delete bypass"); await Answer("recovery-foreign", "cancel");
    checks.Add("project disabled suspends external answered recovery until re-enable; foreign project access denied; replaced path invalidates old consent; foreign .git never deleted");

    var checkBody = new { requestId = Guid.NewGuid() }; var checkRoute = prefix + $"/removal-queue/{requests["recovery-check-cancel"].RequestId}/recovery";
    gate.Hold(trees["recovery-check-cancel"]); await Post(checkRoute, checkBody); await gate.Entered.Task.WaitAsync(token);
    await Post(checkRoute + "/cancel", new { requestId = Guid.NewGuid(), decisionId = (await Item("recovery-check-cancel")).GetProperty("recovery").GetProperty("decisionId").GetGuid() }); gate.Release(); await Task.Delay(2300, token);
    Check((await Item("recovery-check-cancel")).GetProperty("recovery").GetProperty("state").GetString() == "Canceled", "Late inspection overwrote explicit cancellation");
    await Post(checkRoute, checkBody);
    Check((await Item("recovery-check-cancel")).GetProperty("recovery").GetProperty("state").GetString() == "Canceled", "Late replay of admitted check restarted canceled recovery");
    Check(!choices.UniqueExternalIds.Any(id => id.Contains(requests["recovery-check-cancel"].RequestId.ToString("N"))), "Canceled in-flight read-only check published a new question");
    var corruptReceipt = Path.Combine(receipts, requests["recovery-corrupt"].RequestId.ToString("N") + ".json"); await File.WriteAllTextAsync(corruptReceipt, "{broken", token);
    await CheckRecovery("recovery-corrupt"); Check(!(await Delivered("recovery-corrupt")).GetProperty("canContinue").GetBoolean(), "Corrupt receipt offered destructive continuation");
    await Answer("recovery-corrupt", "cancel"); await File.WriteAllTextAsync(corruptReceipt, originalReceipts["recovery-corrupt"], token);
    checks.Add("cancellation racing in-flight inspection wins without a question; late check RequestId replay does not resume canceled intent; corrupt receipt produces repair decision, not stuck loading/replay");

    choices.FailDelivery = true; await CheckRecovery("recovery-cancel");
    await WaitFor(async () => (await Item("recovery-cancel")).GetProperty("recovery").GetProperty("deliveryError").ValueKind == JsonValueKind.String, "undelivered cancel context");
    await Post(prefix + $"/removal-queue/{requests["recovery-cancel"].RequestId}/recovery/cancel", new { requestId = Guid.NewGuid(), decisionId = (await Item("recovery-cancel")).GetProperty("recovery").GetProperty("decisionId").GetGuid() });
    Check((await Item("recovery-cancel")).GetProperty("recovery").GetProperty("state").GetString() == "Canceled", "Undelivered cancellation not saved");
    choices.FailDelivery = false;
    await WaitFor(async () => !(await Item("recovery-cancel")).GetProperty("recovery").GetProperty("cancellationPending").GetBoolean(), "pending addressed cancellation reconciled");
    var partialFile = Path.Combine(trees["recovery-partial"], "locked.txt"); await File.WriteAllTextAsync(partialFile, "unreadable residual file", token);
    using (var held = new FileStream(partialFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
    {
        await CheckRecovery("recovery-partial"); await Answer("recovery-partial", "continue"); var partialId = await Continued("recovery-partial");
        await WaitState(partialId, "AwaitingDecision");
        var child = (await Items()).Single(item => item.GetProperty("requestId").GetGuid() == partialId);
        Check(child.GetProperty("archive").GetProperty("decisionKind").GetString() == "incomplete" && File.Exists(Path.Combine(trees["recovery-partial"], "file.txt")), "Recovery consent implicitly allowed loss of unarchived bytes");
        await Post(prefix + $"/removal-queue/{partialId}/decision", new { requestId = Guid.NewGuid(), decisionId = child.GetProperty("archive").GetProperty("decisionId").GetGuid(), optionId = "cancel" });
        await WaitState(partialId, "Canceled");
    }
    checks.Add("undelivered recovery can be canceled without hidden resume; incomplete successor ZIP requires separate addressed loss consent; cancel preserves residual bytes");
    if (args.Contains("--browser"))
    {
        var start = new ProcessStartInfo("node") { UseShellExecute = false };
        foreach (var argument in new[] { nestedLayout ? "tests/WorktreeRemovalQueueSmoke/nested-recovery-browser.mjs" : "tests/WorktreeRemovalQueueSmoke/recovery-browser.mjs", app.Urls.Single(), projectId.ToString(), output, trees["recovery-browser"] }) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!; await process.WaitForExitAsync(token); Check(process.ExitCode == 0, "Visible Chrome integrated recovery failed");
        Check(!Directory.Exists(trees["recovery-browser"]), "Browser recovery did not finish native deletion");
        checks.Add("visible Chrome source menu Unknown → system check → addressed archive continuation → completed, no manual acknowledge; wide/narrow/125%, dismissed confirmation without write");
    }
    foreach (var (name, request) in requests) Check(await File.ReadAllTextAsync(Path.Combine(receipts, request.RequestId.ToString("N") + ".json"), token) == originalReceipts[name], "Recovery modified original unknown receipt " + name);
}
async Task ArchiveRemovalChecks()
{
    var preference = await http.GetFromJsonAsync<JsonElement>("/api/plugins/git-worktrees/settings", token);
    using (var saved = await http.PutAsJsonAsync("/api/plugins/git-worktrees/settings", new { archiveRetentionDays = 7, expectedRevision = preference.GetProperty("revision").GetString() }, token))
        Check(saved.IsSuccessStatusCode, "Cannot set the isolated archive retention preference");
    async Task<RemovalRequest> Broken(string name)
    {
        trees[name] = await Tree(name);
        File.Move(Path.Combine(trees[name], ".git"), Path.Combine(output, name + "-gitfile.txt"));
        return Request(name) with { ArchiveUnavailable = true };
    }
    async Task<JsonElement> Item(Guid id) => (await Items()).Single(job => job.GetProperty("requestId").GetGuid() == id);
    async Task Decide(Guid id, string option)
    {
        await WaitFor(async () => { var item = await Item(id); return item.GetProperty("state").GetString() == "AwaitingDecision" && item.GetProperty("archive").GetProperty("inboxId").ValueKind == JsonValueKind.Number; }, "delivered choice");
        var item = await Item(id);
        await Post(prefix + $"/removal-queue/{id}/decision", new { requestId = Guid.NewGuid(), decisionId = item.GetProperty("archive").GetProperty("decisionId").GetGuid(), optionId = option });
    }
    if (processStopsOnly) { await ProcessStopsChecks(); return; }
    if (knownRetryOnly) { await KnownRetryChecks(); return; }
    if (permanentOnly) { await PermanentChecks(); return; }
    if (directoryUsersOnly) { await DirectoryUsersChecks(); return; }
    if (archiveInlineOnly) { await BrowserChecks(); return; }
    await PathGuardChecks();
    if (pathGuardsOnly) return;
    var full = await Broken("archive-full");
    var admin = (await File.ReadAllTextAsync(Path.Combine(output, "archive-full-gitfile.txt"), token)).Trim()[8..];
    await File.WriteAllTextAsync(Path.Combine(full.Directory, "staged.txt"), "STAGED VERSION\n", token);
    var stagedBinary = Enumerable.Range(0, 4096).Select(index => (byte)(index % 256)).ToArray();
    await File.WriteAllBytesAsync(Path.Combine(full.Directory, "staged.bin"), stagedBinary, token);
    await Git(root, "--git-dir=" + admin, "--work-tree=" + full.Directory, "add", "staged.txt", "staged.bin");
    var stagedIndex = await File.ReadAllBytesAsync(Path.Combine(admin, "index"), token);
    var stagedOid = (await Git(root, "--git-dir=" + admin, "ls-files", "--stage", "staged.txt")).Split(' ', StringSplitOptions.RemoveEmptyEntries)[1];
    var binaryOid = (await Git(root, "--git-dir=" + admin, "ls-files", "--stage", "staged.bin")).Split(' ', StringSplitOptions.RemoveEmptyEntries)[1];
    await File.WriteAllTextAsync(Path.Combine(full.Directory, "staged.txt"), "UNSTAGED VERSION\n", token);
    await File.WriteAllBytesAsync(Path.Combine(full.Directory, "staged.bin"), stagedBinary.Reverse().ToArray(), token);
    await File.WriteAllTextAsync(Path.Combine(trees["archive-full"], "file.txt"), "UNCOMMITTED CONTENT\n", token);
    await File.WriteAllTextAsync(Path.Combine(trees["archive-full"], "ignored.txt"), "ignored local settings\n", token);
    await File.AppendAllTextAsync(Path.Combine(root, ".git", "info", "exclude"), "\nignored.txt\n", token);
    await Reject(prefix + "/remove", full, HttpStatusCode.BadRequest);
    await Reject(prefix + "/removal-queue", new RemovalRequest(Guid.NewGuid(), root, head, "main", ArchiveUnavailable: true), HttpStatusCode.Conflict);
    await Post(prefix + "/removal-queue", full); await WaitState(full.RequestId, "Completed");
    var fullItem = await Item(full.RequestId); var archive = fullItem.GetProperty("archive").GetProperty("archives")[0];
    Check(archive.GetProperty("complete").GetBoolean() && !Directory.Exists(full.Directory), "Complete archived removal did not complete");
    var stagedPatchPath = Path.Combine(output, "restored-staged.patch");
    using (var zip = ZipFile.OpenRead(archive.GetProperty("path").GetString()!))
    {
        using var content = new StreamReader(zip.GetEntry("files/file.txt")!.Open()); Check(await content.ReadToEndAsync(token) == "UNCOMMITTED CONTENT\n", "Archive lost uncommitted file");
        Check(zip.GetEntry("files/ignored.txt") is not null && zip.GetEntry("git-metadata/index") is not null && zip.GetEntry("git-metadata/HEAD") is not null && zip.GetEntry("manifest.json") is not null, "Complete archive lacks ignored/metadata/manifest");
        using var indexBytes = new MemoryStream(); using (var index = zip.GetEntry("git-metadata/index")!.Open()) await index.CopyToAsync(indexBytes, token);
        Check(stagedIndex.SequenceEqual(indexBytes.ToArray()), "Archive did not preserve the actual staged index");
        using var unstaged = new StreamReader(zip.GetEntry("files/staged.txt")!.Open()); Check(await unstaged.ReadToEndAsync(token) == "UNSTAGED VERSION\n", "Archive lost working bytes differing from the staged version");
        using var stagedPatch = new StreamReader(zip.GetEntry("git-staged.patch")!.Open()); var patchText = await stagedPatch.ReadToEndAsync(token);
        Check(patchText.Contains("STAGED VERSION") && patchText.Contains("GIT binary patch"), "Archive relies only on index pointers or omits binary staged bytes");
        using var patch = zip.GetEntry("git-staged.patch")!.Open(); await using var patchFile = File.Create(stagedPatchPath); await patch.CopyToAsync(patchFile, token);
    }
    foreach (var oid in new[] { stagedOid, binaryOid })
    {
        var looseStaged = Path.Combine(root, ".git", "objects", oid[..2], oid[2..]);
        Check(File.Exists(looseStaged) && Path.GetFullPath(looseStaged).StartsWith(output + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase), "Pruning must target only the fresh fixture's own staged blob");
        File.SetAttributes(looseStaged, FileAttributes.Normal); File.Delete(looseStaged); // Simulate GC of this fixture's now-unreachable staged blobs, never user objects.
    }
    async Task<string> RestoreGit(params string[] arguments)
    {
        var start = new ProcessStartInfo("git") { WorkingDirectory = root, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        start.Environment["GIT_INDEX_FILE"] = Path.Combine(output, "restored-staged.index"); foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!; var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync(); await process.WaitForExitAsync(token); Check(process.ExitCode == 0, "Staged restoration: " + await stderr); return (await stdout).Trim();
    }
    await RestoreGit("read-tree", head); await RestoreGit("apply", "--cached", "--binary", stagedPatchPath);
    Check(await RestoreGit("show", ":staged.txt") == "STAGED VERSION", "ZIP binary patch could not reconstruct staged data after the original loose blob was removed");
    Check(await RestoreGit("rev-parse", ":staged.bin") == binaryOid && await RestoreGit("cat-file", "-s", binaryOid) == stagedBinary.Length.ToString(), "Binary staged object not reconstructed after original object removal");
    var created = archive.GetProperty("createdAt").GetDateTimeOffset(); var expiry = archive.GetProperty("keepUntil").GetDateTimeOffset(); Check(expiry - created == TimeSpan.FromDays(7), "Archive did not pin the configured nondefault retention setting");
    await Post(prefix + "/removal-queue", full); Check((await Items()).Count(job => job.GetProperty("requestId").GetGuid() == full.RequestId) == 1, "Archive request replay duplicated removal");
    checks.Add("complete native archive/deletion: dirty and ignored bytes, index/HEAD/manifest verified, configured 7-day pin, no force, branch preserved, direct mode refused, durable replay");

    var partial = await Broken("archive-partial"); var locked = Path.Combine(partial.Directory, "locked.txt"); await File.WriteAllTextAsync(locked, "cannot read while locked", token);
    using (var held = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
    {
        choices.FailDelivery = true; await Post(prefix + "/removal-queue", partial);
        await WaitFor(async () => { var item = await Item(partial.RequestId); return item.GetProperty("state").GetString() == "AwaitingDelivery" && item.GetProperty("archive").GetProperty("deliveryError").ValueKind == JsonValueKind.String; }, "confirmed AInbox delivery failure");
        Check(File.Exists(Path.Combine(partial.Directory, "file.txt")), "Incomplete archive deleted files without human decision");
        var failed = await Item(partial.RequestId); Check(failed.GetProperty("archive").GetProperty("deliveryError").GetString()!.Contains("не подтверждена"), "Missing undelivered request explanation");
        choices.FailDelivery = false; choices.LosePublishResponse = true;
        await WaitFor(async () => (await Item(partial.RequestId)).GetProperty("archive").GetProperty("inboxId").ValueKind == JsonValueKind.Number, "deduplicated publication");
        var beforeRestart = await Item(partial.RequestId); var inboxId = beforeRestart.GetProperty("archive").GetProperty("inboxId").GetInt64();
        await app.StopAsync(token); await app.DisposeAsync(); http.Dispose(); app = await Start(); http = new() { BaseAddress = new(app.Urls.Single()) };
        await Decide(partial.RequestId, "delete-rest");
        await WaitFor(async () => (await Item(partial.RequestId)).GetProperty("archive").GetProperty("decisionKind").GetString() == "partial", "honest partial deletion");
        Check(File.Exists(locked) && !File.Exists(Path.Combine(partial.Directory, "file.txt")), "Explicit incomplete consent did not delete only available contents");
        Check((await Item(partial.RequestId)).GetProperty("archive").GetProperty("deletionStarted").GetBoolean(), "Partial deletion must retain the fact that physical deletion began");
        await WaitFor(async () => { var item = await Item(partial.RequestId); return item.GetProperty("state").GetString() == "AwaitingDecision" && item.GetProperty("archive").GetProperty("inboxId").ValueKind == JsonValueKind.Number && item.GetProperty("archive").GetProperty("inboxId").GetInt64() != inboxId; }, "new partial-result question delivered");
        Check(choices.UniqueExternalIds.Count(id => id.Contains(partial.RequestId.ToString("N"))) == 2, "Publication/restart duplicated the same addressed question");
        Check(choices.Resolved.Contains(inboxId), "Accepted decision not resolved through AInbox");
    }
    await Decide(partial.RequestId, "retry"); await WaitState(partial.RequestId, "Completed"); Check(!Directory.Exists(partial.Directory), "Explicit retry after unlock did not finish");
    checks.Add("partial archive and deletion: real sharing violation, source preserved before addressed consent, undelivered AInbox + lost publish dedup + restart, available-only unlink, explicit retry after unlock");
    var canceledPartial = await Broken("archive-cancel-partial"); var cancelLocked = Path.Combine(canceledPartial.Directory, "locked"); await File.WriteAllTextAsync(cancelLocked, "cancel does not undo", token);
    using (var held = new FileStream(cancelLocked, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
    {
        await Post(prefix + "/removal-queue", canceledPartial); await Decide(canceledPartial.RequestId, "delete-rest");
        await WaitFor(async () => (await Item(canceledPartial.RequestId)).GetProperty("archive").GetProperty("decisionKind").GetString() == "partial", "partial deletion before cancellation");
        await Decide(canceledPartial.RequestId, "cancel"); await WaitState(canceledPartial.RequestId, "Canceled");
        var canceledItem = await Item(canceledPartial.RequestId);
        Check(canceledItem.GetProperty("archive").GetProperty("deletionStarted").GetBoolean() && canceledItem.GetProperty("message").GetString()!.Contains("автоматически не возвращаются"), "Cancel after partial deletion must not claim no files were deleted or that cancellation restores them");
        Check(File.Exists(cancelLocked) && !File.Exists(Path.Combine(canceledPartial.Directory, "file.txt")), "Cancel repeated or undid a partial deletion");
    }
    checks.Add("cancellation after partial physical deletion preserves remaining files and truthfully reports continuation canceled, not automatic undo");

    var stale = await Broken("archive-stale"); var staleFile = Path.Combine(stale.Directory, "locked.txt"); await File.WriteAllTextAsync(staleFile, "keep", token);
    using (var held = new FileStream(staleFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
    {
        await Post(prefix + "/removal-queue", stale); await WaitState(stale.RequestId, "AwaitingDecision");
        await File.WriteAllTextAsync(Path.Combine(stale.Directory, "new-after-warning.txt"), "new data must survive stale consent", token);
        await Decide(stale.RequestId, "delete-rest");
        await WaitFor(async () => (await Item(stale.RequestId)).GetProperty("archive").GetProperty("decisionKind").GetString() == "repair", "stale consent revalidated");
        Check(File.Exists(Path.Combine(stale.Directory, "file.txt")) && File.Exists(Path.Combine(stale.Directory, "new-after-warning.txt")), "Stale consent deleted changed content");
        await Decide(stale.RequestId, "defer"); await WaitState(stale.RequestId, "Deferred");
        await Reject(prefix + "/removal-queue", stale with { RequestId = Guid.NewGuid() }, HttpStatusCode.Conflict);
    }
    await Post(prefix + $"/removal-queue/{stale.RequestId}/resume", new { requestId = Guid.NewGuid() }); await WaitState(stale.RequestId, "Completed");
    var nested = await Broken("archive-nested"); Directory.CreateDirectory(Path.Combine(nested.Directory, "foreign", ".git"));
    await Post(prefix + "/removal-queue", nested); await WaitState(nested.RequestId, "AwaitingDecision");
    Check((await Item(nested.RequestId)).GetProperty("archive").GetProperty("decisionKind").GetString() == "repair", "Nested repository offered unsafe loss bypass");
    await Decide(nested.RequestId, "cancel"); await WaitState(nested.RequestId, "Canceled"); Check(Directory.Exists(Path.Combine(nested.Directory, "foreign", ".git")), "Nested Git repository deleted");
    var privateRef = await Broken("archive-private-ref"); var privateAdmin = (await File.ReadAllTextAsync(Path.Combine(output, "archive-private-ref-gitfile.txt"), token)).Trim()[8..];
    var privatePath = Path.Combine(privateAdmin, "refs", "worktree", "keep-history"); Directory.CreateDirectory(Path.GetDirectoryName(privatePath)!); await File.WriteAllTextAsync(privatePath, head + "\n", token);
    await Post(prefix + "/removal-queue", privateRef); await WaitState(privateRef.RequestId, "AwaitingDecision");
    Check((await Item(privateRef.RequestId)).GetProperty("archive").GetProperty("decisionKind").GetString() == "repair", "Real private refs were treated as ordinary archive content");
    await Decide(privateRef.RequestId, "cancel"); await WaitState(privateRef.RequestId, "Canceled"); Check(File.Exists(privatePath) && Directory.Exists(privateRef.Directory), "Private worktree refs/history removed");
    var active = await Broken("archive-active"); gate.Busy.Add(active.Directory); await Post(prefix + "/removal-queue", active); await WaitState(active.RequestId, "AwaitingDecision");
    Check(File.Exists(Path.Combine(active.Directory, "file.txt")), "Active worktree deleted"); gate.Busy.Remove(active.Directory); await Decide(active.RequestId, "retry"); await WaitState(active.RequestId, "Completed");
    checks.Add("changed source invalidates loss consent; explicit defer/resume and cancellation survive; nested repository and active process produce actionable repair waits, not bypasses");

    var noArchive = await Broken("archive-no-zip");
    var archiveDirectory = Path.Combine(store, "archives", projectId.ToString("N")); var preservedArchives = archiveDirectory + "-owned-fixture-backup";
    Directory.Move(archiveDirectory, preservedArchives); await File.WriteAllTextAsync(archiveDirectory, "owned fixture obstacle", token);
    try
    {
        await Post(prefix + "/removal-queue", noArchive); await WaitState(noArchive.RequestId, "AwaitingDecision");
        var noZip = (await Item(noArchive.RequestId)).GetProperty("archive").GetProperty("archives")[0];
        Check(noZip.GetProperty("path").ValueKind == JsonValueKind.Null && !noZip.GetProperty("complete").GetBoolean() && File.Exists(Path.Combine(noArchive.Directory, "file.txt")), "No-archive failure was not explicit or deleted source before decision");
        await Decide(noArchive.RequestId, "delete-rest"); await WaitState(noArchive.RequestId, "Completed");
        Check(!Directory.Exists(noArchive.Directory), "Explicit loss consent could not delete when ZIP creation was impossible");
    }
    finally { File.Delete(archiveDirectory); Directory.Move(preservedArchives, archiveDirectory); }
    checks.Add("ZIP creation impossible: explicit no-archive warning, source preserved until separate addressed loss consent, available remnants deleted without filesystem/permission bypass");
    if (OperatingSystem.IsWindows())
    {
        var linked = await Broken("archive-link"); var link = Path.Combine(linked.Directory, "external-link"); var target = Path.Combine(output, "owned-link-target");
        Directory.CreateDirectory(target); await File.WriteAllTextAsync(Path.Combine(target, "keep.txt"), "link target must survive", token);
        var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { "-NoProfile", "-Command", "New-Item -ItemType Junction -Path '" + link.Replace("'", "''") + "' -Target '" + target.Replace("'", "''") + "' | Out-Null" }) start.ArgumentList.Add(argument);
        using (var process = Process.Start(start)!) { var stderr = process.StandardError.ReadToEndAsync(); var stdout = process.StandardOutput.ReadToEndAsync(); await process.WaitForExitAsync(token); Check(process.ExitCode == 0, "Owned junction fixture: " + await stderr); await stdout; }
        await Post(prefix + "/removal-queue", linked); await WaitState(linked.RequestId, "AwaitingDecision"); await Decide(linked.RequestId, "delete-rest"); await WaitState(linked.RequestId, "Completed");
        Check(await File.ReadAllTextAsync(Path.Combine(target, "keep.txt"), token) == "link target must survive", "Archived deletion followed junction target");
        checks.Add("nested junction explicitly warned and unlinked without reading/deleting its target; external target bytes preserved");
    }

    // Exercise both recovery boundaries using only this stopped fixture's JSON.
    var unknown = await Broken("archive-unknown"); var resume = await Broken("archive-pre-delete-restart");
    using (var lease = new FileStream(Path.Combine(root, ".git", "todograph-plugin-mutation.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
    { await Post(prefix + "/removal-queue", unknown); await Post(prefix + "/removal-queue", resume); await app.StopAsync(token); }
    await app.DisposeAsync(); http.Dispose();
    var queueFile = Path.Combine(store, "queue.json"); var jobs = JsonNode.Parse(await File.ReadAllTextAsync(queueFile, token))!.AsArray();
    foreach (var node in jobs.Where(node => node!["request"]!["requestId"]!.GetValue<Guid>() == unknown.RequestId || node!["request"]!["requestId"]!.GetValue<Guid>() == resume.RequestId)) node!["state"] = "Running";
    jobs.Single(node => node!["request"]!["requestId"]!.GetValue<Guid>() == unknown.RequestId)!["archive"]!["mutationId"] = Guid.NewGuid();
    jobs.Single(node => node!["request"]!["requestId"]!.GetValue<Guid>() == full.RequestId)!["state"] = "Running";
    await File.WriteAllTextAsync(queueFile, jobs.ToJsonString(), token);
    Directory.CreateDirectory(full.Directory); await File.WriteAllTextAsync(Path.Combine(full.Directory, "replacement.txt"), "replacement must survive receipt recovery", token);
    app = await Start(); http = new() { BaseAddress = new(app.Urls.Single()) };
    await WaitState(unknown.RequestId, "Unknown"); await WaitState(resume.RequestId, "Completed"); await WaitState(full.RequestId, "Completed");
    Check(File.Exists(Path.Combine(full.Directory, "replacement.txt")) && Directory.Exists(unknown.Directory), "Recovery replayed an uncertain/completed deletion");
    checks.Add("restart distinguishes pre-delete archive vs armed journal: resumes only non-destructive preparation, Unknown never replays, Completed receipt preserves replacement path");

    if (args.Contains("--browser")) await BrowserChecks();
    async Task PathGuardChecks()
    {
        // All directories and registrations belong to this isolated fixture. The
        // main ancestor is valid, but no other registered worktree may overlap.
        foreach (var (name, path) in new[] {
            ("path-under-main", Path.Combine(root, ".worktrees", "внутренняя копия")),
            ("path-prefix-sibling", root + "-sibling") })
        {
            trees[name] = await Tree(name, path);
            var request = await BrokenAt(name);
            var mainBytes = await File.ReadAllBytesAsync(Path.Combine(root, "file.txt"), token);
            await Post(prefix + "/removal-queue", request); await WaitState(request.RequestId, "Completed");
            var archive = (await Item(request.RequestId)).GetProperty("archive").GetProperty("archives")[0];
            Check(archive.GetProperty("complete").GetBoolean() && !Directory.Exists(path), "Valid worktree layout was rejected: " + path);
            using var zip = ZipFile.OpenRead(archive.GetProperty("path").GetString()!);
            Check(zip.GetEntry("files/file.txt") is not null && zip.GetEntry("git-metadata/HEAD") is not null, "Layout archive lost files or metadata");
            Check((await File.ReadAllBytesAsync(Path.Combine(root, "file.txt"), token)).SequenceEqual(mainBytes) && await Git(root, "rev-parse", "HEAD") == head, "Nested removal changed the main worktree");
        }
        foreach (var (name, path) in new[] {
            ("path-shared-git", Path.Combine(root, ".git", "owned-path-fixture", "copy")),
            ("path-data-store", Path.Combine(store, "owned-path-fixture")),
            ("path-overlap-parent", Path.Combine(root, ".worktrees", "overlap")),
            ("path-overlap-child", Path.Combine(root, ".worktrees", "overlap", "child")) })
            trees[name] = await Tree(name, path);
        var protectedRequests = new List<RemovalRequest>();
        foreach (var name in new[] { "path-shared-git", "path-data-store", "path-overlap-parent", "path-overlap-child" })
            protectedRequests.Add(await BrokenAt(name));
        var inventory = await Git(root, "worktree", "list", "--porcelain");
        var refs = await Git(root, "for-each-ref", "--format=%(refname) %(objectname)");
        var count = (await Items()).Length;
        foreach (var request in protectedRequests)
        {
            await Reject(prefix + "/removal-queue", request, HttpStatusCode.Conflict);
            Check(File.Exists(Path.Combine(request.Directory, "file.txt")), "Protected worktree contents were removed");
        }
        await Reject(prefix + "/removal-queue", new RemovalRequest(Guid.NewGuid(), root, head, "main", ArchiveUnavailable: true), HttpStatusCode.Conflict);
        Check((await Items()).Length == count && await Git(root, "worktree", "list", "--porcelain") == inventory && await Git(root, "for-each-ref", "--format=%(refname) %(objectname)") == refs, "Rejected path guard mutated Git or queued deletion");
        checks.Add("path boundaries: nested-under-main and prefix sibling archive/remove; main/shared Git/data store/overlapping linked worktrees refused without queue or Git changes");

        async Task<RemovalRequest> BrokenAt(string name)
        {
            File.Move(Path.Combine(trees[name], ".git"), Path.Combine(output, name + "-gitfile.txt"));
            return Request(name) with { ArchiveUnavailable = true };
        }
    }
    async Task ProcessStopsChecks()
    {
        async Task<JsonElement> Stop(RemovalRequest request, Guid stopId) => (await Item(request.RequestId)).GetProperty("processStops").EnumerateArray().Single(stop => stop.GetProperty("id").GetGuid() == stopId).Clone();
        async Task WaitStop(RemovalRequest request, Guid stopId, string state) => await WaitFor(async () => (await Stop(request, stopId)).GetProperty("state").GetString() == state, "stop → " + state);
        async Task ReplyStop(RemovalRequest request, Guid stopId, string option)
        {
            await WaitStop(request, stopId, "AwaitingDecision"); var stop = await Stop(request, stopId);
            await Post(prefix + $"/removal-queue/{request.RequestId}/process-stops/{stopId}/decision", new { requestId = Guid.NewGuid(), decisionId = stop.GetProperty("decisionId").GetGuid(), optionId = option });
        }
        foreach (var window in new[] { false, true })
        {
            var request = await Broken(window ? "stop-window" : "stop-console"); await using var owner = await DirectoryOwnerFixture.Start(request.Directory, output, token, window);
            await Post(prefix + "/removal-queue", request); await WaitState(request.RequestId, "AwaitingDecision");
            var api = prefix + $"/removal-queue/{request.RequestId}/process-stops"; var stopId = Guid.NewGuid();
            var proposal = new { requestId = stopId, pid = owner.Id, startedAt = new DateTimeOffset(owner.StartedAt) };
            await Reject(api, new { requestId = Guid.NewGuid(), pid = owner.Id, startedAt = new DateTimeOffset(owner.StartedAt), unexpected = true }, HttpStatusCode.BadRequest);
            await Reject(api, new { requestId = Guid.NewGuid(), pid = owner.Id, startedAt = new DateTimeOffset(owner.StartedAt.AddSeconds(-1)) }, HttpStatusCode.Conflict);
            await Reject(api, new { requestId = Guid.NewGuid(), pid = Environment.ProcessId, startedAt = new DateTimeOffset(Process.GetCurrentProcess().StartTime.ToUniversalTime()) }, HttpStatusCode.Conflict);
            await Reject(api, new { requestId = Guid.NewGuid(), pid = 4, startedAt = DateTimeOffset.UtcNow }, HttpStatusCode.BadRequest);
            await Reject($"/api/plugins/git-worktrees/projects/{otherId}/removal-queue/{request.RequestId}/process-stops", proposal, HttpStatusCode.NotFound);
            settings.Disabled = true; try { await Reject(api, proposal, HttpStatusCode.Forbidden); } finally { settings.Disabled = false; }
            choices.FailDelivery = true;
            await Post(api, proposal); await Post(api, proposal); await WaitStop(request, stopId, "AwaitingDelivery");
            var removal = await Item(request.RequestId);
            await Reject(prefix + $"/removal-queue/{request.RequestId}/decision", new { requestId = Guid.NewGuid(), decisionId = removal.GetProperty("archive").GetProperty("decisionId").GetGuid(), optionId = "retry" }, HttpStatusCode.Conflict);
            Check((await Item(request.RequestId)).GetProperty("processStops").GetArrayLength() == 1, "Stop admission replay duplicated intent");
            choices.FailDelivery = false; await WaitStop(request, stopId, "AwaitingDecision");
            var beforeRestart = await Stop(request, stopId); var initialDecision = beforeRestart.GetProperty("decisionId").GetGuid();
            await app.StopAsync(token); await app.DisposeAsync(); http.Dispose(); app = await Start(); http = new() { BaseAddress = new(app.Urls.Single()) };
            await WaitStop(request, stopId, "AwaitingDecision"); Check((await Stop(request, stopId)).GetProperty("decisionId").GetGuid() == initialDecision, "Restart replaced pending stop decision");
            await ReplyStop(request, stopId, "defer"); await WaitStop(request, stopId, "Deferred");
            await Post(api + $"/{stopId}/resume", new { requestId = Guid.NewGuid() }); await WaitStop(request, stopId, "AwaitingDecision");
            await Reject(api + $"/{stopId}/decision", new { requestId = Guid.NewGuid(), decisionId = initialDecision, optionId = "allow" }, HttpStatusCode.Conflict);
            await ReplyStop(request, stopId, "allow");
            if (!window)
            {
                await WaitFor(async () => (await Stop(request, stopId)).GetProperty("stage").GetString() == "force" && (await Stop(request, stopId)).GetProperty("state").GetString() == "AwaitingDecision", "separate force permission");
                using var live = Process.GetProcessById(owner.Id); Check(!live.HasExited, "Console was killed without separate force approval");
                // Owned fixture only: model crash after durable claim and approval,
                // before the OS call. Restart must not replay even approved force.
                var armed = await Stop(request, stopId); var inboxId = armed.GetProperty("inboxId").GetInt64();
                await app.StopAsync(token); await app.DisposeAsync(); http.Dispose();
                await choices.ReplyAsync(inboxId, "allow", token); await choices.ResolveAsync(inboxId, "allow", "applied", "Owned crash fixture", token);
                var file = Path.Combine(store, "queue.json"); var jobs = JsonNode.Parse(await File.ReadAllTextAsync(file, token))!.AsArray();
                var intent = jobs.Single(node => node!["request"]!["requestId"]!.GetValue<Guid>() == request.RequestId)!["processStops"]!.AsArray().Single(node => node!["id"]!.GetValue<Guid>() == stopId)!;
                intent["state"] = "Executing"; intent["executedAt"] = JsonValue.Create(DateTimeOffset.UtcNow); await File.WriteAllTextAsync(file, jobs.ToJsonString(), token);
                app = await Start(); http = new() { BaseAddress = new(app.Urls.Single()) };
                await WaitStop(request, stopId, "Unknown"); Check(owner.Alive, "Restart replayed uncertain force stop");
                stopId = Guid.NewGuid();
                await Post(api, new { requestId = stopId, pid = owner.Id, startedAt = new DateTimeOffset(owner.StartedAt) });
                await ReplyStop(request, stopId, "allow");
                await WaitFor(async () => (await Stop(request, stopId)).GetProperty("stage").GetString() == "force" && (await Stop(request, stopId)).GetProperty("state").GetString() == "AwaitingDecision", "new explicit force decision");
                await ReplyStop(request, stopId, "allow");
            }
            await WaitStop(request, stopId, "Stopped");
            Check(Directory.Exists(request.Directory) && await State(request.RequestId) == "AwaitingDecision", "Stopping auto-continued worktree deletion");
            await Post(api, proposal); Check((await Stop(request, stopId)).GetProperty("state").GetString() == "Stopped", "Admission replay repeated completed stop");
            await Decide(request.RequestId, "cancel"); await WaitState(request.RequestId, "Canceled");
        }
        foreach (var beforeConsent in new[] { "cancel", "exited" })
        {
            var request = await Broken("stop-" + beforeConsent); await using var owner = await DirectoryOwnerFixture.Start(request.Directory, output, token);
            await Post(prefix + "/removal-queue", request); await WaitState(request.RequestId, "AwaitingDecision");
            var api = prefix + $"/removal-queue/{request.RequestId}/process-stops"; var stopId = Guid.NewGuid();
            choices.FailDelivery = beforeConsent == "cancel";
            await Post(api, new { requestId = stopId, pid = owner.Id, startedAt = new DateTimeOffset(owner.StartedAt) });
            if (beforeConsent == "cancel")
            {
                await Post(api + $"/{stopId}/cancel", new { requestId = Guid.NewGuid() }); choices.FailDelivery = false;
                await WaitFor(async () => !(await Stop(request, stopId)).GetProperty("cancellationPending").GetBoolean(), "cancel original stop delivery");
                Check(owner.Alive && (await Stop(request, stopId)).GetProperty("state").GetString() == "Canceled", "Canceled undelivered stop performed OS action");
            }
            else { await owner.Release(); await ReplyStop(request, stopId, "allow"); await WaitStop(request, stopId, "Stopped"); }
            Check(Directory.Exists(request.Directory), "Cancellation/late consent auto-deleted folder");
            await Decide(request.RequestId, "cancel"); await WaitState(request.RequestId, "Canceled");
        }
        if (args.Contains("--browser"))
        {
            var request = await Broken("stop-browser"); await using var owner = await DirectoryOwnerFixture.Start(request.Directory, output, token);
            await Post(prefix + "/removal-queue", request); await WaitState(request.RequestId, "AwaitingDecision");
            var start = new ProcessStartInfo("node") { UseShellExecute = false };
            foreach (var argument in new[] { "tests/WorktreeRemovalQueueSmoke/process-stops-browser.mjs", app.Urls.Single(), projectId.ToString(), output, request.Directory, request.RequestId.ToString(), owner.Id.ToString() }) start.ArgumentList.Add(argument);
            using var browser = Process.Start(start)!; await browser.WaitForExitAsync(token); Check(browser.ExitCode == 0, "Visible Chrome process-stop scenario failed");
            Check(!owner.Alive && Directory.Exists(request.Directory) && await State(request.RequestId) == "AwaitingDecision", "Browser stop did not complete or auto-deleted worktree");
        }
        checks.Add("owned process stops: native window WM_CLOSE and separate console force consent, exact PID/start time, host/system/foreign/disabled guards, delivery failure, admission replay, restart/defer/resume/stale reply, no auto deletion");
    }
    async Task PermanentChecks()
    {
        async Task<RemovalRequest> Permanent(string name, bool broken = false)
        {
            if (broken) return (await Broken(name)) with { ArchiveUnavailable = false, Permanent = true };
            trees[name] = await Tree(name); return Request(name) with { Permanent = true };
        }
        var dirty = await Permanent("permanent-dirty");
        await File.WriteAllTextAsync(Path.Combine(dirty.Directory, "file.txt"), "not committed\n", token);
        await File.WriteAllTextAsync(Path.Combine(dirty.Directory, "staged.txt"), "staged\n", token);
        await Git(dirty.Directory, "add", "staged.txt");
        await File.AppendAllTextAsync(Path.Combine(root, ".git", "info", "exclude"), "\nignored.txt\n", token);
        await File.WriteAllTextAsync(Path.Combine(dirty.Directory, "ignored.txt"), "local settings\n", token);
        await Reject(prefix + "/remove", dirty, HttpStatusCode.BadRequest);
        await Post(prefix + "/removal-queue", dirty); await WaitState(dirty.RequestId, "Completed");
        Check(!Directory.Exists(dirty.Directory) && (await Item(dirty.RequestId)).GetProperty("permanent").GetBoolean(), "Permanent dirty removal failed");
        Check((await Item(dirty.RequestId)).GetProperty("archive").GetProperty("archives").GetArrayLength() == 0, "Permanent deletion created an archive");

        var unavailable = await Permanent("permanent-unavailable", true);
        await Post(prefix + "/removal-queue", unavailable); await WaitState(unavailable.RequestId, "Completed");
        var missing = await Permanent("permanent-missing"); Directory.Delete(missing.Directory, true);
        await Post(prefix + "/removal-queue", missing); await WaitState(missing.RequestId, "Completed");
        Check((await Item(missing.RequestId)).GetProperty("archive").GetProperty("archives").GetArrayLength() == 0, "Missing cleanup created an archive");
        Check(!Directory.Exists(Path.Combine(root, ".git", "todograph-plugin-receipts", "git-worktrees", projectId.ToString("N"), "registration-backups")), "Permanent cleanup used metadata ZIP fallback");

        var locked = await Permanent("permanent-locked"); await Git(root, "worktree", "lock", locked.Directory);
        await Reject(prefix + "/removal-queue", locked, HttpStatusCode.Conflict);
        await Reject(prefix + "/removal-queue", new RemovalRequest(Guid.NewGuid(), root, head, "main", Permanent: true), HttpStatusCode.Conflict);
        await Reject(prefix + "/removal-queue", locked with { ArchiveUnavailable = true }, HttpStatusCode.BadRequest);
        settings.Disabled = true;
        try { await Reject(prefix + "/removal-queue", await Permanent("permanent-disabled"), HttpStatusCode.Forbidden); }
        finally { settings.Disabled = false; }

        // A legacy archive approval is NOT silently promoted to destructive consent.
        var legacy = await Broken("permanent-legacy");
        await using var owner = await DirectoryOwnerFixture.Start(legacy.Directory, output, token);
        await Post(prefix + "/removal-queue", legacy); await WaitState(legacy.RequestId, "AwaitingDecision");
        var old = await Item(legacy.RequestId); var oldArchive = old.GetProperty("archive").GetProperty("archives")[0];
        var zip = oldArchive.GetProperty("path").GetString()!; var zipBytes = await File.ReadAllBytesAsync(zip, token);
        var mutationId = old.GetProperty("archive").GetProperty("mutationId").GetGuid();
        var receiptPath = Directory.EnumerateFiles(Path.Combine(root, ".git"), mutationId.ToString("N") + ".json", SearchOption.AllDirectories).Single();
        var receiptBytes = await File.ReadAllBytesAsync(receiptPath, token);
        var replacement = legacy with { RequestId = Guid.NewGuid(), ExpectedHead = null, ArchiveUnavailable = false, Permanent = true, Replaces = legacy.RequestId };
        await Post(prefix + "/removal-queue", replacement); await WaitState(replacement.RequestId, "Deferred");
        Check(await State(legacy.RequestId) == "Canceled", "Old archive intent not canceled atomically");
        Check((await Item(replacement.RequestId)).GetProperty("archive").GetProperty("archives").GetArrayLength() == 0, "New permanent intent archived leftovers");
        Check(Directory.Exists(legacy.Directory) && !Directory.EnumerateFileSystemEntries(legacy.Directory).Any(), "Native partial fixture lost identity");
        await Reject(prefix + "/removal-queue", replacement with { RequestId = Guid.NewGuid() }, HttpStatusCode.Conflict);
        await Post(prefix + "/removal-queue", replacement); // exact lost-response replay
        if (args.Contains("--browser") || guiBrowser)
        {
            trees["permanent-browser"] = await Tree("permanent-browser");
            var start = new ProcessStartInfo("node") { UseShellExecute = false };
            foreach (var argument in new[] { guiBrowser ? "tests/WorktreeRemovalQueueSmoke/gui-permanent-browser.mjs" : "tests/WorktreeRemovalQueueSmoke/permanent-browser.mjs", app.Urls.Single(), projectId.ToString(), output, replacement.Directory, replacement.RequestId.ToString(), trees["permanent-browser"] }) start.ArgumentList.Add(argument);
            if (guiBrowser) { start.ArgumentList.Add(replacement.ExpectedBranch!); start.ArgumentList.Add(Request("permanent-browser").ExpectedBranch!); }
            if (guiHttpOnly) start.ArgumentList.Add("--http-only");
            using var browser = Process.Start(start)!; await browser.WaitForExitAsync(token); Check(browser.ExitCode == 0, "Permanent removal Chrome scenario failed");
        }
        await owner.Release();
        await Post(prefix + $"/removal-queue/{replacement.RequestId}/retry", new { requestId = Guid.NewGuid() }); await WaitState(replacement.RequestId, "Completed");
        Check(!Directory.Exists(legacy.Directory), "Same permanent action did not finish after release");
        var afterZip = await File.ReadAllBytesAsync(zip, token); var afterReceipt = await File.ReadAllBytesAsync(receiptPath, token);
        Check(zipBytes.SequenceEqual(afterZip) && receiptBytes.SequenceEqual(afterReceipt), "Old archive/receipt changed");
        Check(await Git(root, "rev-parse", "refs/heads/" + legacy.ExpectedBranch) == legacy.ExpectedHead, "Permanent removal lost branch");
        var interrupted = await Permanent("permanent-interrupted");
        using (var lease = new FileStream(Path.Combine(root, ".git", "todograph-plugin-mutation.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            await Post(prefix + "/removal-queue", interrupted);
            await app.StopAsync(token);
        }
        await app.DisposeAsync(); http.Dispose();
        var queueFile = Path.Combine(store, "queue.json"); var saved = JsonNode.Parse(await File.ReadAllTextAsync(queueFile, token))!.AsArray();
        var stopped = saved.Single(node => node!["request"]!["requestId"]!.GetValue<Guid>() == interrupted.RequestId)!;
        stopped["state"] = "Running"; stopped["archive"]!["deletionStarted"] = true; stopped["archive"]!["mutationId"] = Guid.NewGuid();
        await File.WriteAllTextAsync(queueFile, saved.ToJsonString(), token);
        app = await Start(); http = new() { BaseAddress = new(app.Urls.Single()) };
        await WaitState(interrupted.RequestId, "Unknown");
        Check(File.Exists(Path.Combine(interrupted.Directory, "file.txt")), "Restart replayed uncertain permanent deletion");
        await Reject(prefix + "/removal-queue", interrupted with { RequestId = Guid.NewGuid(), Replaces = interrupted.RequestId }, HttpStatusCode.Conflict);
        await Post(prefix + $"/removal-queue/{interrupted.RequestId}/recovery", new { requestId = Guid.NewGuid() });
        await WaitFor(async () => (await Item(interrupted.RequestId)).GetProperty("recovery").GetProperty("state").GetString() == "AwaitingDecision", "permanent recovery delivered");
        var recovery = (await Item(interrupted.RequestId)).GetProperty("recovery");
        await Post(prefix + $"/removal-queue/{interrupted.RequestId}/recovery/decision", new { requestId = Guid.NewGuid(), decisionId = recovery.GetProperty("decisionId").GetGuid(), optionId = "continue" });
        await WaitState(interrupted.RequestId, "Continued");
        var continuedId = (await Item(interrupted.RequestId)).GetProperty("recovery").GetProperty("continuedBy").GetGuid();
        await WaitState(continuedId, "Completed");
        Check((await Item(continuedId)).GetProperty("permanent").GetBoolean() && (await Item(continuedId)).GetProperty("archive").GetProperty("archives").GetArrayLength() == 0, "Recovery reverted to archive mode");
        checks.Add("permanent interruption: restart is Unknown without replay, duplicate/replacement rejected, addressed fresh recovery continues once with permanent mode and no ZIP");
        checks.Add("permanent: dirty/staged/ignored/unavailable/missing with no new ZIP, native partial/retry, explicit legacy replacement/replay/cancel, immutable old ZIP/receipt, main/locked/disabled/mixed-mode guards and branch preservation");
    }
    async Task KnownRetryChecks()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows sharing/CWD fixture required.");
        await FileRetryChecks.Run(token);
        async Task<RemovalRequest> Partial(string name, bool deleteBranch = false)
        {
            trees[name] = await Tree(name);
            return Request(name) with { Permanent = true, DeleteBranch = deleteBranch };
        }
        string Receipt(Guid mutation) => Path.Combine(root, ".git", "todograph-plugin-receipts", "git-worktrees", projectId.ToString("N"), mutation.ToString("N") + ".json");
        async Task RestartEdit(Guid id, Action<JsonNode> edit)
        {
            await app.StopAsync(token); await app.DisposeAsync(); http.Dispose();
            var file = Path.Combine(store, "queue.json"); var saved = JsonNode.Parse(await File.ReadAllTextAsync(file, token))!.AsArray();
            edit(saved.Single(node => node!["request"]!["requestId"]!.GetValue<Guid>() == id)!);
            await File.WriteAllTextAsync(file, saved.ToJsonString(), token);
            app = await Start(); http = new() { BaseAddress = new(app.Urls.Single()) };
        }
        var first = await Partial("known-retry-first");
        await using var owner = await DirectoryOwnerFixture.Start(first.Directory, output, token);
        await Post(prefix + "/removal-queue", first); await WaitState(first.RequestId, "Deferred");
        var initial = await Item(first.RequestId); var oldMutation = initial.GetProperty("archive").GetProperty("mutationId").GetGuid();
        var oldBytes = await File.ReadAllBytesAsync(Receipt(oldMutation), token);
        Check(initial.GetProperty("archive").GetProperty("canRetry").GetBoolean() && initial.GetProperty("archive").GetProperty("localRetry").GetBoolean(), "Known partial has no direct retry");
        Check(!Directory.EnumerateFileSystemEntries(first.Directory).Any() && choices.UniqueExternalIds.Length == 0, "Partial must preserve empty held root without publishing AInbox");
        await Reject(prefix + $"/removal-queue/{first.RequestId}/resume", new { requestId = Guid.NewGuid() }, HttpStatusCode.Conflict);
        await Reject(prefix + $"/removal-queue/{first.RequestId}/retry", new { requestId = Guid.Empty }, HttpStatusCode.BadRequest);
        await Reject(prefix + $"/removal-queue/{first.RequestId}/retry", new { requestId = Guid.NewGuid(), deleteBranch = true }, HttpStatusCode.BadRequest);
        await Reject($"/api/plugins/git-worktrees/projects/{otherId}/removal-queue/{first.RequestId}/retry", new { requestId = Guid.NewGuid() }, HttpStatusCode.NotFound);
        settings.Disabled = true;
        try { await Reject(prefix + $"/removal-queue/{first.RequestId}/retry", new { requestId = Guid.NewGuid() }, HttpStatusCode.Forbidden); }
        finally { settings.Disabled = false; }
        await Git(root, "worktree", "lock", first.Directory);
        await Reject(prefix + $"/removal-queue/{first.RequestId}/retry", new { requestId = Guid.NewGuid() }, HttpStatusCode.Conflict);
        await Git(root, "worktree", "unlock", first.Directory);
        var command = Guid.NewGuid();
        using (var lease = new FileStream(Path.Combine(root, ".git", "todograph-plugin-mutation.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            // POST ACK is queue admission; the worker cannot perform filesystem work under this fixture lease.
            await Post(prefix + $"/removal-queue/{first.RequestId}/retry", new { requestId = command });
            await Post(prefix + $"/removal-queue/{first.RequestId}/retry", new { requestId = command });
            await Reject(prefix + $"/removal-queue/{first.RequestId}/retry", new { requestId = Guid.NewGuid() }, HttpStatusCode.Conflict);
        }
        await WaitState(first.RequestId, "Deferred");
        var afterRetry = await File.ReadAllBytesAsync(Receipt(oldMutation), token);
        Check(oldBytes.SequenceEqual(afterRetry), "Retry changed original mutation receipt");
        await app.StopAsync(token); await app.DisposeAsync(); http.Dispose();
        app = await Start(); http = new() { BaseAddress = new(app.Urls.Single()) };
        Check(await State(first.RequestId) == "Deferred" && Directory.Exists(first.Directory), "Restart auto-retried known partial");
        await owner.Release();
        var finalCommand = Guid.NewGuid(); await Post(prefix + $"/removal-queue/{first.RequestId}/retry", new { requestId = finalCommand });
        await WaitState(first.RequestId, "Completed");
        await Git(root, "worktree", "add", "--", first.Directory, first.ExpectedBranch!);
        await Post(prefix + $"/removal-queue/{first.RequestId}/retry", new { requestId = finalCommand });
        Check(File.Exists(Path.Combine(first.Directory, "file.txt")), "Lost ACK replay deleted replacement");
        var durable = JsonNode.Parse(await File.ReadAllTextAsync(Path.Combine(store, "queue.json"), token))!.AsArray().Single(node => node!["request"]!["requestId"]!.GetValue<Guid>() == first.RequestId)!;
        Check(durable["archive"]!["retryCommands"]!.AsArray().Count == 2 && durable["archive"]!["previousMutations"]!.AsArray().Count == 2 && durable["request"]!["deleteBranch"] is null, "Retry history/choice changed");
        Check(choices.UniqueExternalIds.Length == 0, "Direct retry published an AInbox request");
        checks.Add("native CWD partial: bounded retries then local Deferred, zero AInbox publish, same job/request and immutable mutation history, ACK/replay/restart without auto replay, disabled/foreign/strict JSON/Git lock/resume guards");

        foreach (var mode in new[] { "unknown", "corrupt", "head", "identity", "delete-branch" })
        {
            var request = await Partial("known-retry-" + mode, mode == "delete-branch");
            await using var held = await DirectoryOwnerFixture.Start(request.Directory, output, token);
            await Post(prefix + "/removal-queue", request); await WaitState(request.RequestId, "Deferred");
            var item = await Item(request.RequestId); var mutation = item.GetProperty("archive").GetProperty("mutationId").GetGuid();
            var receipt = await File.ReadAllBytesAsync(Receipt(mutation), token);
            await held.Release();
            if (mode == "unknown") await RestartEdit(request.RequestId, node => node["state"] = "Unknown");
            if (mode == "corrupt")
            {
                var invalid = JsonNode.Parse(receipt)!; invalid["result"] = new JsonObject();
                await File.WriteAllTextAsync(Receipt(mutation), invalid.ToJsonString(), token);
            }
            if (mode == "head")
            {
                // Advance the original branch without restoring the missing .git file.
                var tip = await Git(root, "rev-parse", "HEAD");
                var tree = await Git(root, "rev-parse", "HEAD^{tree}");
                var next = await Git(root, "-c", "commit.gpgsign=false", "commit-tree", tree, "-p", tip, "-m", "changed retry target");
                await Git(root, "update-ref", "refs/heads/" + request.ExpectedBranch, next, tip);
            }
            if (mode == "identity")
            {
                Directory.Move(request.Directory, request.Directory + "-original"); Directory.CreateDirectory(request.Directory);
                Directory.SetCreationTimeUtc(request.Directory, DateTime.UtcNow.AddMinutes(1));
                await File.WriteAllTextAsync(Path.Combine(request.Directory, "keep.txt"), "new incarnation", token);
            }
            if (mode == "delete-branch")
            {
                await Post(prefix + $"/removal-queue/{request.RequestId}/retry", new { requestId = Guid.NewGuid() });
                await WaitState(request.RequestId, "Completed");
                Check(!Directory.Exists(request.Directory), "Approved branch retry left directory");
                var branches = await Git(root, "for-each-ref", "--format=%(refname)", "refs/heads/" + request.ExpectedBranch);
                Check(string.IsNullOrEmpty(branches), "Retry lost deleteBranch=true choice"); trees.Remove("known-retry-" + mode);
            }
            else
            {
                await Reject(prefix + $"/removal-queue/{request.RequestId}/retry", new { requestId = Guid.NewGuid() }, HttpStatusCode.Conflict);
                Check(Directory.Exists(request.Directory), "Refused retry deleted root: " + mode);
            }
            var afterAttempt = await File.ReadAllBytesAsync(Receipt(mutation), token);
            if (mode != "corrupt") Check(receipt.SequenceEqual(afterAttempt), "Original receipt mutated: " + mode);
        }
        Check(choices.UniqueExternalIds.Length == 0, "Safety refusal published a new AInbox question");
        foreach (var lateReply in new[] { false, true })
        {
            var request = await Partial("known-retry-legacy-" + lateReply);
            await using var held = await DirectoryOwnerFixture.Start(request.Directory, output, token);
            await Post(prefix + "/removal-queue", request); await WaitState(request.RequestId, "Deferred");
            await RestartEdit(request.RequestId, node => {
                node["state"] = "AwaitingDelivery"; node["archive"]!["localRetry"] = false;
                node["archive"]!["decisionId"] = Guid.NewGuid();
            });
            await WaitState(request.RequestId, "AwaitingDecision");
            var legacy = await Item(request.RequestId); var inboxId = legacy.GetProperty("archive").GetProperty("inboxId").GetInt64();
            var unique = choices.UniqueExternalIds.Length;
            // Delay the next reconciliation after its addressed request is known.
            choices.HoldDelivery = true; choices.PublishEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            await choices.PublishEntered.Task.WaitAsync(TimeSpan.FromSeconds(15), token);
            await held.Release();
            var retryId = Guid.NewGuid(); await Post(prefix + $"/removal-queue/{request.RequestId}/retry", new { requestId = retryId });
            if (lateReply) await choices.ReplyAsync(inboxId, "retry", token);
            else choices.FailDelivery = true;
            choices.HoldDelivery = false;
            try
            {
                await WaitState(request.RequestId, "Completed");
                Check(!Directory.Exists(request.Directory), "Legacy retry stalled on optional AInbox cleanup");
                await Post(prefix + $"/removal-queue/{request.RequestId}/retry", new { requestId = retryId });
                Check(choices.UniqueExternalIds.Length == unique, "Explicit legacy retry published a replacement question");
            }
            finally { choices.FailDelivery = false; choices.HoldDelivery = false; choices.PublishEntered = null; }
            await WaitFor(async () => (await choices.ListAsync(null, token)).Single(value => value.Id == inboxId).Status == "cancelled", "cancel superseded original AInbox request");
            Check(await State(request.RequestId) == "Completed", "Late legacy result reset the new attempt");
        }
        Check(TargetedAdmissionReader.FullReads == 0 && TargetedAdmissionReader.TargetedReads >= 6, "Enqueue used full repository summary");
        checks.Add("native retry guards: Unknown/malformed Completed receipt/advanced HEAD/new folder incarnation rejected; original deleteBranch=true preserved and exact branch removed; targeted summary only");
        checks.Add("legacy pending decision preserved on deployment; explicit retry continues same job despite delayed/error AInbox, late old reply/error cannot reset it, addressed old request canceled later without republish");
    }
    async Task DirectoryUsersChecks()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Native directory-owner regression requires Windows.");
        var request = await Broken("directory-users");
        await using var owner = await DirectoryOwnerFixture.Start(request.Directory, output, token);
        await Post(prefix + "/removal-queue", request); await WaitState(request.RequestId, "AwaitingDecision");
        var item = await Item(request.RequestId);
        Check(item.GetProperty("archive").GetProperty("decisionKind").GetString() == "partial" && !Directory.EnumerateFileSystemEntries(request.Directory).Any(), "CWD helper did not reproduce the empty partial folder");
        var api = prefix + $"/removal-queue/{request.RequestId}/directory-users";
        var before = (await Item(request.RequestId)).GetRawText();
        var result = await http.GetFromJsonAsync<JsonElement>(api, token);
        var found = result.GetProperty("processes").EnumerateArray().Single(user => user.GetProperty("pid").GetInt32() == owner.Id);
        Check(result.GetProperty("state").GetString() is "Ready" or "Partial" && found.GetProperty("startedAt").GetDateTimeOffset().UtcDateTime == owner.StartedAt && found.GetProperty("name").GetString() is { Length: > 0 } && !found.GetProperty("diagnosticProcess").GetBoolean(), "Exact owner identity missing");
        Check((await Item(request.RequestId)).GetRawText() == before, "Read-only diagnostics changed deletion intent");
        async Task Refused(string address, HttpStatusCode status)
        { using var response = await http.GetAsync(address, token); Check(response.StatusCode == status, "Directory-users guard: " + address + ": " + await response.Content.ReadAsStringAsync(token)); }
        await Refused($"/api/plugins/git-worktrees/projects/{otherId}/removal-queue/{request.RequestId}/directory-users", HttpStatusCode.NotFound);
        await Refused(prefix + $"/removal-queue/{Guid.NewGuid()}/directory-users", HttpStatusCode.NotFound);
        settings.Disabled = true;
        try { await Refused(api, HttpStatusCode.Forbidden); } finally { settings.Disabled = false; }
        if (args.Contains("--browser"))
        {
            var start = new ProcessStartInfo("node") { UseShellExecute = false };
            foreach (var argument in new[] { "tests/WorktreeRemovalQueueSmoke/directory-users-browser.mjs", app.Urls.Single(), projectId.ToString(), output, request.Directory, request.RequestId.ToString(), owner.Id.ToString() }) start.ArgumentList.Add(argument);
            using var browser = Process.Start(start)!; await browser.WaitForExitAsync(token); Check(browser.ExitCode == 0, "Directory-users Chrome scenario failed");
        }
        await owner.Release();
        result = await http.GetFromJsonAsync<JsonElement>(api, token);
        Check(result.GetProperty("state").GetString() is "Ready" or "Partial" && !result.GetProperty("processes").EnumerateArray().Any(user => user.GetProperty("pid").GetInt32() == owner.Id), "Cooperatively released helper still reported");
        Check((await Item(request.RequestId)).GetRawText() == before, "Owner exit/GET continued deletion");
        Directory.Move(request.Directory, request.Directory + "-original"); Directory.CreateDirectory(request.Directory);
        Directory.SetCreationTimeUtc(request.Directory, DateTime.UtcNow.AddDays(-1));
        await Refused(api, HttpStatusCode.Conflict);
        Directory.Delete(request.Directory, false); Directory.Move(request.Directory + "-original", request.Directory);
        await Decide(request.RequestId, "cancel"); await WaitState(request.RequestId, "Canceled");
        await Refused(api, HttpStatusCode.Conflict);
        Check(Directory.Exists(request.Directory), "Diagnostics/cancellation removed the residual folder");
        checks.Add("directory users: native exact CWD PID/start/name, real empty-folder partial, read-only GET, foreign/unknown/disabled/replaced/canceled guards, cooperative exit and fresh query without auto-delete");
    }
    async Task BrowserChecks()
    {
        var browser = await Broken("archive-browser"); var waiting = await Broken("archive-browser-wait"); var waitingFile = Path.Combine(waiting.Directory, "locked.txt"); await File.WriteAllTextAsync(waitingFile, "UI refusal must preserve", token);
        using var held = new FileStream(waitingFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var start = new ProcessStartInfo("node") { UseShellExecute = false };
        foreach (var argument in new[] { "tests/WorktreeRemovalQueueSmoke/archive-browser.mjs", app.Urls.Single(), projectId.ToString(), output, browser.Directory, waiting.Directory }) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!; await process.WaitForExitAsync(token); Check(process.ExitCode == 0, "Visible Chrome archived deletion failed");
        Check(!Directory.Exists(browser.Directory) && File.Exists(waitingFile), "Browser accepted deletion/canceled incomplete result diverged");
        var waitingId = (await Items()).Single(job => job.GetProperty("directory").GetString() == waiting.Directory).GetProperty("requestId").GetGuid(); // Browser creates its own durable RequestId.
        Check(choices.UniqueExternalIds.Count(id => id.Contains(waitingId.ToString("N"))) == 2, "Inline publication/reload/recovery duplicated the initial or partial-result decision");
        checks.Add("visible Chrome inline question during held/failed publication, restore/reload without duplicate, full archive/removal, addressed local loss consent/partial/defer/cancel, concrete first cause visible, wide/narrow/125%");
    }
}
async Task MissingChecks()
{
    foreach (var name in new[] { "missing", "missing-locked", "missing-staged", "missing-operation", "missing-reappeared", "missing-cancel", "missing-detached", "missing-index-changed", "missing-branch-changed" }) trees[name] = await Tree(name);
    await File.WriteAllTextAsync(Path.Combine(trees["missing-staged"], "file.txt"), "preserve staged content\n", token);
    await Git(trees["missing-staged"], "add", "file.txt");
    await Git(root, "worktree", "lock", "--", trees["missing-locked"]);
    var operationAdmin = await Git(trees["missing-operation"], "rev-parse", "--absolute-git-dir");
    await File.WriteAllTextAsync(Path.Combine(operationAdmin, "MERGE_HEAD"), head + "\n", token);
    var detachedHead = await Git(root, "commit-tree", head + "^{tree}", "-p", head, "-m", "unreferenced detached history");
    await Git(trees["missing-detached"], "checkout", "--detach", detachedHead);
    var changedBranchHead = await Git(root, "commit-tree", head + "^{tree}", "-p", head, "-m", "changed branch history");
    await Git(root, "update-ref", "refs/heads/feature/missing-branch-changed", changedBranchHead);
    foreach (var name in trees.Keys.Where(name => name.StartsWith("missing"))) Directory.Move(trees[name], trees[name] + "-moved");
    RemovalRequest Missing(string name) => Request(name) with { CleanupMissing = true };
    await Reject(prefix + "/removal-queue", Missing("missing-locked"), HttpStatusCode.Conflict);
    await Reject(prefix + "/removal-queue", Missing("missing-staged"), HttpStatusCode.Conflict);
    await Reject(prefix + "/removal-queue", Missing("missing-operation"), HttpStatusCode.Conflict);
    await Reject(prefix + "/removal-queue", Missing("missing-branch-changed"), HttpStatusCode.Conflict);
    await Reject(prefix + "/removal-queue", Missing("missing-detached") with { ExpectedHead = detachedHead, ExpectedBranch = null }, HttpStatusCode.Conflict);
    await Reject(prefix + "/removal-queue", Missing("missing") with { IncludeIgnored = true }, HttpStatusCode.BadRequest);
    await Reject(prefix + "/removal-queue", new RemovalRequest(Guid.NewGuid(), root, head, "main", CleanupMissing: true), HttpStatusCode.Conflict);
    if (OperatingSystem.IsWindows())
    {
        trees["missing-junction"] = await Tree("missing-junction");
        var path = trees["missing-junction"]; var target = path + "-target"; Directory.Move(path, target);
        var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var argument in new[] { "-NoProfile", "-Command", "New-Item -ItemType Junction -Path '" + path.Replace("'", "''") + "' -Target '" + target.Replace("'", "''") + "' | Out-Null" }) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!; var error = process.StandardError.ReadToEndAsync(); var stdout = process.StandardOutput.ReadToEndAsync(); await process.WaitForExitAsync(token);
        Check(process.ExitCode == 0, "Could not create owned junction fixture: " + await error); await stdout;
        Directory.Move(target, target + "-unavailable");
        Check(!Directory.Exists(target) && Directory.Exists(target + "-unavailable") && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0, "Junction target must be missing while the reparse-point itself remains");
        await Reject(prefix + "/removal-queue", Missing("missing-junction"), HttpStatusCode.Conflict);
    }
    var cleanup = Missing("missing"); var reappeared = Missing("missing-reappeared"); var canceled = Missing("missing-cancel"); var changed = Missing("missing-index-changed");
    using (var lease = new FileStream(Path.Combine(root, ".git", "todograph-plugin-mutation.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
    {
        await Post(prefix + "/removal-queue", cleanup); await Post(prefix + "/removal-queue", cleanup);
        await Reject(prefix + "/removal-queue", cleanup with { CleanupMissing = false }, HttpStatusCode.Conflict);
        await Post(prefix + "/removal-queue", reappeared); await Post(prefix + "/removal-queue", canceled); await Post(prefix + "/removal-queue", changed);
        await Post(prefix + $"/removal-queue/{canceled.RequestId}/cancel", new { requestId = Guid.NewGuid() });
        Directory.Move(trees["missing-reappeared"] + "-moved", trees["missing-reappeared"]);
        Directory.Move(trees["missing-index-changed"] + "-moved", trees["missing-index-changed"]);
        await File.WriteAllTextAsync(Path.Combine(trees["missing-index-changed"], "file.txt"), "changed after admission\n", token);
        await Git(trees["missing-index-changed"], "add", "file.txt");
        Directory.Move(trees["missing-index-changed"], trees["missing-index-changed"] + "-moved");
    }
    await WaitState(cleanup.RequestId, "Completed"); await WaitState(reappeared.RequestId, "Failed"); await WaitState(changed.RequestId, "Failed");
    var item = (await Items()).Single(item => item.GetProperty("requestId").GetGuid() == cleanup.RequestId);
    Check(item.GetProperty("cleanupMissing").GetBoolean(), "Queue lost cleanup consent");
    var archive = item.GetProperty("archivePath").GetString()!;
    using (var zip = ZipFile.OpenRead(archive)) Check(zip.GetEntry("HEAD") is not null && zip.GetEntry("index") is not null && zip.GetEntry("gitdir") is not null, "Registration metadata archive incomplete");
    var inventory = (await Git(root, "worktree", "list", "--porcelain", "-z")).Split('\0');
    Check(!inventory.Contains("worktree " + trees["missing"].Replace('\\', '/')) && inventory.Contains("worktree " + trees["missing-cancel"].Replace('\\', '/')), "Cleanup removed another registration or lost canceled intent");
    Check((await File.ReadAllTextAsync(Path.Combine(trees["missing"] + "-moved", "file.txt"), token)).Replace("\r\n", "\n") == "original\n", "Cleanup changed moved user files");
    Check((await File.ReadAllTextAsync(Path.Combine(trees["missing-reappeared"], "file.txt"), token)).Replace("\r\n", "\n") == "original\n", "Cleanup changed reappeared worktree");
    Check(await File.ReadAllTextAsync(Path.Combine(trees["missing-index-changed"] + "-moved", "file.txt"), token) == "changed after admission\n", "Cleanup lost staged changes");
    Directory.CreateDirectory(trees["missing"]); await File.WriteAllTextAsync(Path.Combine(trees["missing"], "replacement.txt"), "keep replacement", token);
    await Post(prefix + "/removal-queue", cleanup);
    Check(File.Exists(Path.Combine(trees["missing"], "replacement.txt")), "Completed cleanup replay touched replacement");
    checks.Add("missing registration: explicit consent/replay, ZIP metadata, moved files and branches preserved; main/locked/staged/Git-operation/detached/reappeared/index-change guards; cancellation");
}
RemovalRequest Request(string name) => new(Guid.NewGuid(), trees[name], head, "feature/" + name);
async Task<string> Tree(string name, string? path = null)
{ path ??= Path.Combine(nestedLayout ? Path.Combine(root, ".worktrees") : output, "копия " + name); await Git(root, "-c", "branch.autoSetupMerge=false", "worktree", "add", "--no-track", "-b", "feature/" + name, path, "main"); return path; }
async Task<JsonElement> Post(string path, object body)
{ using var response = await http.PostAsJsonAsync(path, body, token); var text = await response.Content.ReadAsStringAsync(token); Check(response.IsSuccessStatusCode, path + ": " + text); return JsonDocument.Parse(text).RootElement.Clone(); }
async Task Reject(string path, object body, HttpStatusCode expected)
{ using var response = await http.PostAsJsonAsync(path, body, token); Check(response.StatusCode == expected, $"Expected {expected}: {path} {await response.Content.ReadAsStringAsync(token)}"); }
async Task<JsonElement[]> Items()
{ using var response = await http.GetAsync(prefix + "/removal-queue", token); Check(response.IsSuccessStatusCode, "Queue GET failed: " + response.StatusCode + " " + await response.Content.ReadAsStringAsync(token)); return (await response.Content.ReadFromJsonAsync<JsonElement>(token)).GetProperty("items").EnumerateArray().ToArray(); }
async Task<string?> State(Guid id) => (await Items()).Single(job => job.GetProperty("requestId").GetGuid() == id).GetProperty("state").GetString();
Task WaitState(Guid id, string state) => WaitFor(async () => await State(id) == state, id + " → " + state);
async Task WaitFor(Func<Task<bool>> ready, string name)
{ var stop = DateTimeOffset.UtcNow.AddSeconds(60); while (DateTimeOffset.UtcNow < stop) { if (await ready()) return; await Task.Delay(100, token); } throw new Exception("Timed out: " + name + "; " + string.Join("; ", (await Items()).Select(job => job.GetRawText()))); }
static void Check(bool value, string message) { if (!value) throw new Exception(message); }
static async Task<string> Git(string directory, params string[] args)
{ var start = new ProcessStartInfo("git") { WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true }; foreach (var arg in args) start.ArgumentList.Add(arg); using var process = Process.Start(start)!; var stdout = process.StandardOutput.ReadToEndAsync(); var stderr = process.StandardError.ReadToEndAsync(); await process.WaitForExitAsync(); if (process.ExitCode != 0) throw new Exception(await stderr); return (await stdout).Trim(); }
public sealed record RemovalRequest(Guid RequestId, string Directory, string? ExpectedHead, string? ExpectedBranch,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool IncludeIgnored = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool CleanupMissing = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool ArchiveUnavailable = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Permanent = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] Guid? Replaces = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool ArchiveWorktree = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool DeleteBranch = false);
public sealed class ForbiddenPlanningAgent : IPluginWorktreePlanningAgent
{
    public Task<string> PlanAsync(Guid requestId, string directory, string model, string? variant, string context, string stateDirectory, CancellationToken token) =>
        throw new InvalidOperationException("Removal fixture must never invoke AI worktree planning.");
}
public sealed class ControlledProjects(Guid project, Guid other, string root) : IPluginProjectContext
{
    private string? held; private TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Entered { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public HashSet<string> Busy { get; } = [];
    public void Hold(string path) { held = path; Entered = new(TaskCreationOptions.RunContinuationsAsynchronously); release = new(TaskCreationOptions.RunContinuationsAsynchronously); }
    public void Release() { held = null; release.TrySetResult(); }
    public Task<string> RepositoryAsync(Guid id, CancellationToken token) => id == project || id == other ? Task.FromResult(root) : throw new KeyNotFoundException();
    public async Task DemandIdleAsync(Guid id, string directory, CancellationToken token)
    { if (Busy.Contains(directory)) throw new InvalidOperationException("Fixture: активный процесс"); if (directory == held) { Entered.TrySetResult(); await release.Task.WaitAsync(token); } }
}
public sealed class Settings : IPluginProjectSettings
{
    public volatile bool Disabled;
    public Task<IReadOnlySet<string>> DisabledAsync(Guid id, CancellationToken token) => Task.FromResult<IReadOnlySet<string>>(Disabled ? new HashSet<string> { "git-worktrees" } : new HashSet<string>());
    public Task SetEnabledAsync(Guid id, string pluginId, bool enabled, CancellationToken token) { Disabled = !enabled; return Task.CompletedTask; }
}
public sealed class ArchiveFixtureClock : TimeProvider
{
    private long ticks = DateTimeOffset.UtcNow.UtcTicks;
    public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref ticks), TimeSpan.Zero);
    public void Set(DateTimeOffset value) => Interlocked.Exchange(ref ticks, value.UtcTicks);
}
public sealed class ChoiceFixture : IInboxChoiceRequests
{
    private readonly object gate = new(); private readonly Dictionary<string, (PublishChoiceRequest Draft, InboxChoiceRequest Value)> requests = [];
    public volatile bool FailDelivery; public volatile bool LosePublishResponse; public volatile bool HoldDelivery;
    public TaskCompletionSource? PublishEntered;
    public string[] UniqueExternalIds { get { lock (gate) return requests.Keys.ToArray(); } }
    public HashSet<long> Resolved { get; } = [];
    public async Task<InboxChoiceRequest> PublishAsync(PublishChoiceRequest request, CancellationToken token)
    {
        while (HoldDelivery) { PublishEntered?.TrySetResult(); await Task.Delay(25, token); }
        lock (gate)
        {
            if (FailDelivery) throw new HttpRequestException("Fixture: AInbox unavailable");
            if (!requests.TryGetValue(request.ExternalId, out var entry)) { entry = (request, new(requests.Count + 1, request.ExternalId, "pending", null)); requests.Add(request.ExternalId, entry); }
            if (JsonSerializer.Serialize(entry.Draft) != JsonSerializer.Serialize(request)) throw new InvalidOperationException("Same external ID changed its addressed draft");
            if (LosePublishResponse) { LosePublishResponse = false; throw new HttpRequestException("Fixture: lost publish response after durable admission"); }
            return entry.Value;
        }
    }
    public Task<IReadOnlyList<InboxChoiceRequest>> ListAsync(string? status, CancellationToken token) { lock (gate) return Task.FromResult<IReadOnlyList<InboxChoiceRequest>>(requests.Values.Select(entry => entry.Value).Where(value => status is null || value.Status == status).ToArray()); }
    public Task<InboxChoiceRequest> ReplyAsync(long id, string optionId, CancellationToken token)
    {
        lock (gate)
        {
            var pair = requests.Single(pair => pair.Value.Value.Id == id); var (draft, value) = pair.Value;
            if (!draft.Options.Any(option => option.Id == optionId) || value.Reply is not null && value.Reply.OptionId != optionId || value.Status == "cancelled") throw new InvalidOperationException("Stale AInbox reply");
            if (value.Reply is null) value = value with { Status = "answered", Reply = new(optionId, null, "consumerApi") };
            requests[pair.Key] = (draft, value); return Task.FromResult(value);
        }
    }
    public Task ResolveAsync(long id, string optionId, string outcome, string? message, CancellationToken token)
    { lock (gate) { var pair = requests.Single(pair => pair.Value.Value.Id == id); if (pair.Value.Value.Reply?.OptionId != optionId) throw new InvalidOperationException("Wrong addressed reply"); requests[pair.Key] = (pair.Value.Draft, pair.Value.Value with { Status = outcome }); Resolved.Add(id); return Task.CompletedTask; } }
    public Task CancelAsync(long id, CancellationToken token)
    { lock (gate) { if (FailDelivery) throw new HttpRequestException("Fixture: AInbox cancel unavailable"); var pair = requests.Single(pair => pair.Value.Value.Id == id); requests[pair.Key] = (pair.Value.Draft, pair.Value.Value with { Status = "cancelled" }); return Task.CompletedTask; } }
}
