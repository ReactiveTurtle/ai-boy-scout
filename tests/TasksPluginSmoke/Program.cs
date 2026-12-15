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
using ModuleContracts.Plugins;
using ModuleContracts.Inbox;
using TodoGraph.Plugins.Host;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
if (args.Length < 3) throw new Exception("Pass prepared tasks package, owned catalog fixture binaries and NEW output; optional --browser.");
var output = Path.GetFullPath(args[2]); if (Directory.Exists(output)) throw new Exception("Output must be new.");
var packages = Path.Combine(output, "plugins"); var data = Path.Combine(output, "data"); Directory.CreateDirectory(data);
var package = Path.Combine(packages, "tasks"); Copy(args[0], package); var source = Path.Combine(packages, "worktree-fixture"); Copy(args[1], source);
File.WriteAllText(Path.Combine(source, "plugin.json"), """
{"id":"worktree-fixture","name":"Owned worktree catalog fixture","version":"1.0.0","apiVersion":1,"runtimeMode":"isolated-v1","assembly":"CatalogFixture.dll","dependencies":[],"contributions":[{"slot":"repository.content","entry":"ui/main.js","element":"fixture-catalog"}],"api":{"contractVersion":"1.0","description":"Owned catalog fixture","operations":[{"id":"catalog.read","description":"Read owned catalog","method":"GET","path":"/projects/{projectId}/catalog","context":"project","readOnly":true,"parameters":[],"responseSchema":{"type":"object","properties":{"snapshot":{"type":"object","properties":{"worktrees":{"type":"array","items":{"type":"object"}}}}}},"permissions":[]}]}}
""");
Directory.CreateDirectory(Path.Combine(source, "ui")); File.WriteAllText(Path.Combine(source, "ui", "main.js"), "// fixture UI not used");
var first = Guid.Parse("11111111-1111-1111-1111-111111111111"); var second = Guid.Parse("22222222-2222-2222-2222-222222222222");
var settings = new Settings(); var mode = "success"; var received = 0; var redirected = 0;
const string secret = "owned-fixture-token-not-a-real-credential-7d3e61bf";
using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(10)); var token = deadline.Token;
var jiraBuilder = WebApplication.CreateSlimBuilder(); jiraBuilder.Logging.ClearProviders(); jiraBuilder.WebHost.UseUrls("http://127.0.0.1:0");
await using var jira = jiraBuilder.Build();
var sourceFixture = new SourceFixture(); sourceFixture.Map(jira, secret);
var monitoring = new MonitoringFixture(); monitoring.Map(jira, secret); var choices = new ChoicesFixture();
jira.MapGet("/jira/rest/api/2/myself", (HttpContext context) =>
{
    Interlocked.Increment(ref received);
    if (context.Request.Headers.Authorization != "Bearer " + secret) return Results.Unauthorized();
    return mode switch { "unauthorized" => Results.Unauthorized(), "redirect" => Results.Redirect("/redirected"), "malformed" => Results.Text("not json", "application/json"),
        "slow-body" => Results.Stream(async stream => { await stream.WriteAsync("{\"displayName\":\""u8.ToArray(), context.RequestAborted); await stream.FlushAsync(context.RequestAborted); await Task.Delay(Timeout.InfiniteTimeSpan, context.RequestAborted); }, contentType: "application/json"),
        _ => Results.Json(new { key = monitoring.OtherAccount ? "stable-other" : "stable-person", name = "person", active = true, displayName = "Пользователь тестовой Jira" }) };
});
jira.MapGet("/redirected", () => { Interlocked.Increment(ref redirected); return Results.Ok(); });
await jira.StartAsync(token); var jiraUrl = jira.Urls.Single() + "/jira";
if (args.Contains("--monitor-browser") || args.Contains("--statuses-browser") || args.Contains("--sprints-browser"))
{
    await using var browserApp = Build(); await browserApp.StartAsync(token);
    if (args.Contains("--statuses-browser") || args.Contains("--sprints-browser"))
    {
        monitoring.StatusScenario = true; monitoring.SprintScenario = args.Contains("--sprints-browser");
        using var seed = Client(browserApp);
        await Post(seed, PathFor(first, "jira/setup"), new { requestId = Guid.NewGuid(), expectedRevision = 0, sourceUrl = jiraUrl + "/secure/RapidBoard.jspa?rapidView=58&quickFilter=3451" });
        await Post(seed, PathFor(first, "jira/monitor"), new { requestId = Guid.NewGuid(), expectedRevision = 0, action = "start" });
    }
    var start = new ProcessStartInfo("node") { UseShellExecute = false };
    foreach (var arg in new[] { args.Contains("--sprints-browser") ? "tests/TasksPluginSmoke/sprints-browser.mjs" : args.Contains("--statuses-browser") ? "tests/TasksPluginSmoke/statuses-browser.mjs" : "tests/TasksPluginSmoke/monitor-browser.mjs", browserApp.Urls.Single(), first.ToString(), output }) start.ArgumentList.Add(arg);
    using var browser = Process.Start(start)!; await browser.WaitForExitAsync(token); Check(browser.ExitCode == 0, "Visible monitoring Chrome failed");
    await browserApp.StopAsync(token); await jira.StopAsync(token); return;
}
Guid taskId = Guid.Empty;
await using (var app = Build())
{
    await app.StartAsync(token); using var http = Client(app);
    var pluginCatalog = await Get(http, "/api/plugins");
    Check(pluginCatalog["errors"]!.AsArray().Count == 0, "Invalid fixture/package: " + pluginCatalog);
    Check(pluginCatalog["plugins"]!.AsArray().Any(item => item!["id"]!.GetValue<string>() == "tasks"), "Tasks missing from actual catalog: " + pluginCatalog);
    Check((await Get(http, PathFor(first, "tasks")))["items"]!.AsArray().Count == 0, "Initial list not empty");
    var env = await Get(http, PathFor(first, "jira")); Check(env["urlSource"]!.GetValue<string>() == "environment" && env["tokenConfigured"]!.GetValue<bool>(), "Environment fallback missing"); NoSecret(env);
    Check((await Post(http, PathFor(first, "jira/check"), null))["connected"]!.GetValue<bool>(), "Environment Bearer fallback failed");
    var input = new { requestId = Guid.NewGuid(), title = "Задача без worktree", description = "<img src=x onerror=alert(1)>\nОписание задачи", worktree = (object?)null };
    var receipt = await Post(http, PathFor(first, "tasks"), input); taskId = receipt["task"]!["id"]!.GetValue<Guid>();
    Check(receipt["task"]!["worktree"] is null, "Optional worktree became required");
    await Post(http, PathFor(first, "tasks"), input); Check((await Get(http, PathFor(first, "tasks")))["items"]!.AsArray().Count == 1, "Replay duplicated task");
    await Post(http, PathFor(first, "tasks"), input with { title = "Changed" }, 409);
    Check((await Get(http, PathFor(second, "tasks")))["items"]!.AsArray().Count == 0, "Cross-project leak");
    await Status(http, PathFor(second, "receipts/" + input.requestId), 404);
    await Status(http, PathFor(Guid.NewGuid(), "tasks"), 404);
    var catalog = await Get(http, PathFor(first, "worktrees")); Check(catalog["loaded"]!.GetValue<bool>() && catalog["pluginId"]!.GetValue<string>() == "worktree-fixture", "Dynamic actual catalog failed: " + catalog);
    var tree = catalog["items"]![0]!; var link = new { pluginId = "worktree-fixture", directory = tree["directory"]!.GetValue<string>(), branch = tree["branch"]!.GetValue<string>() };
    await Post(http, PathFor(first, $"tasks/{taskId}/worktree"), new { requestId = Guid.NewGuid(), expectedRevision = 1, worktree = link });
    await Post(http, PathFor(first, $"tasks/{taskId}/worktree"), new { requestId = Guid.NewGuid(), expectedRevision = 1, worktree = (object?)null }, 409);
    await settings.SetEnabledAsync(first, "worktree-fixture", false, token);
    Check(!(await Get(http, PathFor(first, "worktrees")))["loaded"]!.GetValue<bool>(), "Disabled source masqueraded as empty success");
    await Post(http, PathFor(first, $"tasks/{taskId}/worktree"), new { requestId = Guid.NewGuid(), expectedRevision = 2, worktree = (object?)null });
    await Post(http, PathFor(first, "tasks"), input with { requestId = Guid.NewGuid(), title = "Независимая задача" });
    await Post(http, PathFor(first, "tasks"), new { requestId = Guid.NewGuid(), title = "Invalid link", description = "", worktree = link }, 409);
    await settings.SetEnabledAsync(first, "worktree-fixture", true, token);
    var saveId = Guid.NewGuid(); var save = new { requestId = saveId, expectedRevision = 0, baseUrl = jiraUrl, token = secret };
    NoSecret(await Post(http, PathFor(first, "jira"), save)); NoSecret(await Post(http, PathFor(first, "jira"), save));
    NoSecret(await Get(http, PathFor(first, "receipts/" + saveId))); NoSecret(await Get(http, PathFor(first, "jira")));
    var legacySnapshot = Path.Combine(data, "tasks", first.ToString("N") + ".json");
    var legacy = JsonNode.Parse(File.ReadAllText(legacySnapshot))!.AsObject(); legacy["jira"]!.AsObject().Remove("setupCompleted"); legacy["jira"]!.AsObject().Remove("sourceUrl"); legacy.Remove("statuses"); File.WriteAllText(legacySnapshot, legacy.ToJsonString());
    Check((await Get(http, PathFor(first, "jira")))["setupCompleted"]?.GetValue<bool>() == false, "Legacy snapshot without setup fields must remain readable and incomplete");
    await Post(http, PathFor(first, "jira"), save with { requestId = Guid.NewGuid() }, 409);
    await Post(http, PathFor(first, "jira"), save with { requestId = Guid.NewGuid(), expectedRevision = 1, baseUrl = "http://remote.invalid" }, 400);
    await Post(http, PathFor(first, "jira"), save with { requestId = Guid.NewGuid(), expectedRevision = 1, baseUrl = jiraUrl + "?secret=" + secret }, 400);
    foreach (var state in new[] { "success", "unauthorized", "redirect", "malformed" })
    {
        mode = state; var check = await Post(http, PathFor(first, "jira/check"), null); NoSecret(check);
        Check(check["connected"]!.GetValue<bool>() == (state == "success"), "Jira check wrong: " + state + check);
    }
    mode = "slow-body"; var bodyDeadline = Stopwatch.StartNew();
    var slowCheck = await Post(http, PathFor(first, "jira/check"), null);
    Check(!slowCheck["connected"]!.GetValue<bool>() && bodyDeadline.Elapsed > TimeSpan.FromSeconds(8) && bodyDeadline.Elapsed < TimeSpan.FromSeconds(14), "Jira check deadline does not cover stalled response body");
    mode = "success"; Check(redirected == 0, "Redirect followed with credential");
    await sourceFixture.Run(http, first, second, jiraUrl, token); Check(redirected == 0, "Source followed redirect");
    var files = Directory.EnumerateFiles(Path.Combine(data, "tasks"), "*", SearchOption.AllDirectories).ToArray();
    Check(files.Any(file => file.EndsWith(".xml")), "DPAPI key ring not initialized");
    foreach (var file in files) { var text = File.ReadAllText(file); Check(!text.Contains(secret), "Secret plaintext at rest: " + file); if (file.EndsWith(".xml")) Check(text.Contains("encryptedSecret"), "Unencrypted key ring"); }
    await settings.SetEnabledAsync(first, "tasks", false, token); await Status(http, PathFor(first, "tasks"), 403); await Post(http, PathFor(first, "jira/check"), null, 403);
    var configCalls = sourceFixture.ConfigCalls;
    await Status(http, PathFor(first, "jira/source/filter?sourceUrl=" + Uri.EscapeDataString(jiraUrl + "/secure/RapidBoard.jspa?rapidView=58&quickFilter=3451")), 403);
    await Status(http, PathFor(Guid.NewGuid(), "jira/source/filter?sourceUrl=" + Uri.EscapeDataString(jiraUrl + "/secure/RapidBoard.jspa?rapidView=58&quickFilter=3451")), 404);
    await Post(http, PathFor(first, "jira/setup"), new { requestId = Guid.NewGuid(), expectedRevision = 1, sourceUrl = jiraUrl + "/secure/RapidBoard.jspa?rapidView=58&quickFilter=3451" }, 403);
    Check(sourceFixture.ConfigCalls == configCalls, "Disabled/unknown project reached Jira diagnostics");
    await settings.SetEnabledAsync(first, "tasks", true, token);
    using (var request = new HttpRequestMessage(HttpMethod.Post, PathFor(first, "tasks")) { Content = JsonContent.Create(input with { requestId = Guid.NewGuid() }) })
    { request.Headers.Add("Origin", "https://foreign.invalid"); using var response = await http.SendAsync(request, token); Check(response.StatusCode == HttpStatusCode.Forbidden, "Cross-origin write accepted"); }
    var stateFile = Path.Combine(data, "tasks", second.ToString("N") + ".json"); File.WriteAllText(stateFile, "{broken");
    await Status(http, PathFor(second, "tasks"), 503); Check(File.ReadAllText(stateFile) == "{broken", "Corrupt snapshot overwritten"); File.Delete(stateFile);
    await File.WriteAllTextAsync(Path.Combine(output, "fixture.json"), JsonSerializer.Serialize(new { url = app.Urls.Single(), first, second, jiraUrl, token = secret }), token);
    if (args.Contains("--browser"))
    {
        var start = new ProcessStartInfo("node") { UseShellExecute = false }; foreach (var arg in new[] { "tests/TasksPluginSmoke/browser.mjs", app.Urls.Single(), first.ToString(), second.ToString(), jiraUrl, output }) start.ArgumentList.Add(arg);
        start.Environment["BOY_SCOUT_VERIFY_SESSION"] = Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION")!;
        start.Environment["PLAYWRIGHT_MODULE"] = Environment.GetEnvironmentVariable("PLAYWRIGHT_MODULE") ?? throw new Exception("Set PLAYWRIGHT_MODULE to the existing Playwright index.mjs before running the browser fixture.");
        using var browser = Process.Start(start)!; await browser.WaitForExitAsync(token); Check(browser.ExitCode == 0, "Visible Chrome failed");
    }
    await SetupFixture.Run(http, sourceFixture, first, second, jiraUrl, token);
    if (args.Contains("--monitor")) await monitoring.Run(http, first, second, settings, choices, data, token);
    if (args.Contains("--statuses")) await StatusesFixture.Run(http, monitoring, first, second, settings, token);
    if (args.Contains("--sprints")) await SprintsFixture.Run(http, monitoring, first, second, data, token);
    // Exercise framework key management/HttpClient/JSON caches before verifying collectible runtime.
    var runtime = app.Services.GetRequiredService<IsolatedPluginRuntime>(); var expected = JsonNode.Parse(File.ReadAllText(Path.Combine(package, "plugin.json")))!["version"]!.GetValue<string>();
    for (var round = 1; round <= 6; round++)
    {
        var next = "0.2." + round;
        var result = await runtime.ReloadAsync("tasks", expected, _ => { var manifest = JsonNode.Parse(File.ReadAllText(Path.Combine(package, "plugin.json")))!; manifest["version"] = next; File.WriteAllText(Path.Combine(package, "plugin.json"), manifest.ToJsonString()); return Task.CompletedTask; }, TimeSpan.FromSeconds(15), token);
        Check(result.RetiredGenerations == round, "Tasks generation retained"); expected = next;
        Check((await Post(http, PathFor(first, "jira/check"), null))["connected"]!.GetValue<bool>(), "Protected settings failed after reload");
        Check((await Get(http, PathFor(second, "jira")))["setupCompleted"]!.GetValue<bool>(), "Reload lost setup completion");
        if (args.Contains("--monitor")) Check((await Get(http, PathFor(first, "jira/monitor")))["monitor"]!["items"]!.AsArray().Count == 51, "Reload lost observations");
        if (args.Contains("--statuses")) Check(StatusesFixture.Ids(await Get(http, PathFor(first, "jira/statuses"))) == "9,4,3", "Reload lost status order/history");
        if (args.Contains("--sprints")) SprintsFixture.Verify(await Get(http, PathFor(first, "jira/monitor")));
    }
    await app.StopAsync(token);
}
await using (var app = Build())
{
    await app.StartAsync(token); using var http = Client(app);
    Check((await Get(http, PathFor(first, "tasks")))["items"]!.AsArray().Any(item => item!["id"]!.GetValue<Guid>() == taskId), "Restart lost task");
    Check((await Post(http, PathFor(first, "jira/check"), null))["connected"]!.GetValue<bool>(), "Restart lost protected token");
    var setup = await Get(http, PathFor(second, "jira")); Check(setup["setupCompleted"]!.GetValue<bool>() && setup["sourceUrl"]!.GetValue<string>().Contains("quickFilter=3451"), "Restart lost setup/source");
    if (args.Contains("--statuses"))
    {
        var savedStatuses = await Get(http, PathFor(first, "jira/statuses"));
        Check(StatusesFixture.Ids(savedStatuses) == "9,4,3" && savedStatuses["items"]![1]!["color"]!.GetValue<string>() == "#0000ff", "Restart lost status order/color/history");
    }
    if (args.Contains("--sprints")) SprintsFixture.Verify(await Get(http, PathFor(first, "jira/monitor")));
    if (args.Contains("--monitor"))
    {
        var snapshot = await Get(http, PathFor(first, "jira/monitor"));
        Check(snapshot["monitor"]!["items"]!.AsArray().Count == 51 && !snapshot["monitor"]!["enabled"]!.GetValue<bool>(), "Restart lost monitoring registry/pause");
    }
    await app.StopAsync(token);
}
await jira.StopAsync(token);
if (args.Contains("--statuses")) await File.WriteAllTextAsync(Path.Combine(output, "statuses-result.json"), "{\"passed\":true,\"actualPrivateHttp\":true,\"newStatusFirst\":true,\"knownStatusReturnsInPlace\":true,\"renameKeepsColor\":true,\"cas\":true,\"receipts\":true,\"projectIsolation\":true,\"reloads\":6}", token);
await File.WriteAllTextAsync(Path.Combine(output, "result.json"), JsonSerializer.Serialize(new { passed = true, realPrivateHttp = true, twoProjects = true, receipts = true, optionalCatalog = true, dpapi = true, restart = true, collectedGenerations = 6, sourcePreview = true, setupPersistence = true, legacySetupSnapshot = true, monitoring = args.Contains("--monitor"), monitoring.Searches, monitoring.Batches, sourceFixture.ShapeDiagnosticsVerified, sourceFixture.EditmodelParserVerified, sourceFixture.MaximumActive, sourceFixture.Writes, received, redirected, browser = args.Contains("--browser"), installed = false }), token);
Console.WriteLine("PASS Tasks actual private runtime, tasks/links/receipts, isolation, Jira bearer/DPAPI/no redirect, restart, six collections. " + output);

