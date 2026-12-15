using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Inbox;
using ModuleContracts.Plugins;
using ModuleContracts.Sessions;
using TodoGraph.Plugins.Host;

var tagsOnly = args.Length == 4 && args[3] == "--worktree-tags";
if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")) || (args.Length != 3 && !tagsOnly))
    throw new Exception("Use invoke-verify; prepared tasks package, owned catalog fixture binaries, NEW output, optional --worktree-tags.");
var output = Path.GetFullPath(args[2]); if (Directory.Exists(output)) throw new Exception("Output must be new.");
Directory.CreateDirectory(output);
var first = Guid.Parse("11111111-1111-1111-1111-111111111111"); var second = Guid.Parse("22222222-2222-2222-2222-222222222222");
var legacyLinkId = Guid.NewGuid(); var legacyResumeId = Guid.NewGuid(); var draftId = Guid.NewGuid(); var deferredId = Guid.NewGuid();
var jiraReceiptId = Guid.NewGuid(); var localId = Guid.NewGuid();
const string secret = "board-fixture-only-not-a-real-credential";
const string board = "/api/plugins/tasks/board";
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(5)); var token = deadline.Token;
var monitoring = new MonitoringFixture { SprintScenario = true, SprintClosed = false, StatusScenario = false, StatusGeneration = 0 }; var choices = new ChoicesFixture();
var searchSessions = new SearchSessionsFixture(); var searchRuns = new SearchRunsFixture();
var jiraBuilder = WebApplication.CreateSlimBuilder(); jiraBuilder.Logging.ClearProviders(); jiraBuilder.WebHost.UseUrls("http://127.0.0.1:0");
await using var jira = jiraBuilder.Build();
var jiraRequests = 0;
if (tagsOnly) jira.Use(async (http, next) => { Interlocked.Increment(ref jiraRequests); await next(http); });
monitoring.Map(jira, secret); new SourceFixture().Map(jira, secret);
jira.MapGet("/jira/rest/api/2/myself", () => new { key = "stable-person", name = "person", active = true, displayName = "Fixture user" });
await jira.StartAsync(token); var jiraUrl = jira.Urls.Single() + "/jira";
var packages = Path.Combine(output, "plugins"); Copy(args[0], Path.Combine(packages, "tasks")); Copy(args[1], Path.Combine(packages, "worktree-fixture"));
File.WriteAllText(Path.Combine(packages, "worktree-fixture", "plugin.json"), """
{"id":"worktree-fixture","name":"Owned catalog","version":"1.0.0","apiVersion":1,"runtimeMode":"isolated-v1","assembly":"CatalogFixture.dll","dependencies":[],"contributions":[{"slot":"repository.content","entry":"ui/main.js","element":"owned-catalog"}],"api":{"contractVersion":"1.0","description":"Owned catalog","operations":[{"id":"catalog.read","description":"Read owned catalog","method":"GET","path":"/projects/{projectId}/catalog","context":"project","readOnly":true,"parameters":[],"responseSchema":{"type":"object","properties":{"snapshot":{"type":"object","properties":{"worktrees":{"type":"array","items":{"type":"object"}}}}}},"permissions":[]}]}}
""");
Directory.CreateDirectory(Path.Combine(packages, "worktree-fixture", "ui")); File.WriteAllText(Path.Combine(packages, "worktree-fixture", "ui", "main.js"), "// fixture");
var settings = new Settings(); var data = Path.Combine(output, "single", "data");
if (tagsOnly) { await CheckWorktreeTags(); return; }
var original = Seed(first); var sourceFile = Snapshot(first); Directory.CreateDirectory(Path.GetDirectoryName(sourceFile)!); File.WriteAllText(sourceFile, original.ToJsonString());
var sourceHash = Hash(File.ReadAllText(sourceFile));
for (var round = 0; round < 2; round++)
{
    await using var app = Build(); await app.StartAsync(token); using var http = Client(app);
    await Until(http, board + "/status", value => value["ready"]?.GetValue<bool>() == true);
    var status = await Get(http, board + "/status"); Check(status["legacyProjectId"]!.GetValue<Guid>() == first, "Single-source migration lost provenance");
    Check(Hash(File.ReadAllText(sourceFile)) == sourceHash, "Original project snapshot changed during migration/restart");
    var state = await Get(http, board + "/jira/monitor"); Check(state["projectId"] is null && state["monitor"]!["items"]!.AsArray().Count >= 1, "Board is project-scoped or lost history");
    Check((await Get(http, P(first, "tasks")))["items"]!.AsArray().Count == 1, "Local project tasks lost");
    Check(JsonNode.Parse(File.ReadAllText(BoardFile()))!["items"]!.AsArray().Count == 0, "Local tasks copied into Jira board");
    Check((await Get(http, board + "/receipts/" + jiraReceiptId))["settingsRevision"]!.GetValue<int>() == 2, "Migrated Jira receipt lost");
    if (round == 1)
    {
        Check((await Get(http, board + "/jira"))["tokenSource"]!.GetValue<string>() == "plugin", "Restart lost protected board token");
        Check(state["monitor"]!["items"]!.AsArray().Count == 51 && !state["monitor"]!["enabled"]!.GetValue<bool>(), "Restart lost global registry/pause");
        await app.StopAsync(token); break;
    }
    Check(state["monitor"]!["problem"]!["decisionId"]!.GetValue<long>() == 1183074, "Pending AInbox address changed at cutover");
    Check(state["monitor"]!["items"]![0]!["worktree"]!["projectId"]!.GetValue<Guid>() == first, "Migrated link lost native project");
    Check(state["creations"]!.AsArray().All(row => row!["projectId"]!.GetValue<Guid>() == first), "Migrated creation lost native project");
    Check((await Get(http, board + "/jira/statuses"))["items"]![0]!["color"]!.GetValue<string>() == "#123456", "Migration lost status preferences");
    await Post(http, P(first, "jira/monitor"), new { requestId = Guid.NewGuid(), expectedRevision = 1, action = "refresh" }, 409);
    await Post(http, P(second, "jira"), new { requestId = Guid.NewGuid(), expectedRevision = 0, baseUrl = jiraUrl, token = (string?)null }, 409);
    await Expect(http, P(second, "receipts/" + legacyLinkId), 404);
    await Post(http, P(second, "jira/issues/9001/worktree"), LegacyLinkInput(), 403);
    var replay = await Post(http, P(first, "jira/issues/9001/worktree"), LegacyLinkInput());
    Check(replay["jiraWorktree"]!["revision"]!.GetValue<int>() == 1, "Legacy digest changed when optional projectId was introduced");
    await Post(http, P(second, "jira/issues/9003/creation/resume"), new { requestId = legacyResumeId, originalId = deferredId }, 403);
    await Post(http, P(second, "jira/issues/9002/creation/open"), new { requestId = draftId, expectedRevision = 0 }, 403);
    await Post(http, P(second, "jira/issues/9002/creation/cancel"), new { requestId = Guid.NewGuid(), originalId = draftId }, 403);
    Check((await Get(http, P(second, "jira/issues/9002/creation")))["creation"] is null, "Foreign project can read native creation");
    var newLink = new { requestId = Guid.NewGuid(), expectedRevision = 1, worktree = (object?)null };
    await Post(http, P(second, "jira/issues/9001/worktree"), newLink);
    await Post(http, P(first, "jira/issues/9001/worktree"), newLink, 403);
    await Post(http, P(second, "jira/issues/9001/worktree"), newLink);
    await Post(http, P(first, "jira/issues/9001/worktree"), newLink with { requestId = Guid.NewGuid() }, 409);
    await settings.SetEnabledAsync(first, "tasks", false, token);
    await Expect(http, P(first, "jira/issues/9001/creation"), 403);
    Check((await Get(http, board + "/jira/monitor"))["monitor"]!["items"]!.AsArray().Count == 1, "Project disable disabled global board");
    await settings.SetEnabledAsync(first, "tasks", true, token);
    // Continue only this fixture's old decision; production AInbox/Jira are never called.
    await Post(http, board + "/jira/monitor", new { requestId = Guid.NewGuid(), expectedRevision = 1, action = "publish" });
    var published = await Until(http, board + "/jira/monitor", value => value["monitor"]?["problem"]?["decisionId"]?.GetValue<long>() == 1);
    var reply = new { requestId = Guid.NewGuid(), expectedRevision = published["monitor"]!["revision"]!.GetValue<int>(), decisionId = 1L, optionId = "defer" };
    await Post(http, board + "/jira/monitor/reply", reply); await Post(http, board + "/jira/monitor/reply", reply);
    await Command(http, "resume"); monitoring.Hold();
    await monitoring.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15), token);
    var partial = await Get(http, board + "/jira/monitor"); Check(partial["monitor"]!["items"]!.AsArray().Count == 50, "Delayed second page hid first portion");
    await Post(http, board + "/jira/check", null, 429);
    await settings.SetEnabledAsync(first, "tasks", false, token);
    monitoring.HoldSecondPage = false; monitoring.Release.TrySetResult();
    var complete = await Until(http, board + "/jira/monitor", value => value["monitor"]?["lastCycleAt"] is not null);
    Check(complete["monitor"]!["items"]!.AsArray().Count == 51, "Global worker depends on source project's enablement");
    var durable = JsonNode.Parse(File.ReadAllText(BoardFile()))!["monitor"]!;
    var lastCycle = DateTimeOffset.Parse(durable["lastCycleAt"]!.GetValue<string>()); var next = DateTimeOffset.Parse(durable["nextAt"]!.GetValue<string>());
    Check(next - lastCycle == TimeSpan.FromHours(1), "Global worker lost hourly schedule");
    var calls = monitoring.Searches + monitoring.Batches; for (var n = 0; n < 4; n++) await Get(http, board + "/jira/monitor"); await Task.Delay(1500, token);
    Check(calls == monitoring.Searches + monitoring.Batches, "UI reads/idle global worker duplicated Jira cycles");
    await Command(http, "refresh"); await Until(http, board + "/jira/monitor", value => DateTimeOffset.Parse(value["monitor"]!["lastCycleAt"]!.GetValue<string>()) > lastCycle);
    Check(DateTimeOffset.UtcNow < next && monitoring.Searches + monitoring.Batches > calls, "Manual refresh waits for hourly schedule");
    await Command(http, "pause"); await settings.SetEnabledAsync(first, "tasks", true, token);
    var saved = new { requestId = Guid.NewGuid(), expectedRevision = 2, baseUrl = jiraUrl, token = secret };
    await Post(http, board + "/jira", saved); await Post(http, board + "/jira", saved);
    await Post(http, board + "/jira", saved with { requestId = Guid.NewGuid() }, 409);
    var page = await Get(http, board + "/jira/monitor/page?size=25");
    Check(page["monitor"]!["items"]!.AsArray().Count <= 25 && page["page"]!["mine"]!.GetValue<int>() + page["page"]!["previous"]!.GetValue<int>() == 51, "Private HTTP page returned full snapshot or page-only counts");
    var secondPage = await Get(http, board + "/jira/monitor/page?size=25&page=1");
    Check(!page["monitor"]!["items"]!.AsArray().Select(row => row!["issue"]!["id"]!.GetValue<string>()).Intersect(secondPage["monitor"]!["items"]!.AsArray().Select(row => row!["issue"]!["id"]!.GetValue<string>())).Any(), "HTTP pages overlap");
    var selectedIssue = (await Get(http, board + "/jira/monitor"))["monitor"]!["items"]![0]!;
    var searchIssue = selectedIssue["issue"]!["id"]!.GetValue<string>(); var searchId = Guid.NewGuid();
    await Post(http, P(first, "jira/issues/" + searchIssue + "/search"), new { requestId = searchId, expectedRevision = selectedIssue["worktreeRevision"]!.GetValue<int>(), model = "fixture/search", variant = "high" });
    var searchResult = await Until(http, P(first, "jira/issues/" + searchIssue + "/search/" + searchId), row => row["search"]?["state"]?.GetValue<string>() == "Completed");
    Check(searchResult["search"]!["candidates"]!.AsArray().Count == 1 && searchSessions.Creates == 1 && searchRuns.Submits == 1, "Actual isolated imports did not execute one addressed search");
    var summaryPage = await Get(http, board + "/jira/monitor/page?query=" + Uri.EscapeDataString(selectedIssue["issue"]!["key"]!.GetValue<string>()));
    var summary = summaryPage["searches"]!.AsArray().Single(row => row!["requestId"]!.GetValue<Guid>() == searchId)!.AsObject();
    Check(summary["candidateCount"]!.GetValue<int>() == 1 && summary["state"]!.GetValue<string>() == "Completed" && !summary.ContainsKey("candidates") && !summary.ContainsKey("directory") && !summary.ContainsKey("chatId") && !summary.ContainsKey("model"), "Actual page HTTP leaked search context or lost progress metadata");
    await Expect(http, P(second, "jira/issues/" + searchIssue + "/search/" + searchId), 404);
    var runtime = app.Services.GetRequiredService<IsolatedPluginRuntime>();
    for (var generation = 1; generation <= 6; generation++)
    {
        var path = Path.Combine(packages, "tasks", "plugin.json"); var manifest = JsonNode.Parse(File.ReadAllText(path))!; var old = manifest["version"]!.GetValue<string>();
        var result = await runtime.ReloadAsync("tasks", old, _ => { manifest["version"] = "90.0." + generation; File.WriteAllText(path, manifest.ToJsonString()); return Task.CompletedTask; }, TimeSpan.FromSeconds(15), token);
        Check(result.RetiredGenerations == generation, "Board generation retained");
        Check((await Post(http, board + "/jira/check", null))["connected"]!.GetValue<bool>(), "Protected board settings failed after reload");
        await Expect(http, P(second, "receipts/" + legacyLinkId), 404);
        Check((await Get(http, P(first, "jira/issues/" + searchIssue + "/search/" + searchId)))["search"]!["state"]!.GetValue<string>() == "Completed" && searchRuns.Submits == 1, "Reload lost search identity/result or duplicated input");
    }
    await app.StopAsync(token);
}
// Multiple previous connections are never merged or implicitly selected.
data = Path.Combine(output, "multiple", "data"); Directory.CreateDirectory(Path.GetDirectoryName(Snapshot(first))!);
File.WriteAllText(Snapshot(first), Seed(first).ToJsonString()); var incomplete = Seed(second); incomplete["jira"]!["setupCompleted"] = false; incomplete["monitor"] = null;
File.WriteAllText(Snapshot(second), incomplete.ToJsonString()); var secondHash = Hash(File.ReadAllText(Snapshot(second)));
await using (var app = Build())
{
    await app.StartAsync(token); using var http = Client(app); var status = await Get(http, board + "/status");
    Check(!status["ready"]!.GetValue<bool>() && status["sources"]!.AsArray().Count == 2 && !File.Exists(BoardFile()), "Multiple/incomplete connections silently merged or lost");
    await Post(http, board + "/initialize", new { requestId = Guid.NewGuid(), sourceProjectId = (Guid?)null }, 409);
    await Post(http, board + "/initialize", new { requestId = Guid.NewGuid(), sourceProjectId = Guid.NewGuid() }, 409);
    await Post(http, P(first, "jira/issues/9001/worktree"), LegacyLinkInput(), 503);
    await settings.SetEnabledAsync(first, "tasks", false, token);
    Check((await Get(http, board + "/status"))["error"] is not null, "Unavailable source silently skipped");
    await Post(http, board + "/initialize", new { requestId = Guid.NewGuid(), sourceProjectId = second }, 409);
    await settings.SetEnabledAsync(first, "tasks", true, token);
    var initialize = new { requestId = Guid.NewGuid(), sourceProjectId = first };
    await Post(http, board + "/initialize", initialize); await Post(http, board + "/initialize", initialize);
    await Post(http, board + "/initialize", initialize with { sourceProjectId = second }, 409);
    Check(Hash(File.ReadAllText(Snapshot(second))) == secondHash, "Unselected source changed");
    await app.StopAsync(token);
}
data = Path.Combine(output, "empty", "data");
await using (var app = Build())
{
    await app.StartAsync(token); using var http = Client(app); var status = await Until(http, board + "/status", value => value["ready"]?.GetValue<bool>() == true);
    Check(status["legacyProjectId"] is null && (await Get(http, board + "/jira"))["setupCompleted"]!.GetValue<bool>() == false, "Empty board fabricated project/setup");
    await app.StopAsync(token);
}
await jira.StopAsync(token);
await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, actualPrivateHttp = true, ownerMigration = true, originalUnchanged = true, multipleSourceSelection = true, incompleteConnectionPreserved = true, nativeProjectReplayGuard = true, legacyLinkDigest = true, pendingDecisionAddress = true, globalIndependentOfProjectDisable = true, partialPage = true, sharedJiraGate = true, intervalSeconds = 3600, manualRefresh = true, protectedToken = true, restart = true, collections = 6, installed = false }), token);
Console.WriteLine("PASS global Jira board migration/native-project replay/hourly/manual/private lifecycle. " + output);

