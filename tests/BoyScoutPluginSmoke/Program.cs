using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Inbox;
using ModuleContracts.Plugins;
using ModuleContracts.Sessions;
using TodoGraph.Plugins.Host;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
if (args.Length < 2) throw new Exception("Pass prepared package and NEW output; optional --browser.");
var output = Path.GetFullPath(args[1]); if (Directory.Exists(output)) throw new Exception("Output must be new.");
var packages = Path.Combine(output, "plugins"); var package = Path.Combine(packages, "boy-scout"); var data = Path.Combine(output, "data");
Copy(args[0], package); Directory.CreateDirectory(data);
var first = Guid.Parse("11111111-1111-1111-1111-111111111111"); var second = Guid.Parse("22222222-2222-2222-2222-222222222222");
var root = Path.Combine(output, "repository"); Directory.CreateDirectory(root); await File.WriteAllTextAsync(Path.Combine(root, "sample.cs"), "// Verified fixture source\npublic class Sample {}\n");
var settings = new Settings(); var sessions = new Sessions(); var inbox = new Inbox(); var profiles = new Profiles(); var identities = new Identities();
// Verify the existing preference contract is consumer-bound, before any private package starts.
await using (var provider = new ServiceCollection().AddSingleton<IPluginAiProfiles>(profiles).BuildServiceProvider())
{
    await using var shared = new IsolatedHostScope(provider.GetRequiredService<IServiceScopeFactory>());
    var bound = new IsolatedPluginAiProfiles(shared, "owned-consumer");
    await bound.ReadAsync(first, "owned-consumer", "triage", null, CancellationToken.None);
    var rejected = false; try { await bound.ReadAsync(first, "foreign-consumer", "triage", null, CancellationToken.None); } catch (UnauthorizedAccessException) { rejected = true; }
    Check(rejected, "Foreign profile read accepted");
    rejected = false; try { await bound.WriteAsync(first, "foreign-consumer", "triage", null, new("other/model", ""), 0, CancellationToken.None); } catch (UnauthorizedAccessException) { rejected = true; }
    Check(rejected && profiles.Profile is null, "Foreign profile write reached owner service");
}
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(8)); var token = deadline.Token;
string id; Guid firstRequest; string apiUrl;
await using (var app = Build())
{
    await app.StartAsync(token); using var http = Client(app); apiUrl = app.Urls.Single();
    var catalog = await Get(http, "/api/plugins"); Check(catalog["errors"]!.AsArray().Count == 0, "Plugin failed: " + catalog);
    var input = new { requestId = Guid.NewGuid(), title = "Проверенное наблюдение с длинным русским названием", observation = "<script>alert(1)</script>\nПроверен конкретный участок кода.", location = "sample.cs", impact = "Наблюдаемые последствия", suggestedAction = "Предложение, не поручение", discoveredDuring = "owned-fixture" };
    firstRequest = input.requestId;
    var receipt = await Post(http, PathFor(first, "reports"), input); id = receipt["result"]!["id"]!.GetValue<string>();
    await Post(http, PathFor(first, "reports"), input);
    await Post(http, PathFor(first, "reports"), input with { title = "Changed" }, 409);
    Check((await Get(http, PathFor(first, "reports")))["total"]!.GetValue<int>() == 1, "Duplicate report");
    Check((await Get(http, PathFor(second, "reports")))["total"]!.GetValue<int>() == 0, "Cross-project leak");
    await Status(http, PathFor(second, "reports/" + id), 404); await Status(http, PathFor(Guid.NewGuid(), "reports"), 404);
    var detail = await Get(http, PathFor(first, "reports/" + id));
    await Post(http, PathFor(first, "reports/" + id + "/status"), new { requestId = Guid.NewGuid(), status = "accepted", expectedUpdatedAt = detail["updatedAt"]!.GetValue<string>() });
    await Post(http, PathFor(first, "reports/" + id + "/status"), new { requestId = Guid.NewGuid(), status = "resolved", expectedUpdatedAt = detail["updatedAt"]!.GetValue<string>() }, 409);
    using (var badOrigin = new HttpRequestMessage(HttpMethod.Post, PathFor(first, "reports")) { Content = JsonContent.Create(input with { requestId = Guid.NewGuid() }) })
    { badOrigin.Headers.Add("Origin", "https://foreign.invalid"); using var response = await http.SendAsync(badOrigin, token); Check(response.StatusCode == HttpStatusCode.Forbidden, "Foreign origin accepted"); }
    await Post(http, PathFor(first, "reports"), new { requestId = Guid.NewGuid(), title = "Foreign worktree", observation = "Evidence", directory = Path.Combine(output, "foreign") }, 400);
    var old = new { id = "BSR-000007", sequence = 7L, project = root, title = "Исторический отчёт", observation = "Полный исходный текст", location = (string?)null, impact = (string?)null, suggestedAction = (string?)null, discoveredDuring = "legacy", status = "planned", createdAt = "2026-01-01T00:00:00Z", updatedAt = "2026-01-02T00:00:00Z", history = new { reports = new[] { new { sequence = "7", observation = "Полный исходный текст" } }, report_tasks = new[] { new { id = "BST-1", title = "Старая задача" } } } };
    var import = new { requestId = Guid.NewGuid(), sourceId = "fixture-source", sourcePath = root + "-old-root", items = new[] { old }, tables = new { reports = new[] { old }, project_paths = new[] { new { path = root + "-old-root" }, new { path = root } }, historical_unknown = new[] { new { text = "Неизвестные исторические данные сохранены" } } } };
    await Post(http, PathFor(first, "import"), import); await Post(http, PathFor(first, "import"), import);
    Check((await Get(http, PathFor(first, "reports/BSR-000007")))["legacy"]!["report_tasks"]![0]!["id"]!.GetValue<string>() == "BST-1", "Legacy task lost");
    Check((await Get(http, PathFor(first, "archive")))["imports"]![0]!["tables"]!["historical_unknown"] is JsonArray, "Unknown archive history lost");
    await Post(http, PathFor(second, "import"), import with { requestId = Guid.NewGuid(), sourcePath = Path.Combine(root, "foreign") }, 400);
    // Missing model must become an addressed AInbox request, visible before any run.
    await Configure(http, true);
    await Until(async () => (await Get(http, PathFor(first, "processing")))["decisionId"] is not null, "Missing-model AInbox decision");
    Check(sessions.Submits == 0 && inbox.Publishes >= 1, "Missing model dispatched work or no decision");
    var decision = await Get(http, PathFor(first, "processing"));
    await Post(http, PathFor(first, "processing/decision"), new { requestId = Guid.NewGuid(), decisionId = decision["decisionId"]!.GetValue<long>(), optionId = "defer" });
    Check(!(await Get(http, PathFor(first, "processing")))["enabled"]!.GetValue<bool>(), "Defer did not pause");
    profiles.Profile = new("owned/model", "high"); sessions.Hold = true;
    await Configure(http, true);
    await Until(() => Task.FromResult(sessions.Submits == 1), "Read-only submission");
    await Configure(http, false); await Until(() => Task.FromResult(sessions.Paused > 0), "Pause must interrupt guarded processing");
    Check(sessions.Creates == 1, "Pause created duplicate session");
    identities.Hold = true;
    // Controlled finite burst; the recovering worker shares this package-wide I/O admission.
    var heldIdentity = http.GetAsync(PathFor(first, "context?directory=" + Uri.EscapeDataString(Path.Combine(output, "foreign"))), token);
    await Until(() => Task.FromResult(identities.Active > 0), "Delayed identity read");
    Check((await Get(http, PathFor(first, "reports")))["total"]!.GetValue<int>() == 2, "Delayed I/O blocked independent report read");
    using (var cancellation = new CancellationTokenSource(100))
    {
        try { using var cancelled = await http.GetAsync(PathFor(first, "context?directory=" + Uri.EscapeDataString(Path.Combine(output, "cancelled"))), cancellation.Token); }
        catch (OperationCanceledException) { }
    }
    sessions.Hold = false; await Configure(http, true);
    await Until(() => Task.FromResult(sessions.SourceAttempts > 0), "Recovering worker queued source read");
    var burst = Enumerable.Range(0, 19).Select(_ => http.GetAsync(PathFor(first, "context?directory=" + Uri.EscapeDataString(Path.Combine(output, "foreign"))), token)).Append(heldIdentity).ToArray();
    await Task.Delay(250, token); Check(sessions.SourceReads == 0, "Worker bypassed held owner-wide I/O admission");
    identities.Hold = false;
    var burstReplies = await Task.WhenAll(burst); Check(identities.Maximum == 1, "Aggregate identity I/O parallelism exceeded one");
    Check(burstReplies.Any(response => response.StatusCode == HttpStatusCode.ServiceUnavailable), "Bounded queue did not apply backpressure");
    foreach (var response in burstReplies) response.Dispose();
    await Until(async () => (await Get(http, PathFor(first, "reports/" + id)))["reviews"]!.AsArray().Last()!["state"]!.GetValue<string>() == "Completed", "Resume same run");
    Check(sessions.Recoveries >= 1 && sessions.Submits >= 1, "Recovery did not observe original submission");
    var answered = await Get(http, PathFor(first, "reports/" + id));
    Check(answered["status"]!.GetValue<string>() == "accepted" && answered["observation"]!.GetValue<string>() == input.observation, "AI changed observation/status");
    Check(sessions.SourceReads > 0, "No actual bounded project source read");
    await Configure(http, false);
    await settings.SetEnabledAsync(first, "boy-scout", false, token); await Status(http, PathFor(first, "reports"), 403); await Post(http, PathFor(first, "reports"), input, 403);
    await settings.SetEnabledAsync(first, "boy-scout", true, token);
    Environment.SetEnvironmentVariable("BOY_SCOUT_API_URL", app.Urls.Single());
    using (var mcp = new BoyScout.Mcp.ScoutApiClient())
    {
        var saved = JsonNode.Parse(await mcp.Add(root, "MCP observation", "MCP verified evidence", null, null, null, "fixture", token))!;
        await mcp.Add(root, "MCP observation", "MCP verified evidence", null, null, null, "fixture", token);
        var list = JsonNode.Parse(await mcp.List(root, null, 100, token))!.AsArray(); Check(list.Count(row => row!["title"]!.GetValue<string>() == "MCP observation") == 1, "MCP duplicated write");
        Check(JsonNode.Parse(await mcp.Get(saved["id"]!.GetValue<string>(), token))!["observation"]!.GetValue<string>() == "MCP verified evidence", "MCP get failed");
        await mcp.Status(saved["id"]!.GetValue<string>(), "planned", token);
    }
    var corrupt = Path.Combine(data, "boy-scout", second.ToString("N") + ".json"); await File.WriteAllTextAsync(corrupt, "{broken", token);
    await Status(http, PathFor(second, "reports"), 503); Check(File.ReadAllText(corrupt) == "{broken", "Corrupt state overwritten"); File.Delete(corrupt);
    if (args.Contains("--browser"))
    {
        var start = new ProcessStartInfo("node") { UseShellExecute = false }; foreach (var argument in new[] { "tests/BoyScoutPluginSmoke/browser.mjs", app.Urls.Single(), first.ToString(), second.ToString(), output }) start.ArgumentList.Add(argument);
        start.Environment["BOY_SCOUT_VERIFY_SESSION"] = Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION") ?? throw new Exception("Verification session missing before browser start.");
        start.Environment["PLAYWRIGHT_MODULE"] = Environment.GetEnvironmentVariable("PLAYWRIGHT_MODULE") ?? throw new Exception("PLAYWRIGHT_MODULE missing before browser start.");
        start.Environment["BOY_SCOUT_NORMAL_CHROME"] = Environment.GetEnvironmentVariable("BOY_SCOUT_NORMAL_CHROME") ?? "false";
        using var browser = Process.Start(start)!; await browser.WaitForExitAsync(token); Check(browser.ExitCode == 0, "Visible Chrome failed");
    }
    var mcpStart = new ProcessStartInfo("node") { UseShellExecute = false };
    mcpStart.Environment["BOY_SCOUT_VERIFY_SESSION"] = Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")!;
    foreach (var argument in new[] { "tests/BoyScoutPluginSmoke/mcp.mjs", app.Urls.Single(), root, Path.Combine(root, "second"), output,
        Environment.GetEnvironmentVariable("BOY_SCOUT_MCP_DLL") ?? Path.GetFullPath("src/BoyScout.Mcp/bin/Debug/net10.0/BoyScout.Mcp.dll") }) mcpStart.ArgumentList.Add(argument);
    using (var mcpProcess = Process.Start(mcpStart)!) { await mcpProcess.WaitForExitAsync(token); Check(mcpProcess.ExitCode == 0, "Actual MCP stdio protocol failed"); }
    // Managed callbacks returned; only scalar counters remain in the fixture, never plugin objects.
    var runtime = app.Services.GetRequiredService<IsolatedPluginRuntime>(); var expected = "1.0.0";
    for (var round = 1; round <= 6; round++)
    {
        var next = "1.0." + round;
        var result = await runtime.ReloadAsync("boy-scout", expected, _ => { var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(package, "plugin.json")))!; manifest["version"] = next; File.WriteAllText(Path.Combine(package, "plugin.json"), manifest.ToJsonString()); return Task.CompletedTask; }, TimeSpan.FromSeconds(15), token);
        Check(result.RetiredGenerations == round, "Boy Scout generation retained"); expected = next;
        Check((await Get(http, PathFor(first, "reports/" + id)))["id"]!.GetValue<string>() == id, "Reload lost report");
    }
    // Persist an in-flight turn and stop the actual private worker; restart must not submit it twice.
    sessions.Hold = true;
    var current = await Get(http, PathFor(first, "reports/" + id));
    await Post(http, PathFor(first, "reports/" + id + "/review"), new { requestId = Guid.NewGuid(), expectedUpdatedAt = current["updatedAt"]!.GetValue<string>() });
    var submitted = sessions.Submits; await Configure(http, true); await Until(() => Task.FromResult(sessions.Submits > submitted), "Before restart submission");
    await app.StopAsync(token);
}
var beforeRestart = sessions.Submits; sessions.Hold = false;
await using (var app = Build())
{
    await app.StartAsync(token); using var http = Client(app);
    await Until(async () => (await Get(http, PathFor(first, "reports/" + id)))["reviews"]!.AsArray().Last()!["state"]!.GetValue<string>() == "Completed", "Restart recovery");
    Check(sessions.Submits == beforeRestart, "Restart duplicated original prompt");
    Check((await Get(http, PathFor(first, "receipts/" + firstRequest)))["state"]!.GetValue<string>() == "Completed", "Restart lost receipt");
    await Configure(http, false); await app.StopAsync(token);
}
await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, actualPrivateHttp = true, twoProjects = true, migrationHistory = true, receipts = true, sessions.Creates, sessions.Submits, sessions.Recoveries, sessions.SourceReads, restart = true, generations = 6, browser = args.Contains("--browser"), installed = false }), token);
Console.WriteLine("PASS Boy Scout actual private HTTP, migration/history, MCP HTTP, guarded read-only worker, AInbox, pause/recovery/restart and six collections: " + output);

