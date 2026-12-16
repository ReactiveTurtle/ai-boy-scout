using System.Diagnostics;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using GitWorkspaces;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Plugins;
using ModuleContracts.Inbox;
using TodoGraph.Plugins.Host;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")) || args.Length < 3) throw new Exception("Use invoke-verify; prepared tasks, prepared git-worktrees, NEW output; optional --browser.");
var output = Path.GetFullPath(args[2]); if (Directory.Exists(output)) throw new Exception("Use NEW output."); Directory.CreateDirectory(output);
var packages = Path.Combine(output, "plugins"); Copy(args[0], Path.Combine(packages, "tasks")); Copy(args[1], Path.Combine(packages, "git-worktrees"));
var first = Guid.Parse("11111111-1111-1111-1111-111111111111"); var second = Guid.Parse("22222222-2222-2222-2222-222222222222");
var repos = new Dictionary<Guid, string> { [first] = Path.Combine(output, "repo-one"), [second] = Path.Combine(output, "repo-two") };
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(8)); var token = deadline.Token;
foreach (var root in repos.Values)
{ Directory.CreateDirectory(root); await Git(root, "init", "--initial-branch=main"); await Git(root, "config", "user.name", "Owned fixture"); await Git(root, "config", "user.email", "fixture@example.invalid"); await File.WriteAllTextAsync(Path.Combine(root, "file.txt"), "fixture\n", token); await Git(root, "add", "file.txt"); await Git(root, "commit", "-m", "Owned fixture baseline"); }
var settings = new Settings(); var planner = new Planner(); var choices = new ChoicesFixture(); var monitoring = new MonitoringFixture { SprintScenario = true, StatusScenario = args.Contains("--status-selection") || args.Contains("--terminal-policy"), TerminalScenario = args.Contains("--terminal-policy"), StatusGeneration = 0, SprintClosed = false };
const string secret = "owned-worktree-jira-fixture-not-a-credential";
var jiraBuilder = WebApplication.CreateSlimBuilder(); jiraBuilder.Logging.ClearProviders(); jiraBuilder.WebHost.UseUrls("http://127.0.0.1:0"); await using var jira = jiraBuilder.Build(); monitoring.Map(jira, secret); new SourceFixture().Map(jira, secret);
jira.MapGet("/jira/rest/api/2/myself", () => new { key = "stable-person", name = "person", displayName = "Fixture user", active = true }); await jira.StartAsync(token);
var jiraUrl = jira.Urls.Single() + "/jira";
for (var round = 0; round < 2; round++)
{
    await using var app = Build(); await app.Services.InitializeGitWorkspaceRegistryAsync(token); await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(25) };
    var prefix = $"/api/plugins/tasks/projects/{first}";
    const string board = "/api/plugins/tasks/board";
    async Task<JsonObject> Get(string path) => await http.GetFromJsonAsync<JsonObject>(path, token) ?? throw new Exception("Missing JSON");
    async Task<JsonObject> Post(string path, object input, int status = 200)
    { using var response = await http.PostAsJsonAsync(path, input, token); var text = await response.Content.ReadAsStringAsync(token); Check((int)response.StatusCode == status, $"Expected{status}, got{response.StatusCode}: {text}"); return JsonNode.Parse(text)!.AsObject(); }
    async Task<JsonObject> Until(Func<JsonObject, bool> condition, string path)
    { for (var n = 0; n < 1000; n++) { var value = await Get(path); if (condition(value)) return value; await Task.Delay(150, token); } throw new Exception("State not reached: " + path); }
    var catalog = await Get("/api/plugins"); Check(catalog["errors"]!.AsArray().Count == 0, "Plugin load error: " + catalog);
    if (round == 1)
    { var restored = await Get(board + "/jira/monitor"); Check(restored["monitor"]!["items"]!.AsArray().Any(row => row!["issue"]!["id"]!.GetValue<string>() == "9001" && row["worktree"] is not null), "Restart lost link"); if (args.Contains("--terminal-policy")) Check((await Get(board + "/jira/statuses"))["items"]!.AsArray().All(row => row!["terminal"]?.GetValue<bool>() == true), "Restart lost terminal policy"); if (args.Contains("--mr-recovery")) Check((await Get(prefix + "/jira/issues/9001/mr-recovery"))["recovery"]?["state"]?.GetValue<string>() == "Canceled", "Restart lost addressed MR recovery"); await app.StopAsync(token); break; }
    await Until(value => value["ready"]?.GetValue<bool>() == true, board + "/status");
    await Post(board + "/jira/setup", new { requestId = Guid.NewGuid(), expectedRevision = 0, sourceUrl = jiraUrl + "/secure/RapidBoard.jspa?rapidView=58&quickFilter=3451" });
    await Post(board + "/jira/monitor", new { requestId = Guid.NewGuid(), expectedRevision = 0, action = "start" });
    var monitor = await Until(value => value["monitor"]?["items"]?.AsArray().Count == 51, board + "/jira/monitor");
    Check(monitor["monitor"]!["items"]!.AsArray().All(row => row!["worktree"] is null), "Unrequested auto-link occurred");
    if (args.Contains("--loading"))
    {
        monitor = await Until(value => value["monitor"]?["loading"]?["discovery"]?.GetValue<string>() == "scheduled" && value["monitor"]?["loading"]?["refresh"]?.GetValue<string>() == "scheduled", board + "/jira/monitor");
        var oldItems = monitor["monitor"]!["items"]!.DeepClone(); var reads = monitoring.Batches;
        await Post(board + "/jira/monitor", new { requestId = Guid.NewGuid(), expectedRevision = monitor["monitor"]!["revision"]!.GetValue<int>(), action = "discover" });
        var discovered = await Until(value => value["monitor"]?["loading"]?["lastDiscoveryAt"]?.GetValue<string>() != monitor["monitor"]?["loading"]?["lastDiscoveryAt"]?.GetValue<string>(), board + "/jira/monitor");
        Check(monitoring.Batches == reads && JsonNode.DeepEquals(oldItems, discovered["monitor"]!["items"]), "New-only discovery refreshed known task details/timestamps");
        monitoring.HoldIssueId = 9002;
        await Post(board + "/jira/monitor", new { requestId = Guid.NewGuid(), expectedRevision = discovered["monitor"]!["revision"]!.GetValue<int>(), action = "refreshKnown" });
        await monitoring.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15), token);
        var partial = await Get(board + "/jira/monitor");
        Check(partial["monitor"]!["items"]![0]!["readAt"]!.GetValue<string>() != oldItems[0]!["readAt"]!.GetValue<string>() && partial["monitor"]!["items"]![1]!["readAt"]!.GetValue<string>() == oldItems[1]!["readAt"]!.GetValue<string>(), "Held task hid first ready result or advanced its own timestamp");
        await Post(board + "/jira/monitor", new { requestId = Guid.NewGuid(), expectedRevision = partial["monitor"]!["revision"]!.GetValue<int>(), action = "pause" });
        monitoring.HoldIssueId = null; monitoring.Release.TrySetResult();
        await Until(value => value["active"]?.GetValue<bool>() == false, board + "/jira/monitor");
        var paused = await Get(board + "/jira/monitor");
        Check(paused["monitor"]!["items"]![1]!["readAt"]!.GetValue<string>() == oldItems[1]!["readAt"]!.GetValue<string>(), "Late read overwrote pause");
        await File.WriteAllTextAsync(Path.Combine(output, "loading-http.json"), JsonSerializer.Serialize(new { passed = true, actualPrivateHttp = true, lightKnownScanNoDetail = true, firstResultBeforeHeldSecond = true, stalePauseGuard = true, noLiveJira = true }), token);
    }
    if (args.Contains("--status-selection"))
    {
        var pagePath = board + "/jira/monitor/page";
        var selected = await Get(pagePath + "?statusIds=3&statusIds=4");
        Check(selected["page"]!["total"]!.GetValue<int>() == 51 && selected["monitor"]!["items"]!.AsArray().Count == 25, "HTTP repeated statusIds did not select union before page");
        var single = await Get(pagePath + "?statusIds=4"); var old = await Get(pagePath + "?statusId=4");
        Check(single["page"]!["total"]!.GetValue<int>() == 25 && old["page"]!["total"]!.GetValue<int>() == 25, "Single old/new query parity changed");
        var none = await Get(pagePath + "?statusIds=");
        Check(none["page"]!["total"]!.GetValue<int>() == 0 && none["page"]!["statuses"]!.AsArray().Sum(row => row!["count"]!.GetValue<int>()) == 51, "HTTP empty sentinel silently became all or lost counts");
        using var invalidSelection = await http.GetAsync(pagePath + "?statusId=3&statusIds=4", token); Check((int)invalidSelection.StatusCode == 400, "Conflicting selection queries not rejected");
    }
    if (args.Contains("--mr-recovery"))
    {
        var recoveryPath = prefix + "/jira/issues/9001/mr-recovery";
        var recoveryInput = new { requestId = Guid.NewGuid(), expectedRevision = 0, target = new { stage = "candidates", url = "https://git.example/group/repo/-/merge_requests/12" } };
        var recovery = await Post(recoveryPath, recoveryInput);
        Check(recovery["recovery"]?["state"]?.GetValue<string>() == "WaitingDecision", "Missing MR owner did not preserve addressed context");
        var replay = await Post(recoveryPath, recoveryInput);
        Check(replay["recovery"]?["requestId"]?.GetValue<string>() == recoveryInput.requestId.ToString(), "Replay created another MR recovery");
        await Post($"/api/plugins/tasks/projects/{second}/jira/issues/9001/mr-recovery", recoveryInput, 403);
        recovery = await Until(value => value["recovery"]?["problem"]?["decisionId"] is not null, recoveryPath);
        await Post(recoveryPath + "/" + recoveryInput.requestId + "/reply", new { requestId = Guid.NewGuid(), decisionId = recovery["recovery"]!["problem"]!["decisionId"]!.GetValue<long>(), optionId = "cancel" });
        await Until(value => value["recovery"]?["state"]?.GetValue<string>() == "Canceled", recoveryPath);
        var after = await Get(board + "/jira/monitor");
        Check(after["monitor"]!["items"]!.AsArray().Single(row => row!["issue"]!["id"]!.GetValue<string>() == "9001")!["worktree"] is null, "MR recovery changed link without user link action");
    }
    var trees = await Until(value => value["loaded"]?.GetValue<bool>() == true, prefix + "/worktrees");
    var tree = trees["items"]![0]!; var link = new { pluginId = trees["pluginId"]!.GetValue<string>(), directory = tree["directory"]!.GetValue<string>(), branch = tree["branch"]?.GetValue<string>() };
    var linkInput = new { requestId = Guid.NewGuid(), expectedRevision = 0, worktree = link };
    await Post(prefix + "/jira/issues/9001/worktree", linkInput); await Post(prefix + "/jira/issues/9001/worktree", linkInput);
    await Post($"/api/plugins/tasks/projects/{second}/jira/issues/9001/worktree", linkInput, 403);
    await Post(prefix + "/jira/issues/9001/worktree", linkInput with { requestId = Guid.NewGuid() }, 409);
    await Post(prefix + "/jira/issues/9002/worktree", new { requestId = Guid.NewGuid(), expectedRevision = 0, worktree = new { pluginId = link.pluginId, directory = repos[second], branch = "main" } }, 409);
    using (var isolated = await http.GetAsync($"/api/plugins/tasks/projects/{second}/receipts/{linkInput.requestId}", token)) Check((int)isolated.StatusCode == 404, "Receipt crossed project");
    var createPath = prefix + "/jira/issues/9002/creation";
    var create = new { requestId = Guid.NewGuid(), expectedRevision = 0, description = "Сделай только worktree", model = "fixture/commit-message", variant = (string?)null, previousRequestId = (Guid?)null };
    planner.Hold = true; planner.Entered = new(TaskCreationOptions.RunContinuationsAsynchronously); planner.Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    var watch = Stopwatch.StartNew(); await Post(createPath, create); Check(watch.Elapsed < TimeSpan.FromSeconds(10), "Creation submit waited for AI"); await planner.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
    await Post(createPath, create); Check(planner.Calls == 1, "Explicit replay repeated AI");
    await Post($"/api/plugins/tasks/projects/{second}/jira/issues/9002/creation", create, 403);
    var queuedIds = new List<(string Issue, Guid Request)>();
    for (var id = 9010; id < 9026; id++) { var requestId = Guid.NewGuid(); await Post(prefix + $"/jira/issues/{id}/creation", create with { requestId = requestId }); queuedIds.Add((id.ToString(), requestId)); }
    var rejectedId = Guid.NewGuid();
    var rejected = await Post(prefix + "/jira/issues/9006/creation", create with { requestId = rejectedId });
    Check(rejected["creation"]!["state"]!.GetValue<string>() == "Unknown" && planner.Calls == 1, "Full queue started more work or lost original uncertain intent");
    foreach (var queued in queuedIds) await Post(prefix + $"/jira/issues/{queued.Issue}/creation/cancel", new { requestId = Guid.NewGuid(), originalId = queued.Request });
    using (var direct = await http.PostAsJsonAsync($"/api/plugins/git-worktrees/projects/{first}/creation-jobs", new { requestId = Guid.NewGuid(), description = "bypass", model = "fixture/commit-message" }, token)) Check((int)direct.StatusCode == 403, "Direct public command bypass accepted");
    using (var competing = await http.PostAsJsonAsync($"/api/plugins/git-worktrees/projects/{second}/create-ai", new { requestId = Guid.NewGuid(), description = "competitor", model = "fixture/commit-message", variant = (string?)null, previousRequestId = (Guid?)null }, token)) Check((int)competing.StatusCode == 409, "Private API bypassed shared AI admission");
    planner.Hold = false; planner.Release.TrySetResult();
    var completed = await Until(value => value["creation"]?["state"]?.GetValue<string>() == "Created", createPath);
    var directory = completed["creation"]!["directory"]!.GetValue<string>(); Check(Directory.Exists(directory), "Creator did not create actual worktree");
    Check(await Git(directory, "rev-parse", "--abbrev-ref", "@{upstream}", allowFailure: true) == "", "New worktree has upstream");
    await Post(createPath, create); Check(planner.Calls == 1, "Completed replay repeated AI");
    var retryInput = new { requestId = Guid.NewGuid(), originalId = rejectedId };
    await Post(prefix + "/jira/issues/9006/creation/retry", retryInput);
    await Until(value => value["creation"]?["state"]?.GetValue<string>() == "Created", prefix + "/jira/issues/9006/creation");
    var afterRetry = planner.Calls;
    await Post(prefix + "/jira/issues/9006/creation/retry", retryInput);
    Check(planner.Calls == afterRetry, "Addressed retry was replayed as a new creation");
    planner.Question = true;
    var questionPath = prefix + "/jira/issues/9003/creation"; var questionId = Guid.NewGuid(); await Post(questionPath, create with { requestId = questionId });
    await Until(value => value["creation"]?["state"]?.GetValue<string>() == "Question", questionPath); planner.Question = false;
    await Post(questionPath, create with { requestId = Guid.NewGuid(), description = "База main", previousRequestId = questionId });
    await Until(value => value["creation"]?["state"]?.GetValue<string>() == "Created", questionPath);
    planner.Hold = true; planner.Entered = new(TaskCreationOptions.RunContinuationsAsynchronously); planner.Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    var conflictPath = prefix + "/jira/issues/9005/creation"; await Post(conflictPath, create with { requestId = Guid.NewGuid() });
    await planner.Entered.Task.WaitAsync(TimeSpan.FromSeconds(10), token);
    await Post(prefix + "/jira/issues/9005/worktree", linkInput with { requestId = Guid.NewGuid() });
    planner.Hold = false; planner.Release.TrySetResult();
    await Until(value => value["creation"]?["state"]?.GetValue<string>() == "CreatedUnlinked", conflictPath);
    var protectedLink = (await Get(board + "/jira/monitor"))["monitor"]!["items"]!.AsArray().Single(row => row!["issue"]!["id"]!.GetValue<string>() == "9005")!["worktree"]!;
    Check(protectedLink["directory"]!.GetValue<string>() == link.directory, "Creation overwrote a newer explicit link");
    var beforeBlocked = planner.Calls; choices.Available = false; await settings.SetEnabledAsync(first, "git-worktrees", false, token);
    var blockedId = Guid.NewGuid(); var blockedPath = prefix + "/jira/issues/9008/creation"; var blocked = await Post(blockedPath, create with { requestId = blockedId });
    Check(blocked["creation"]!["state"]!.GetValue<string>() == "WaitingDecision" && blocked["creation"]!["problem"]!["delivery"]!.GetValue<string>() == "Undelivered" && planner.Calls == beforeBlocked, "Unavailable owner/AInbox was bypassed or intent lost");
    choices.Available = true; blocked = await Until(value => value["creation"]?["problem"]?["decisionId"] is not null, blockedPath);
    await settings.SetEnabledAsync(first, "git-worktrees", true, token);
    await Post(blockedPath + "/reply", new { requestId = Guid.NewGuid(), originalId = blockedId, decisionId = blocked["creation"]!["problem"]!["decisionId"]!.GetValue<long>(), optionId = "retry" });
    await Until(value => value["creation"]?["state"]?.GetValue<string>() == "Created", blockedPath);
    await settings.SetEnabledAsync(first, "git-worktrees", false, token);
    var deferId = Guid.NewGuid(); var deferPath = prefix + "/jira/issues/9009/creation"; var deferred = await Post(deferPath, create with { requestId = deferId });
    var oldDecision = deferred["creation"]!["problem"]!["decisionId"]!.GetValue<long>();
    await Post(deferPath + "/reply", new { requestId = Guid.NewGuid(), originalId = deferId, decisionId = oldDecision, optionId = "defer" });
    Check((await Get(deferPath))["creation"]!["state"]!.GetValue<string>() == "Deferred", "Defer lost intent");
    var beforeReplay = planner.Calls;
    await Post(deferPath, create with { requestId = deferId });
    Check((await Get(deferPath))["creation"]!["state"]!.GetValue<string>() == "Deferred" && planner.Calls == beforeReplay, "Replay bypassed explicit deferral");
    await Post(deferPath + "/resume", new { requestId = Guid.NewGuid(), originalId = deferId });
    deferred = await Until(value => value["creation"]?["problem"]?["decisionId"] is not null && value["creation"]!["problem"]!["decisionId"]!.GetValue<long>() != oldDecision, deferPath);
    await Post(deferPath + "/reply", new { requestId = Guid.NewGuid(), originalId = deferId, decisionId = deferred["creation"]!["problem"]!["decisionId"]!.GetValue<long>(), optionId = "cancel" });
    Check((await Get(deferPath))["creation"]!["state"]!.GetValue<string>() == "Canceled", "Decline did not cancel unsent creation");
    await settings.SetEnabledAsync(first, "git-worktrees", true, token);
    var legacyPath = $"/api/plugins/git-worktrees/projects/{second}/create-ai";
    var legacyInput = new { requestId = Guid.NewGuid(), create.description, create.model, create.variant, create.previousRequestId };
    var legacy = await Post(legacyPath, legacyInput);
    Check(legacy["state"]!.GetValue<string>() == "Completed" && legacy["result"]!["kind"]!.GetValue<string>() == "Created", "Existing private AI creation regressed");
    var afterLegacy = planner.Calls;
    await Post(legacyPath, legacyInput);
    Check(planner.Calls == afterLegacy, "Existing private creation replay repeated AI");
    Check(planner.Maximum == 1, "Shared owner admission allowed multiple planners");
    if (args.Contains("--owner-ui"))
    {
        var ownerPrefix = $"/api/plugins/git-worktrees/projects/{first}";
        async Task<Guid> OpenUi(string issue)
        {
            var value = await Post(prefix + $"/jira/issues/{issue}/creation/open", new { requestId = Guid.NewGuid(), expectedRevision = 0 });
            Check(value["surface"]?["slot"]?.GetValue<string>() == "repository.toolbar" && value["surface"]?["element"]?.GetValue<string>() == "tg-worktree-create", "Owner creation UI not declared");
            Check(value["surface"]!["description"]!.GetValue<string>().Contains("MONITOR-"), "Jira context not passed to owner form");
            return Guid.Parse(value["surface"]!["bindingId"]!.GetValue<string>());
        }
        async Task Track(Guid binding, Guid native, string kind = "ai", Guid? previous = null)
        {
            var ack = await Post(ownerPrefix + "/creation-ui/track", new { consumerId = "tasks", consumerContract = "1.0", tracking = new { requestId = native, bindingId = binding, kind, previousRequestId = previous, model = kind == "ai" ? "fixture/commit-message" : "", variant = (string?)null } });
            Check(ack["statusCode"]!.GetValue<int>() == 200 && ack["body"]!["state"]!.GetValue<string>() == "Completed", "Owner tracking not acknowledged: " + ack);
        }
        var binding = await OpenUi("9030"); var native = Guid.NewGuid(); await Track(binding, native);
        await Post($"/api/plugins/tasks/projects/{second}/jira/issues/9030/creation/open", new { requestId = binding, expectedRevision = 0 }, 403);
        var foreignTrack = await Post($"/api/plugins/git-worktrees/projects/{second}/creation-ui/track", new { consumerId = "tasks", consumerContract = "1.0", tracking = new { requestId = native, bindingId = binding, kind = "ai", previousRequestId = (Guid?)null, model = "fixture/commit-message", variant = (string?)null } });
        Check(foreignTrack["statusCode"]!.GetValue<int>() == 403, "Caller-bound tracking replay crossed native project");
        Check((await Get(prefix + "/jira/issues/9030/creation"))["creation"]!["state"]!.GetValue<string>() == "Unknown", "Tracking inferred completion");
        await Post(ownerPrefix + "/create-ai", legacyInput with { requestId = native });
        await Until(value => value["creation"]?["state"]?.GetValue<string>() == "Created", prefix + "/jira/issues/9030/creation");
        var uiCalls = planner.Calls; await Track(binding, native); await Post(ownerPrefix + "/create-ai", legacyInput with { requestId = native }); Check(planner.Calls == uiCalls, "Owner UI replay repeated AI");
        using (var spoof = await http.PostAsJsonAsync(prefix + "/worktree-creation/track", new { requestId = Guid.NewGuid(), bindingId = binding, kind = "ai", previousRequestId = (Guid?)null, model = "fixture/commit-message", variant = (string?)null }, token)) Check((int)spoof.StatusCode == 403, "Direct tracking bypass accepted");
        planner.Question = true; var questionBinding = await OpenUi("9031"); var questionNative = Guid.NewGuid(); await Track(questionBinding, questionNative);
        await Post(ownerPrefix + "/create-ai", legacyInput with { requestId = questionNative });
        await Until(value => value["creation"]?["state"]?.GetValue<string>() == "Question", prefix + "/jira/issues/9031/creation");
        planner.Question = false; var nextNative = Guid.NewGuid(); await Track(questionBinding, nextNative, previous: questionNative);
        await Post(ownerPrefix + "/create-ai", legacyInput with { requestId = nextNative, previousRequestId = questionNative, description = "База main" });
        await Until(value => value["creation"]?["state"]?.GetValue<string>() == "Created", prefix + "/jira/issues/9031/creation");
        var manualBinding = await OpenUi("9032"); var manualNative = Guid.NewGuid(); await Track(manualBinding, manualNative, "manual");
        var sha = await Git(repos[first], "rev-parse", "HEAD");
        await Post(ownerPrefix + "/create", new { requestId = manualNative, mode = "new", branch = "feature/owner-ui-manual", directoryName = "owner-ui-manual", startCommit = sha });
        await Until(value => value["creation"]?["state"]?.GetValue<string>() == "Created", prefix + "/jira/issues/9032/creation");
        var conflictBinding = await OpenUi("9033"); var conflictNative = Guid.NewGuid(); await Track(conflictBinding, conflictNative, "manual");
        await Post(prefix + "/jira/issues/9033/worktree", new { requestId = Guid.NewGuid(), expectedRevision = 0, worktree = (object?)null });
        await Post(ownerPrefix + "/create", new { requestId = conflictNative, mode = "new", branch = "feature/owner-ui-conflict", directoryName = "owner-ui-conflict", startCommit = sha });
        await Until(value => value["creation"]?["state"]?.GetValue<string>() == "CreatedUnlinked", prefix + "/jira/issues/9033/creation");
        var beforeUiBlocked = planner.Calls;
        await settings.SetEnabledAsync(first, "git-worktrees", false, token); choices.Available = false;
        var unavailable = await Post(prefix + "/jira/issues/9034/creation/open", new { requestId = Guid.NewGuid(), expectedRevision = 0 });
        Check(unavailable["surface"] is null && unavailable["creation"]!["problem"]!["delivery"]!.GetValue<string>() == "Undelivered", "Owner UI absence/AInbox error was hidden");
        choices.Available = true;
        unavailable = await Until(value => value["creation"]?["problem"]?["decisionId"] is not null, prefix + "/jira/issues/9034/creation");
        var unavailableId = Guid.Parse(unavailable["creation"]!["requestId"]!.GetValue<string>());
        await settings.SetEnabledAsync(first, "git-worktrees", true, token);
        await Post(prefix + "/jira/issues/9034/creation/reply", new { requestId = Guid.NewGuid(), originalId = unavailableId, decisionId = unavailable["creation"]!["problem"]!["decisionId"]!.GetValue<long>(), optionId = "retry" });
        await Until(value => value["creation"]?["state"]?.GetValue<string>() == "Draft", prefix + "/jira/issues/9034/creation");
        Check(await OpenUi("9034") == unavailableId && planner.Calls == beforeUiBlocked, "Restored UI executed creation or lost original binding");
        await File.WriteAllTextAsync(Path.Combine(output, "owner-ui-result.json"), JsonSerializer.Serialize(new { passed = true, actualOwnerApi = true, ai = true, question = true, manual = true, cas = true, replay = true, spoofBlocked = true, ainboxUnavailableRestore = true, restoredOpenDoesNotExecute = true, fakePlanner = true, uiBrowserChecked = false }), token);
    }
    var state = await Get(board + "/jira/monitor");
    await Post(board + "/jira/monitor", new { requestId = Guid.NewGuid(), expectedRevision = state["monitor"]!["revision"]!.GetValue<int>(), action = "pause" });
    if (args.Contains("--terminal-policy"))
    {
        var before = await Get(board + "/jira/monitor"); var statuses = await Get(board + "/jira/statuses");
        Check(statuses["items"]!.AsArray().All(row => row!["terminal"] is null), "Legacy status defaults are not false/omitted");
        var input = new { requestId = Guid.NewGuid(), expectedRevision = statuses["revision"]!.GetValue<int>(), rules = statuses["items"]!.AsArray().Select(row => new { id = row!["id"]!.GetValue<string>(), color = row["color"]!.GetValue<string>(), terminal = true }).ToArray() };
        await Post(board + "/jira/statuses", input); await Post(board + "/jira/statuses", input);
        var changed = await Get(board + "/jira/monitor");
        Check(changed["monitor"]!["revision"]!.GetValue<int>() == before["monitor"]!["revision"]!.GetValue<int>() + 1 && JsonNode.DeepEquals(changed["monitor"]!["items"], before["monitor"]!["items"]), "Terminal save/replay changed history/links or invalidated revision twice");
        var batches = monitoring.Batches;
        await Post(board + "/jira/monitor", new { requestId = Guid.NewGuid(), expectedRevision = changed["monitor"]!["revision"]!.GetValue<int>(), action = "refresh" });
        await Until(value => value["monitor"]?["lastCycleAt"]?.GetValue<string>() != changed["monitor"]?["lastCycleAt"]?.GetValue<string>(), board + "/jira/monitor");
        var after = await Get(board + "/jira/monitor");
        Check(monitoring.Batches == batches && JsonNode.DeepEquals(before["monitor"]!["items"], after["monitor"]!["items"]), "Terminal cycle refreshed known tasks or removed links/history");
        await Post(board + "/jira/monitor", new { requestId = Guid.NewGuid(), expectedRevision = after["monitor"]!["revision"]!.GetValue<int>(), action = "pause" });
        await File.WriteAllTextAsync(Path.Combine(output, "terminal-policy-http.json"), JsonSerializer.Serialize(new { passed = true, actualPrivateHttp = true, terminalDefaultsFalse = true, saveReplay = true, historyLinksRetained = true, terminalCycleSkipsKnown = true, noLiveJira = true }), token);
    }
    await File.WriteAllTextAsync(Path.Combine(output, "before-browser.json"), JsonSerializer.Serialize(new { passed = true, actualPrivateApis = true, realGitCreator = true, noAutoLink = true, cas = true, idempotentCreate = true, queueBound = 16, queuedCancel = true, privateApiSharesAdmission = true, question = true, createdUnlinkedProtectsNewLink = true, ainboxUnavailableRetryDeferDecline = true, planner.Maximum, planner.Calls, collectionsChecked = false }), token);
    if (args.Contains("--browser"))
    { Check((await http.GetStringAsync("/extensions/tasks", token)).Contains("<html", StringComparison.OrdinalIgnoreCase), "Fixture UI HTTP not ready"); var start = new ProcessStartInfo("node") { UseShellExecute = false }; foreach (var arg in new[] { "tests/TasksWorktreeActionsSmoke/browser.mjs", app.Urls.Single(), first.ToString(), output }) start.ArgumentList.Add(arg); using var browser = Process.Start(start)!; await browser.WaitForExitAsync(token); Check(browser.ExitCode == 0, "Visible Chrome failed"); }
    var runtime = app.Services.GetRequiredService<IsolatedPluginRuntime>();
    for (var generation = 1; generation <= 6; generation++) foreach (var id in new[] { "tasks", "git-worktrees" })
    {
        var path = Path.Combine(packages, id, "plugin.json"); var manifest = JsonNode.Parse(File.ReadAllText(path))!; var old = manifest["version"]!.GetValue<string>();
        await runtime.ReloadAsync(id, old, _ => { manifest["version"] = "99.0." + generation; File.WriteAllText(path, manifest.ToJsonString()); return Task.CompletedTask; }, TimeSpan.FromSeconds(15), token);
    }
    await app.StopAsync(token);
}
await jira.StopAsync(token);
await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, actualPrivatePlugins = true, realGitCreator = true, fakePlanner = true, noNativeAiSession = true, manualLinkCasReplay = true, noAutoLink = true, question = true, planner.Maximum, planner.Calls, restart = true, collections = 6 }), token);
Console.WriteLine("PASS explicit Jira worktree actions, real Git creator/private owners/restart/6collections. " + output);