async Task CheckWorktreeTags()
{
    const string suffix = "jira/worktree-tags";
    var linked = Path.Combine(output, "linked");
    var seed = Seed(first);
    var monitor = seed["monitor"]!.AsObject();
    monitor["enabled"] = false;
    monitor["problem"] = null;
    var pinnedBase = "https" + jiraUrl[4..]; // Local fixture only, deliberately distinct from editable settings.
    monitor["account"]!["baseUrl"] = pinnedBase;
    var rows = monitor["items"]!.AsArray();
    var originalRow = rows[0]!.DeepClone(); rows.Clear();
    Add("9101", "FIXTURE-1", first, "worktree-fixture", linked + Path.DirectorySeparatorChar);
    Add("9102", "FIXTURE-2", second, "worktree-fixture", linked, null); // Same path, distinct native project, detached.
    Add("9103", "FIXTURE-3", null, "worktree-fixture", linked);
    Add("9104", "FIXTURE-4", first, "different-owner", linked);
    Add("9105", "FIXTURE-5", first, null, linked); // Not explicitly linked.
    Add("9106", "../BAD-6", first, "worktree-fixture", linked);
    Add("9107", "FIXTURE-7", first, "worktree-fixture", "relative/linked");
    var file = BoardFile(); Directory.CreateDirectory(Path.GetDirectoryName(file)!);
    await File.WriteAllTextAsync(file, seed.ToJsonString(), token);
    await using var app = Build(); await app.StartAsync(token); using var http = Client(app);
    var providerPath = $"/api/plugins/worktree-fixture/projects/{first}/catalog";
    var readsBefore = (await Get(http, providerPath))["fixtureReads"]!.GetValue<int>();
    var hashBefore = Hash(File.ReadAllText(file));
    await Verify(first, "FIXTURE-1");
    await Verify(second, "FIXTURE-2");
    await Expect(http, P(Guid.Parse("33333333-3333-3333-3333-333333333333"), suffix), 404);
    await settings.SetEnabledAsync(first, "worktree-fixture", false, token);
    await Verify(first, null); await Verify(second, "FIXTURE-2");
    await settings.SetEnabledAsync(first, "worktree-fixture", true, token);
    await settings.SetEnabledAsync(first, "tasks", false, token);
    await Expect(http, P(first, suffix), 403); await Verify(second, "FIXTURE-2");
    await settings.SetEnabledAsync(first, "tasks", true, token);
    Check((await Get(http, providerPath))["fixtureReads"]!.GetValue<int>() == readsBefore + 1, "Tag reads invoked the provider catalog endpoint");
    Check(Hash(File.ReadAllText(file)) == hashBefore, "Tag reads changed durable board data");
    Check(jiraRequests == 0, "Tag reads requested fixture Jira");
    monitor["account"]!["baseUrl"] = jiraUrl; // Insecure pinned URL must not emit a tag.
    await File.WriteAllTextAsync(file, seed.ToJsonString(), token); await Verify(first, null);
    await app.StopAsync(token); await jira.StopAsync(token);
    Console.WriteLine("PASS compiled private Jira worktree tag projection: explicit project/owner scope, safe URL and minimal JSON, enablement, no provider read/network/write.");

    void Add(string issueId, string key, Guid? projectId, string? pluginId, string directory, string? branch = "feature/FAKE-42")
    {
        var row = originalRow.DeepClone();
        row["issue"]!["id"] = issueId; row["issue"]!["key"] = key;
        row["worktree"] = pluginId is null ? null : JsonSerializer.SerializeToNode(new { pluginId, projectId, directory, branch });
        rows.Add(row);
    }
    async Task Verify(Guid projectId, string? key)
    {
        var value = await Get(http, P(projectId, suffix));
        Check(value.Count == 3 && value["projectId"]!.GetValue<Guid>() == projectId && value["windowsPaths"]!.GetValue<bool>() == OperatingSystem.IsWindows(), "Unexpected tag response envelope");
        var links = value["links"]!.AsArray();
        Check(links.Count == (key is null ? 0 : 1), $"Expected tag {key ?? "none"} for {projectId}, got {links}");
        if (key is null) return;
        var result = links[0]!.AsObject();
        Check(result.Count == 4 && result.ContainsKey("branch") && result["branch"]?.GetValue<string>() == (projectId == first ? "feature/FAKE-42" : null) &&
            result["directory"]!.GetValue<string>() == linked && result["key"]!.GetValue<string>() == key &&
            result["url"]!.GetValue<string>() == pinnedBase + "/browse/" + key, "Unexpected tag DTO or insecure/unpinned browse destination");
    }
}