WebApplication Build()
{
    var builder = WebApplication.CreateSlimBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Warning);
    builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Plugins:DataDirectory"] = data });
    builder.Services.AddScoped<IPluginProjectContext>(_ => new Projects(first, second, root)); builder.Services.AddSingleton<IPluginProjectSettings>(settings);
    builder.Services.AddSingleton<IChatSessions>(sessions).AddSingleton<IReadOnlyChatRuns>(sessions).AddSingleton<IInboxChoiceRequests>(inbox).AddSingleton<IPluginAiProfiles>(profiles).AddSingleton<IGitWorktreeIdentityReader>(identities);
    using var logs = LoggerFactory.Create(options => options.SetMinimumLevel(LogLevel.Warning)); var plugins = PluginCatalog.Discover(builder.Services, packages, logs.CreateLogger("Plugins"));
    var app = builder.Build(); plugins.Map(app);
    app.MapGet("/api/projects", () => Results.Json(new[] { new { id = first, name = "Первый проект с длинным русским названием", fullPath = root }, new { id = second, name = "Второй проект", fullPath = Path.Combine(root, "second") } }));
    app.MapGet("/api/inbox/entries", () => Results.Json(new { items = Array.Empty<object>(), sourceErrors = Array.Empty<string>(), nextNotificationsBefore = (long?)null }));
    app.MapGet("/api/workshop/attention", () => Results.Json(new { items = Array.Empty<object>(), errors = Array.Empty<string>() }));
    app.MapGet("/api/opencode/models", () => Results.Json(new[] { new { id = "owned/model", name = "Owned fixture model", variants = new[] { "high" } } }));
    app.MapGet("/api/projects/{projectId:guid}/ai/defaults", () => Results.Json(new { profile = new { model = "owned/model", variant = "high" }, revision = 1 }));
    var ui = Path.GetFullPath("src/TodoGraph.Api/wwwroot"); app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(ui) });
    app.MapFallback((HttpContext context) => context.Request.Path.StartsWithSegments("/api") ? Results.NotFound() : Results.File(Path.Combine(ui, "index.html"), "text/html")); return app;
}
async Task Configure(HttpClient http, bool enabled) { var state = await Get(http, PathFor(first, "processing")); await Post(http, PathFor(first, "processing"), new { requestId = Guid.NewGuid(), enabled, expectedRevision = state["revision"]!.GetValue<long>() }); }
async Task Until(Func<Task<bool>> condition, string label) { var watch = Stopwatch.StartNew(); while (!await condition()) { if (watch.Elapsed > TimeSpan.FromSeconds(25)) throw new Exception("Timeout: " + label); await Task.Delay(100, token); } }
static HttpClient Client(WebApplication app) => new() { BaseAddress = new(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(35) };
static string PathFor(Guid project, string path) => $"/api/plugins/boy-scout/projects/{project}/{path}";
async Task<JsonObject> Get(HttpClient http, string path) { using var response = await http.GetAsync(path, token); var text = await response.Content.ReadAsStringAsync(token); Check(response.IsSuccessStatusCode, path + ": " + response.StatusCode + " " + text); return JsonNode.Parse(text)!.AsObject(); }
async Task Status(HttpClient http, string path, int status) { using var response = await http.GetAsync(path, token); Check((int)response.StatusCode == status, path + ": " + response.StatusCode); }
async Task<JsonObject> Post(HttpClient http, string path, object? body, int status = 200) { using var response = await http.PostAsJsonAsync(path, body, token); var text = await response.Content.ReadAsStringAsync(token); Check((int)response.StatusCode == status, path + ": " + response.StatusCode + " " + text); return JsonNode.Parse(text)!.AsObject(); }
static void Copy(string from, string to) { Directory.CreateDirectory(to); foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories)) { var target = Path.Combine(to, Path.GetRelativePath(from, file)); Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file, target); } }
static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
sealed class Projects(Guid first, Guid second, string root) : IPluginProjectContext
{
    public Task<string> RepositoryAsync(Guid project, CancellationToken token) => project == first ? Task.FromResult(root) : project == second ? Task.FromResult(Path.Combine(root, "second")) : throw new KeyNotFoundException("Unknown project");
    public Task DemandIdleAsync(Guid project, string directory, CancellationToken token) => Task.CompletedTask;
}
sealed class Settings : IPluginProjectSettings
{
    private readonly ConcurrentDictionary<Guid, bool> disabled = new();
    public Task<IReadOnlySet<string>> DisabledAsync(Guid project, CancellationToken token) => Task.FromResult<IReadOnlySet<string>>(disabled.GetValueOrDefault(project) ? new HashSet<string> { "boy-scout" } : new HashSet<string>());
    public Task SetEnabledAsync(Guid project, string pluginId, bool enabled, CancellationToken token) { disabled[project] = !enabled; return Task.CompletedTask; }
}
sealed class Identities : IGitWorktreeIdentityReader
{
    public volatile bool Hold; public int Active; public int Maximum;
    public async Task<GitWorktreeIdentity> ReadAsync(string root, string directory, CancellationToken token)
    {
        var active = Interlocked.Increment(ref Active); Maximum = Math.Max(Maximum, active);
        try { while (Hold) await Task.Delay(25, token); return new("Unavailable", "Owned fixture has no linked worktree", null, null, DateTimeOffset.UtcNow); }
        finally { Interlocked.Decrement(ref Active); }
    }
}
sealed class Profiles : IPluginAiProfiles
{
    public AiProfile? Profile;
    public Task<PluginAiProfile> ReadAsync(Guid projectId, string pluginId, string purpose, string? directory, CancellationToken token) => Task.FromResult(new PluginAiProfile(Profile, Profile is null ? "unset" : "project", false, 1));
    public Task<PluginAiProfile> WriteAsync(Guid projectId, string pluginId, string purpose, string? directory, AiProfile? profile, long expectedRevision, CancellationToken token) { Profile = profile; return ReadAsync(projectId, pluginId, purpose, directory, token); }
}
sealed class Sessions : IChatSessions, IReadOnlyChatRuns
{
    public volatile bool Hold; public int Creates; public int Submits; public int Recoveries; public int Paused; public int SourceReads; public int SourceAttempts;
    public Task<ChatInfo> CreateAsync(CreateChatRequest request, CancellationToken token) { Interlocked.Increment(ref Creates); return Task.FromResult(new ChatInfo(Guid.NewGuid(), request.Title, request.Directory)); }
    public Task<ChatInfo?> GetAsync(Guid id, CancellationToken token) => throw new NotSupportedException();
    public Task<ChatMessages?> ReadMessagesAsync(Guid id, int limit, string? cursor, CancellationToken token) => throw new NotSupportedException();
    public async Task<string> RunAsync(ReadOnlyChatRunRequest request, Func<Task> beforeSubmit, Func<Task> guard, CancellationToken token)
    {
        Check(request.InterruptOnFailure && request.InstructionKey == "boy-scout-triage-v1" && request.Tools.Count == 1 && request.InputId.StartsWith("msg_boy_scout_"), "Bad read-only contract");
        await guard();
        if (request.MaySubmit) { await beforeSubmit(); Interlocked.Increment(ref Submits); } else Interlocked.Increment(ref Recoveries);
        try { while (Hold) { await Task.Delay(50, token); await guard(); } }
        catch (UnauthorizedAccessException) { Interlocked.Increment(ref Paused); throw; }
        Interlocked.Increment(ref SourceAttempts);
        var source = await request.Tools[0].InvokeAsync(new JsonObject { ["path"] = "sample.cs" }, token);
        if (!source.Contains("Verified fixture source")) throw new Exception("Bounded file read missing"); Interlocked.Increment(ref SourceReads);
        var forbidden = await request.Tools[0].InvokeAsync(new JsonObject { ["path"] = "../outside.txt" }, token);
        Check(forbidden.Contains("no read", StringComparison.OrdinalIgnoreCase), "Traversal read allowed");
        return "## Заключение: актуально\nПроверен `sample.cs`. Код не изменён. Следующий шаг — отдельное поручение пользователя.";
    }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
}
sealed class Inbox : IInboxChoiceRequests
{
    public int Publishes; private long next; private readonly ConcurrentDictionary<string, InboxChoiceRequest> rows = new();
    public Task<InboxChoiceRequest> PublishAsync(PublishChoiceRequest request, CancellationToken token) { Publishes++; return Task.FromResult(rows.GetOrAdd(request.ExternalId, key => new(Interlocked.Increment(ref next), key, "Pending", null))); }
    public Task<IReadOnlyList<InboxChoiceRequest>> ListAsync(string? status, CancellationToken token) => Task.FromResult<IReadOnlyList<InboxChoiceRequest>>(rows.Values.ToArray());
    public Task<InboxChoiceRequest> ReplyAsync(long id, string optionId, CancellationToken token) { var prior = rows.Values.Single(row => row.Id == id); var reply = prior with { Status = "Answered", Reply = new(optionId, null, "fixture") }; rows[prior.ExternalId] = reply; return Task.FromResult(reply); }
    public Task ResolveAsync(long id, string optionId, string outcome, string? message, CancellationToken token) { var prior = rows.Values.Single(row => row.Id == id); rows[prior.ExternalId] = prior with { Status = "Resolved" }; return Task.CompletedTask; }
    public Task CancelAsync(long id, CancellationToken token) { var prior = rows.Values.Single(row => row.Id == id); if (prior.Status == "Resolved") throw new InvalidOperationException("Resolved requests cannot be cancelled."); rows[prior.ExternalId] = prior with { Status = "Cancelled" }; return Task.CompletedTask; }
}