WebApplication Build()
{
    var builder = WebApplication.CreateSlimBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Error);
    builder.Configuration["Plugins:DataDirectory"] = Path.Combine(output, "data"); builder.Configuration["WorktreeRemovalQueue:DataDirectory"] = Path.Combine(output, "removal-queue"); builder.Configuration["JIRA_BASE_URL"] = jiraUrl; builder.Configuration["JIRA_TOKEN"] = secret;
    builder.Services.AddGitWorkspaces().AddGitWorkspaceRegistry(Path.Combine(output, "git.db"));
    builder.Services.AddScoped<IPluginProjectContext>(_ => new Projects(repos)); builder.Services.AddSingleton<IPluginProjectSettings>(settings); builder.Services.AddSingleton<IPluginWorktreePlanningAgent>(planner); builder.Services.AddSingleton<IPluginAiProfiles>(new AiProfileFixture(new AiProfile("fixture/commit-message", ""))); builder.Services.AddSingleton<IInboxChoiceRequests>(choices);
    using var logs = LoggerFactory.Create(options => options.SetMinimumLevel(LogLevel.Warning)); var plugins = PluginCatalog.Discover(builder.Services, packages, logs.CreateLogger("Plugins")); var app = builder.Build();
    app.Use(async (http, next) => { try { await next(); } catch (Exception error) when (error is InvalidOperationException or ArgumentException or KeyNotFoundException or IOException) { http.Response.StatusCode = error is KeyNotFoundException ? 404 : 409; await http.Response.WriteAsJsonAsync(new { error = error.Message }); } }); plugins.Map(app);
    app.MapGet("/api/projects", () => repos.Select(pair => new { id = pair.Key, name = "Worktree fixture " + pair.Key.ToString()[..4] }));
    app.MapGet("/api/opencode/models", () => new[] { new { id = "fixture/commit-message", name = "Fixture planner", providerId = "fixture", variants = Array.Empty<string>() } });
    app.MapGet("/api/inbox/entries", () => new { items = Array.Empty<object>(), sourceErrors = Array.Empty<string>(), nextNotificationsBefore = (long?)null }); app.MapGet("/api/workshop/attention", () => new { items = Array.Empty<object>(), errors = Array.Empty<string>() });
    var ui = Path.GetFullPath("src/TodoGraph.Api/wwwroot"); app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(ui) }); app.MapFallback(() => Results.File(Path.Combine(ui, "index.html"), "text/html")); return app;
}
static void Copy(string from, string to) { Directory.CreateDirectory(to); foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories)) { var target = Path.Combine(to, Path.GetRelativePath(from, file)); Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file, target); } }
static void Check(bool value, string message) { if (!value) throw new Exception(message); }
static async Task<string> Git(string directory, string command, string? a = null, string? b = null, bool allowFailure = false)
{ var start = new ProcessStartInfo("git") { WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true }; foreach (var arg in new[] { command, a, b }.OfType<string>()) start.ArgumentList.Add(arg); using var process = Process.Start(start)!; var output = process.StandardOutput.ReadToEndAsync(); var error = process.StandardError.ReadToEndAsync(); await process.WaitForExitAsync(); if (process.ExitCode != 0 && !allowFailure) throw new Exception(await error); return process.ExitCode == 0 ? (await output).Trim() : ""; }
sealed class Projects(Dictionary<Guid, string> repos) : IPluginProjectContext { public Task<string> RepositoryAsync(Guid projectId, CancellationToken token) => Task.FromResult(repos.GetValueOrDefault(projectId) ?? throw new KeyNotFoundException()); public Task DemandIdleAsync(Guid projectId, string directory, CancellationToken token) => Task.CompletedTask; }
sealed class Settings : IPluginProjectSettings { private readonly System.Collections.Concurrent.ConcurrentDictionary<(Guid, string), bool> disabled = new(); public Task<IReadOnlySet<string>> DisabledAsync(Guid projectId, CancellationToken token) => Task.FromResult<IReadOnlySet<string>>(disabled.Where(pair => pair.Key.Item1 == projectId).Select(pair => pair.Key.Item2).ToHashSet()); public Task SetEnabledAsync(Guid projectId, string pluginId, bool enabled, CancellationToken token) { if (enabled) disabled.TryRemove((projectId, pluginId), out _); else disabled[(projectId, pluginId)] = true; return Task.CompletedTask; } }
sealed class Planner : IPluginWorktreePlanningAgent
{
    internal bool Hold, Question; internal int Calls, Active, Maximum; internal TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously), Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public async Task<string> PlanAsync(Guid requestId, string directory, string model, string? variant, string context, string stateDirectory, CancellationToken token)
    { Interlocked.Increment(ref Calls); var active = Interlocked.Increment(ref Active); Maximum = Math.Max(Maximum, active); try { if (Hold) { Entered.TrySetResult(); await Release.Task.WaitAsync(token); } if (Question) return "{\"kind\":\"question\",\"question\":\"Какую базу использовать?\"}"; using var json = JsonDocument.Parse(context); var reference = json.RootElement.GetProperty("refs").EnumerateArray().Single(row => row.GetProperty("reference").GetString() == "refs/heads/main"); return JsonSerializer.Serialize(new { kind = "create", baseRef = "refs/heads/main", startCommit = reference.GetProperty("commit").GetString(), branch = "feature/fixture-" + requestId.ToString("N")[..10], directoryName = "fixture-" + requestId.ToString("N")[..10], reason = "Owned fixture plan" }); } finally { Interlocked.Decrement(ref Active); } }
}