WebApplication Build()
{
    var builder = WebApplication.CreateSlimBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Warning);
    builder.Configuration["Plugins:DataDirectory"] = data; builder.Configuration["JIRA_BASE_URL"] = jiraUrl; builder.Configuration["JIRA_TOKEN"] = secret;
    builder.Services.AddScoped<IPluginProjectContext>(_ => new Projects(first, second, output)); builder.Services.AddSingleton<IPluginProjectSettings>(settings); builder.Services.AddSingleton<IInboxChoiceRequests>(choices);
    builder.Services.AddSingleton<IChatSessions>(searchSessions); builder.Services.AddSingleton<IReadOnlyChatRuns>(searchRuns); builder.Services.AddSingleton<IPluginAiProfiles>(new SearchProfilesFixture());
    using var logs = LoggerFactory.Create(options => options.SetMinimumLevel(LogLevel.Warning)); var plugins = PluginCatalog.Discover(builder.Services, packages, logs.CreateLogger("Plugins")); var app = builder.Build(); plugins.Map(app); return app;
}
JsonObject Seed(Guid project)
{
    var now = DateTimeOffset.UtcNow.AddDays(-1); var worktree = new { pluginId = "worktree-fixture", directory = Path.Combine(output, first.ToString("N")), branch = "feature/длинное-название-рабочей-ветки" };
    var input = LegacyLinkInput(); var digest = Hash("9001\n" + JsonSerializer.Serialize(input));
    var local = new { id = localId, title = "Историческая локальная задача", description = "Не задача Jira", worktree = (object?)null, revision = 1, createdAt = now, updatedAt = now };
    var source = new { baseUrl = jiraUrl, protectedToken = (string?)null, revision = 2, setupCompleted = true, sourceUrl = jiraUrl + "/secure/RapidBoard.jspa?rapidView=58&quickFilter=3451" };
    var resumeInput = new { requestId = legacyResumeId, originalId = deferredId };
    return JsonSerializer.SerializeToNode(new { items = new[] { local }, jira = source, receipts = new object[] {
        new { requestId = localId, kind = "create", digest = "historical-local", task = local, settingsRevision = (int?)null },
        new { requestId = jiraReceiptId, kind = "jira", digest = "historical-jira", task = (object?)null, settingsRevision = 2 },
        new { requestId = legacyLinkId, kind = "jiraLink", digest, task = (object?)null, settingsRevision = (int?)null, jiraWorktree = new { issueId = "9001", revision = 1, worktree } },
        new { requestId = legacyResumeId, kind = "creationResume", digest = Hash("9003\n" + JsonSerializer.Serialize(resumeInput)), task = (object?)null, settingsRevision = (int?)null } },
        monitor = new { enabled = true, revision = 1, startedAt = now, account = new { key = "stable-person", name = "person", displayName = "Fixture user", baseUrl = jiraUrl },
            items = new[] { new { issue = new { id = "9001", key = "MONITOR-9001", title = "Прежнее наблюдение", statusId = "3", status = "В работе", assigneeKey = "stable-person", assigneeDisplayName = "Fixture user", updatedAt = now, sprints = (object?)null }, firstObservedAt = now, readAt = now, worktree, worktreeRevision = 1 } },
            phase = "discover", cursor = 0, nextAt = DateTimeOffset.UtcNow.AddHours(1), cycleStartedAt = now, lastReadAt = now, lastCycleAt = (DateTimeOffset?)null,
            problem = new { code = "JiraTasksAccess", message = "Прежнее ограничение", externalId = "tasks-monitor:" + project.ToString("N") + ":fixture", decisionId = 1183074L, delivery = "Pending", deliveryError = (string?)null } },
        statuses = new { revision = 1, rules = new[] { new { id = "3", name = "В работе", color = "#123456" } } },
        creations = new[] { Creation(draftId, "9002", "Draft"), Creation(deferredId, "9003", "Deferred") } })!.AsObject();
}
object Creation(Guid id, string issue, string state) => new { requestId = id, issueId = issue, accountKey = "stable-person", baseUrl = jiraUrl, expectedRevision = 0, digest = "historical-creation", pluginId = "worktree-fixture", contractVersion = "1.0", input = new { requestId = id, description = "Только worktree", model = "fixture/model", variant = (string?)null, previousRequestId = (Guid?)null }, createdAt = DateTimeOffset.UtcNow.AddDays(-1), state, ownerUi = true, dispatched = false };
object LegacyLinkInput() => new { requestId = legacyLinkId, expectedRevision = 0, worktree = new { pluginId = "worktree-fixture", directory = Path.Combine(output, first.ToString("N")), branch = "feature/длинное-название-рабочей-ветки" } };
string Snapshot(Guid project) => Path.Combine(data, "tasks", project.ToString("N") + ".json");
string BoardFile() => Path.Combine(data, "tasks", "jira-board.json");
static string P(Guid project, string path) => $"/api/plugins/tasks/projects/{project}/{path}";
static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
static HttpClient Client(WebApplication app) => new() { BaseAddress = new(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(25) };
async Task<JsonObject> Get(HttpClient http, string path) => await http.GetFromJsonAsync<JsonObject>(path, token) ?? throw new Exception("Missing JSON");
async Task Expect(HttpClient http, string path, int status) { using var response = await http.GetAsync(path, token); Check((int)response.StatusCode == status, path + " returned " + response.StatusCode); }
async Task<JsonObject> Post(HttpClient http, string path, object? input, int status = 200)
{ using var response = await http.PostAsJsonAsync(path, input, token); var text = await response.Content.ReadAsStringAsync(token); Check((int)response.StatusCode == status, path + $" expected {status}, got {response.StatusCode}: " + text); Check(!text.Contains(secret), "Secret in response"); return JsonNode.Parse(text)!.AsObject(); }
async Task<JsonObject> Until(HttpClient http, string path, Func<JsonObject, bool> condition)
{ for (var n = 0; n < 240; n++) { var value = await Get(http, path); if (condition(value)) return value; await Task.Delay(100, token); } throw new Exception("State not reached: " + path); }
async Task Command(HttpClient http, string action) { var state = await Get(http, board + "/jira/monitor"); await Post(http, board + "/jira/monitor", new { requestId = Guid.NewGuid(), expectedRevision = state["monitor"]!["revision"]!.GetValue<int>(), action }); }
static void Copy(string from, string to) { Directory.CreateDirectory(to); foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories)) { var target = Path.Combine(to, Path.GetRelativePath(from, file)); Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file, target); } }
static void Check(bool value, string message) { if (!value) throw new Exception(message); }
sealed class Projects(Guid first, Guid second, string root) : IPluginProjectContext
{ public Task<string> RepositoryAsync(Guid projectId, CancellationToken token) => projectId == first || projectId == second ? Task.FromResult(Path.Combine(root, projectId.ToString("N"))) : throw new KeyNotFoundException(); public Task DemandIdleAsync(Guid projectId, string directory, CancellationToken token) => Task.CompletedTask; }
sealed class Settings : IPluginProjectSettings
{ private readonly ConcurrentDictionary<(Guid, string), bool> disabled = new(); public Task<IReadOnlySet<string>> DisabledAsync(Guid projectId, CancellationToken token) => Task.FromResult<IReadOnlySet<string>>(disabled.Where(pair => pair.Key.Item1 == projectId && pair.Value).Select(pair => pair.Key.Item2).ToHashSet()); public Task SetEnabledAsync(Guid projectId, string pluginId, bool enabled, CancellationToken token) { disabled[(projectId, pluginId)] = !enabled; return Task.CompletedTask; } }