WebApplication Build()
{
    var builder = WebApplication.CreateSlimBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.SetMinimumLevel(LogLevel.Warning);
    builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Plugins:DataDirectory"] = data, ["JIRA_BASE_URL"] = jiraUrl, ["JIRA_TOKEN"] = secret });
    builder.Services.AddScoped<IPluginProjectContext>(_ => new Projects(first, second, output)); builder.Services.AddSingleton<IPluginProjectSettings>(settings);
    builder.Services.AddSingleton<IInboxChoiceRequests>(choices);
    using var logs = LoggerFactory.Create(options => options.SetMinimumLevel(LogLevel.Warning)); var plugins = PluginCatalog.Discover(builder.Services, packages, logs.CreateLogger("Plugins"));
    var app = builder.Build();
    app.Use(async (context, next) =>
    {
        try { await next(); }
        finally { if (context.Request.Headers["X-Owned-Observe-Cancel"] == "source-cancel") sourceFixture.OwnerFinished.TrySetResult(); }
    });
    plugins.Map(app);
    if (args.Contains("--statuses-browser")) app.MapPost("/owned-fixture/status-generation/{generation:int}", (int generation) => { monitoring.StatusGeneration = generation; return Results.Ok(); });
    app.MapGet("/api/projects", () => Results.Json(new[] { new { id = first, name = "Первый проект с длинным русским названием" }, new { id = second, name = "Второй проект" } }));
    app.MapGet("/api/inbox/entries", () => Results.Json(new { items = Array.Empty<object>(), sourceErrors = Array.Empty<string>(), nextNotificationsBefore = (long?)null }));
    app.MapGet("/api/workshop/attention", () => Results.Json(new { items = Array.Empty<object>(), errors = Array.Empty<string>() }));
    var ui = Path.GetFullPath("src/TodoGraph.Api/wwwroot"); app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(ui) });
    app.MapFallback((HttpContext context) => context.Request.Path.StartsWithSegments("/api") ? Results.NotFound() : Results.File(Path.Combine(ui, "index.html"), "text/html")); return app;
}
static HttpClient Client(WebApplication app) => new() { BaseAddress = new(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(35) };
static string PathFor(Guid project, string path) => $"/api/plugins/tasks/projects/{project}/{path}";
async Task<JsonObject> Get(HttpClient http, string path) => await http.GetFromJsonAsync<JsonObject>(path, token) ?? throw new Exception("Missing JSON");
async Task Status(HttpClient http, string path, int status) { using var response = await http.GetAsync(path, token); Check((int)response.StatusCode == status, path + " returned " + response.StatusCode + ": " + await response.Content.ReadAsStringAsync(token)); }
async Task<JsonObject> Post(HttpClient http, string path, object? body, int status = 200)
{
    using var response = await http.PostAsJsonAsync(path, body, token); var text = await response.Content.ReadAsStringAsync(token);
    Check((int)response.StatusCode == status, path + " returned " + response.StatusCode + ": " + text); return JsonNode.Parse(text)?.AsObject() ?? throw new Exception("Missing JSON: " + text);
}
static void Copy(string from, string to) { Directory.CreateDirectory(to); foreach (var file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories)) { var target = Path.Combine(to, Path.GetRelativePath(from, file)); Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(file, target); } }
static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
static void NoSecret(JsonObject value) => Check(!value.ToJsonString().Contains(secret), "Secret leaked in JSON response");
sealed class Projects(Guid first, Guid second, string root) : IPluginProjectContext
{
    public Task<string> RepositoryAsync(Guid projectId, CancellationToken token) => projectId == first || projectId == second ? Task.FromResult(Path.Combine(root, projectId.ToString("N"))) : throw new KeyNotFoundException("Unknown owned fixture project");
    public Task DemandIdleAsync(Guid projectId, string directory, CancellationToken token) => Task.CompletedTask;
}
sealed class Settings : IPluginProjectSettings
{
    private readonly ConcurrentDictionary<(Guid Project, string Plugin), bool> disabled = new();
    public Task<IReadOnlySet<string>> DisabledAsync(Guid projectId, CancellationToken token) => Task.FromResult<IReadOnlySet<string>>(disabled.Where(item => item.Key.Project == projectId && item.Value).Select(item => item.Key.Plugin).ToHashSet(StringComparer.Ordinal));
    public Task SetEnabledAsync(Guid projectId, string pluginId, bool enabled, CancellationToken token) { disabled[(projectId, pluginId)] = !enabled; return Task.CompletedTask; }
}
