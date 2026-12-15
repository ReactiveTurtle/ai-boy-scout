using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Plugins;
using TodoGraph.Plugins.Host;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
if (args is not [var fixtureDirectory, var outputDirectory]) throw new Exception("Pass owned fixture binaries and a new output directory.");
var root = Path.GetFullPath(outputDirectory); if (Directory.Exists(root)) throw new Exception("Output must be new.");
var packages = Path.Combine(root, "plugins"); Directory.CreateDirectory(packages);
var project = Guid.Parse("11111111-1111-1111-1111-111111111111"); var foreign = Guid.Parse("22222222-2222-2222-2222-222222222222");
var settings = new Settings(); using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3)); var token = deadline.Token;
var target = Install("project-proof", project, Api());
var targetManifest = ReadManifest(target);
targetManifest["contributions"] = new JsonArray(Ui("worktree.tab", "owned-tab", 20, new JsonArray("fixture-links")), Ui("worktree.panel", "owned-z-panel", 10), Ui("worktree.panel", "owned-a-panel", 10));
Save(target, targetManifest);
Install("caller-proof", project, null);
Install("foreign-proof", foreign, Api());
Install("global-proof", null, GlobalApi());
var iconManifest = ReadManifest(Path.Combine(packages, "global-proof")); iconManifest["icon"] = "view_kanban"; Save(Path.Combine(packages, "global-proof"), iconManifest);
Install("global-other", null, GlobalApi());
var dependent = Install("dependent-proof", project, Api()); var dependentManifest = ReadManifest(dependent); dependentManifest["dependencies"] = new JsonArray("project-proof"); Save(dependent, dependentManifest);
var disabled = Install("disabled-proof", null, GlobalApi()); File.WriteAllText(Path.Combine(disabled, "disabled"), "Owned disabled fixture.");
var old = Path.Combine(packages, "old-ui"); Directory.CreateDirectory(old); Save(old, new JsonObject { ["id"] = "old-ui", ["name"] = "Old manifest", ["version"] = "1.0.0", ["apiVersion"] = 1, ["contributions"] = new JsonArray() });
var malformed = new List<string>();
foreach (var icon in new[] { "https://foreign.invalid/icon.svg", "<svg>", "View_Kanban", " view_kanban", "view_kanban\n", "", new string('a', 65) })
    Bad("icon-invalid-" + malformed.Count, manifest => manifest["icon"] = icon);
Bad("icon-null", manifest => manifest["icon"] = null);
Bad("icon-case", manifest => manifest["Icon"] = "view_kanban");
var sourceUi = Path.Combine(packages, "owned-source-ui"); Directory.CreateDirectory(sourceUi); File.WriteAllText(Path.Combine(sourceUi, "main.js"), "// owned fixture");
Save(sourceUi, new JsonObject { ["id"] = "owned-source-ui", ["name"] = "Owned source UI", ["version"] = "1.0.0", ["apiVersion"] = 1, ["contributions"] = new JsonArray(Ui("worktree.remarks", "owned-source-aa", 20), Ui("worktree.remarks", "owned-source-bb", 10)) });
foreach (var id in new[] { "alias-collision-aa", "alias-collision-bb" })
{
    var directory = Install(id, null, null); var manifest = ReadManifest(directory); manifest["contributions"] = new JsonArray(Ui("worktree.tab", "owned-collision", 0, new JsonArray("shared-view"))); Save(directory, manifest);
}
foreach (var reserved in new[] { "work", "changes", "plugin:owned-tab", "UpperCase", "../escape" })
    Bad("alias-invalid-" + malformed.Count, manifest => manifest["contributions"] = new JsonArray(Ui("worktree.tab", "owned-tab", 0, new JsonArray(reserved))));
Bad("alias-null", manifest => { var contribution = Ui("worktree.tab", "owned-tab", 0); contribution["aliases"] = null; manifest["contributions"] = new JsonArray(contribution); });
Bad("alias-wrong-slot", manifest => manifest["contributions"] = new JsonArray(Ui("project.tab", "owned-tab", 0, new JsonArray("project-alias"))));
Bad("alias-duplicate", manifest => manifest["contributions"] = new JsonArray(Ui("worktree.tab", "owned-tab", 0, new JsonArray("same", "same"))));
Bad("alias-too-many", manifest => manifest["contributions"] = new JsonArray(Ui("worktree.tab", "owned-tab", 0, new JsonArray(Enumerable.Range(0, 9).Select(index => (JsonNode?)JsonValue.Create("alias-" + index)).ToArray()))));
Bad("api-null", manifest => manifest["api"] = null);
Bad("api-unknown", manifest => manifest["api"]!["unexpected"] = true);
Bad("api-duplicate-op", manifest => manifest["api"]!["operations"]!.AsArray().Add(manifest["api"]!["operations"]![0]!.DeepClone()));
Bad("api-url", manifest => manifest["api"]!["operations"]![0]!["path"] = "https://foreign.invalid/secrets");
Bad("api-traversal", manifest => manifest["api"]!["operations"]![0]!["path"] = "/projects/{projectId}/../secrets");
Bad("api-percent", manifest => manifest["api"]!["operations"]![0]!["path"] = "/projects/{projectId}/%2e%2e/secrets");
Bad("api-header", manifest => manifest["api"]!["operations"]![0]!["parameters"]![0]!["location"] = "header");
Bad("api-schema", manifest => manifest["api"]!["operations"]![0]!["responseSchema"]!["$ref"] = "http://foreign.invalid/schema");
Bad("api-case", manifest => { manifest["API"] = manifest["api"]!.DeepClone(); manifest.Remove("api"); });
var duplicate = Install("api-duplicate-key", null, GlobalApi()); File.WriteAllText(Path.Combine(duplicate, "plugin.json"), File.ReadAllText(Path.Combine(duplicate, "plugin.json")).Replace("\"contractVersion\":\"1.0\"", "\"contractVersion\":\"1.0\",\"contractVersion\":\"1.0\"")); malformed.Add("api-duplicate-key");
foreach (var slot in new[] { "project.tab", "worktree.panel" })
{
    var id = slot.Replace('.', '-') + "-missing-title"; var directory = Install(id, null, null); File.WriteAllText(Path.Combine(directory, "main.js"), "// owned fixture");
    var manifest = ReadManifest(directory); manifest["contributions"] = new JsonArray(new JsonObject { ["slot"] = slot, ["entry"] = "main.js", ["element"] = "owned-fixture" }); Save(directory, manifest); malformed.Add(id);
}

var builder = WebApplication.CreateSlimBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
builder.Services.AddSingleton<IPluginProjectSettings>(settings); builder.Services.AddScoped<IPluginProjectContext>(_ => new Projects(project, foreign, root));
using var logs = LoggerFactory.Create(options => options.ClearProviders()); var catalog = PluginCatalog.Discover(builder.Services, packages, logs.CreateLogger("Plugins"));
await using var app = builder.Build(); catalog.Map(app); await app.StartAsync(token);
using var http = new HttpClient { BaseAddress = new(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(30) };
await using var scope = app.Services.CreateAsyncScope(); var api = scope.ServiceProvider.GetRequiredService<IPluginPublicApi>();
var retained = new List<Task<JsonObject>>();
try
{
    var hostCatalog = await http.GetFromJsonAsync<JsonObject>("/api/plugins", token) ?? throw new Exception("Missing host catalog.");
    Check(hostCatalog["plugins"]!.AsArray().Single(row => row!["id"]!.GetValue<string>() == "global-proof")!["icon"]!.GetValue<string>() == "view_kanban", "Manifest icon was not exposed in host catalog");
    Check(hostCatalog["plugins"]!.AsArray().Single(row => row!["id"]!.GetValue<string>() == "old-ui")!["icon"] is null, "Legacy manifest without icon must remain valid");
    foreach (var id in new[] { "global-proof", "global-other" })
    {
        var marker = Path.Combine(packages, id, "disabled");
        using (var response = await http.PostAsJsonAsync($"/api/plugins/{id}/enabled", new { enabled = false }, token))
        {
            Check(response.IsSuccessStatusCode, "Private dispatch shadowed the host disable route: " + id + " " + (int)response.StatusCode);
            var receipt = await response.Content.ReadFromJsonAsync<JsonObject>(token);
            Check(File.Exists(marker) && receipt?["restartRequired"]?.GetValue<bool>() == true && receipt?["enabled"]?.GetValue<bool>() == false,
                "Host disable did not persist its addressed restart-required intent: " + id);
        }
        using var restored = await http.PostAsJsonAsync($"/api/plugins/{id}/enabled", new { enabled = true }, token);
        Check(restored.IsSuccessStatusCode && !File.Exists(marker), "Host enable was intercepted by private dispatch: " + id);
    }
    using (var request = new HttpRequestMessage(HttpMethod.Post, "/api/plugins/global-proof/enabled") { Content = JsonContent.Create(new { enabled = false }) })
    {
        request.Headers.Add("Origin", "https://foreign.invalid");
        using var response = await http.SendAsync(request, token);
        Check(response.StatusCode == HttpStatusCode.Forbidden && !File.Exists(Path.Combine(packages, "global-proof", "disabled")), "Host enable route lost its origin guard.");
    }
    using (var unknown = await http.PostAsJsonAsync("/api/plugins/unknown-proof/enabled", new { enabled = false }, token))
        Check(unknown.StatusCode == HttpStatusCode.NotFound && !Directory.Exists(Path.Combine(packages, "unknown-proof")), "Unknown enable target created a package or used a fallback.");
    foreach (var id in malformed) Check(hostCatalog["errors"]!.AsArray().Any(node => node!["id"]!.GetValue<string>() == id), "Malformed manifest accepted: " + id);
    foreach (var id in new[] { "alias-collision-aa", "alias-collision-bb" })
        Check(hostCatalog["errors"]!.AsArray().Any(node => node!["id"]!.GetValue<string>() == id && node["code"]?.GetValue<string>() == "PluginUiAliasConflict") && app.Services.GetRequiredService<IsolatedPluginRuntime>().Read(id) is null, "Alias conflict used first-wins or executed a conflicting package: " + id);
    var global = await Get("/api/plugin-catalog");
    Check(Has(global, "global-proof") && Has(global, "global-other") && Has(global, "old-ui") && !Has(global, "project-proof"), "Global catalog leaked project package or lost legacy metadata.");
    Check(Plugin(global, "global-proof")["name"]!.GetValue<string>() == Plugin(global, "global-other")["name"]!.GetValue<string>(), "Stable IDs fixture names unexpectedly differ.");
    Check(!Plugin(global, "disabled-proof")["available"]!.GetValue<bool>(), "Globally disabled package is available.");
    Check(global["slots"]!.AsArray().Any(node => node!["id"]!.GetValue<string>() == "project.tab" && node["titleRequired"]!.GetValue<bool>()) && global["slots"]!.AsArray().Any(node => node!["id"]!.GetValue<string>() == "worktree.panel"), "New UI slots missing from authoritative catalog.");
    foreach (var slot in new[] { "repository.row-tags", "repository.row-details" })
    {
        var descriptor = global["slots"]!.AsArray().Single(node => node!["id"]!.GetValue<string>() == slot)!;
        Check(descriptor["context"]!.GetValue<string>() == "worktree" && descriptor["contextFields"]!.AsArray().Any(field => field!.GetValue<string>() == "directory"), "Row extensions lost exact worktree scope: " + slot);
    }
    Check(Plugin(global, "global-proof")["api"] is null, "List includes heavyweight schemas.");
    Check(Plugin(global, "owned-source-ui")["contributionSlots"]!.AsArray().Select(node => node!.GetValue<string>()).SequenceEqual(new[] { "worktree.remarks" }), "Lightweight discovery does not expose distinct declared contribution slots.");
    var projectCatalog = await Get($"/api/plugin-catalog?projectId={project}");
    Check(Has(projectCatalog, "project-proof") && !Has(projectCatalog, "foreign-proof"), "Project catalog ownership failed.");
    var detail = await Get($"/api/plugin-catalog/project-proof?projectId={project}"); Check(detail["api"]!["operations"]!.AsArray().Count >= 8, "Public API detail missing declarations.");
    Check(detail["contributions"]![0]!["element"]!.GetValue<string>() == "owned-a-panel" && detail["contributions"]![1]!["element"]!.GetValue<string>() == "owned-z-panel", "Contribution priority/ties depend on declaration order rather than technical key.");
    Check(detail["contributions"]![2]!["aliases"]![0]!.GetValue<string>() == "fixture-links" && hostCatalog["plugins"]!.AsArray().Single(node => node!["id"]!.GetValue<string>() == "project-proof")!["contributions"]!.AsArray().Single(node => node!["slot"]!.GetValue<string>() == "worktree.tab")!["aliases"]![0]!.GetValue<string>() == "fixture-links", "Alias metadata missing from public detail or runtime UI manifest.");
    detail["api"]!["description"] = "Consumer mutation"; Check((await api.DescribeAsync("project-proof", project, token))["api"]!["description"]!.GetValue<string>() != "Consumer mutation", "Detached detail mutated host metadata.");
    Check((await http.GetAsync($"/api/plugin-catalog/foreign-proof?projectId={project}", token)).StatusCode == HttpStatusCode.Forbidden, "Foreign detail exposed.");
    Check((await http.GetAsync($"/api/plugin-catalog?projectId={Guid.NewGuid()}", token)).StatusCode == HttpStatusCode.NotFound, "Unknown project accepted.");
    using (var request = new HttpRequestMessage(HttpMethod.Get, "/api/plugin-catalog")) { request.Headers.Add("Origin", "https://foreign.invalid"); using var response = await http.SendAsync(request, token); Check(response.StatusCode == HttpStatusCode.Forbidden, "Discovery origin guard failed."); }
    using (var response = await http.GetAsync("/api/plugin-catalog", token)) Check(response.Headers.CacheControl?.NoStore == true, "Catalog is cacheable.");
    var read = await api.ReadAsync("project-proof", "data.read", "1.0", project, new JsonObject { ["directory"] = "D:/owned path/a&b" }, token);
    Check(read["statusCode"]!.GetValue<int>() == 200 && read["body"]!["directory"]!.GetValue<string>() == "D:/owned path/a&b", "Declared primitive query binding failed.");
    Check((await api.ReadAsync("global-proof", "global.read", "1.0", null, new(), token))["body"]!["global"]!.GetValue<bool>(), "Global declared read failed.");
    Check((await api.ReadAsync("project-proof", "failure.read", "1.0", project, new(), token))["statusCode"]!.GetValue<int>() == 409, "Non-success response was disguised as success.");
    await Reject<InvalidOperationException>(() => api.ReadAsync("project-proof", "data.read", "2.0", project, new() { ["directory"] = "." }, token));
    await Reject<KeyNotFoundException>(() => api.ReadAsync("project-proof", "undeclared", "1.0", project, new(), token));
    await Reject<UnauthorizedAccessException>(() => api.ReadAsync("project-proof", "data.write", "1.0", project, new() { ["directory"] = "." }, token));
    await Reject<UnauthorizedAccessException>(() => api.ReadAsync("project-proof", "unsafe.read", "1.0", project, new(), token));
    await Reject<UnauthorizedAccessException>(() => api.ReadAsync("project-proof", "permission.read", "1.0", project, new(), token));
    await Reject<ArgumentException>(() => api.ReadAsync("project-proof", "data.read", "1.0", project, new() { ["directory"] = ".", ["projectId"] = foreign.ToString() }, token));
    await Reject<ArgumentException>(() => api.ReadAsync("project-proof", "data.read", "1.0", project, new() { ["directory"] = "x\r\nAuthorization: injected" }, token));
    await Reject<ArgumentException>(() => api.ReadAsync("project-proof", "data.read", "1.0", project, new() { ["directory"] = ".", ["headers"] = "injected" }, token));
    await Reject<ArgumentException>(() => api.ReadAsync("project-proof", "data.read", "1.0", project, new() { ["directory"] = true }, token));
    await Reject<ArgumentException>(() => api.ReadAsync("project-proof", "data.read", "1.0", project, new() { ["directory"] = new string('a', 17000) }, token));
    await Reject<InvalidOperationException>(() => api.ReadAsync("project-proof", "large.read", "1.0", project, new(), token));
    await Reject<InvalidOperationException>(() => api.ReadAsync("project-proof", "redirect.read", "1.0", project, new(), token));
    using (var cancelled = new CancellationTokenSource(TimeSpan.FromMilliseconds(150))) await Reject<OperationCanceledException>(() => api.ReadAsync("project-proof", "slow.read", "1.0", project, new(), cancelled.Token));
    await settings.SetEnabledAsync(project, "project-proof", false, token);
    Check(!Plugin(await Get($"/api/plugin-catalog?projectId={project}"), "dependent-proof")["available"]!.GetValue<bool>(), "Disabled dependency did not affect catalog.");
    await Reject<UnauthorizedAccessException>(() => api.ReadAsync("dependent-proof", "data.read", "1.0", project, new() { ["directory"] = "." }, token));
    Check((await Imported("caller-proof", project, "project-proof", "data.read", project)).StatusCode == HttpStatusCode.Forbidden, "Disabled optional target did not return explicit source unavailability.");
    Check((await Imported("caller-proof", project, "global-other", "data.read", project)).StatusCode == HttpStatusCode.OK, "Disabled optional target disabled its independent consumer or another source.");
    await settings.SetEnabledAsync(project, "project-proof", true, token);
    Check((await Imported("caller-proof", project, "project-proof", "data.read", project)).StatusCode == HttpStatusCode.OK, "Caller-bound import did not perform a real target read.");
    Check((await Imported("caller-proof", project, "foreign-proof", "data.read", foreign)).StatusCode == HttpStatusCode.Forbidden, "Project-owned caller spoofed another project.");
    Check((await Imported("caller-proof", project, "global-proof", "global.read", null)).StatusCode == HttpStatusCode.Forbidden, "Project-owned caller escaped to global context.");
    await settings.SetEnabledAsync(foreign, "global-proof", false, token);
    Check((await Imported("global-proof", project, "foreign-proof", "data.read", foreign)).StatusCode == HttpStatusCode.Forbidden, "Import failed to check caller enablement in supplied context.");
    await settings.SetEnabledAsync(foreign, "global-proof", true, token);
    var runtime = app.Services.GetRequiredService<IsolatedPluginRuntime>(); var expected = "1.0.0";
    for (var round = 1; round <= 6; round++)
    {
        var operation = api.ReadAsync("project-proof", "data.read", "1.0", project, new() { ["directory"] = "." }, token); retained.Add(operation); await operation;
        var next = "1." + round + ".0";
        var result = await runtime.ReloadAsync("project-proof", expected, _ => { var manifest = ReadManifest(target); manifest["version"] = next; manifest["name"] = "Renamed " + round; manifest["api"] = Api(true); Save(target, manifest); return Task.CompletedTask; }, TimeSpan.FromSeconds(12), token);
        Check(result.RetiredGenerations == round, "Completed public read retained private ALC.");
        var current = await api.DescribeAsync("project-proof", project, token);
        Check(current["version"]!.GetValue<string>() == next && current["name"]!.GetValue<string>() == "Renamed " + round && current["api"]!["operations"]![0]!["path"]!.GetValue<string>().EndsWith("data-new"), "Catalog retained startup API metadata after scoped reload.");
        Check((await api.ReadAsync("project-proof", "data.read", "1.0", project, new() { ["directory"] = "." }, token))["body"]!["tag"]!.GetValue<string>() == "updated", "Dispatch retained old operation after data-only metadata update.");
        expected = next;
    }
    await File.WriteAllTextAsync(Path.Combine(root, "result.json"), new JsonObject { ["passed"] = true, ["realHttp"] = true, ["realIsolatedPackages"] = true, ["callerBound"] = true, ["retiredGenerations"] = 6, ["installed"] = false }.ToJsonString(), token);
    Console.WriteLine("PASS plugin discovery: declarative metadata, owned HTTP/private runtime reads, guards/bounds, caller scope, live metadata and six collections. " + root);
}
finally { http.CancelPendingRequests(); await app.StopAsync(token); GC.KeepAlive(retained); }

async Task<JsonObject> Get(string path) => await http.GetFromJsonAsync<JsonObject>(path, token) ?? throw new Exception("Missing JSON: " + path);
async Task<HttpResponseMessage> Imported(string caller, Guid routeProject, string targetId, string operation, Guid? context)
{
    var arguments = operation == "data.read" ? "{\"directory\":\".\"}" : "{}";
    return await http.GetAsync($"/api/plugins/{caller}/projects/{routeProject}/read?pluginId={targetId}&operationId={operation}&contractVersion=1.0&arguments={Uri.EscapeDataString(arguments)}" + (context is null ? "" : "&contextProjectId=" + context), token);
}
string Install(string id, Guid? owner, JsonObject? api)
{
    var directory = Path.Combine(packages, id); Directory.CreateDirectory(directory);
    foreach (var file in Directory.GetFiles(fixtureDirectory)) File.Copy(file, Path.Combine(directory, Path.GetFileName(file)));
    File.WriteAllText(Path.Combine(directory, "main.js"), "// owned fixture");
    var manifest = new JsonObject { ["id"] = id, ["name"] = "Identical display name", ["version"] = "1.0.0", ["apiVersion"] = 1, ["runtimeMode"] = "isolated-v1", ["assembly"] = "DiscoveryFixture.dll", ["dependencies"] = new JsonArray(), ["contributions"] = new JsonArray() };
    if (api is not null) manifest["api"] = api;
    Save(directory, manifest);
    if (owner is not null) File.WriteAllText(Path.Combine(directory, PluginInstallation.FileName), JsonSerializer.Serialize(new PluginInstallation(owner, "Owned project"), new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    return directory;
}
void Bad(string id, Action<JsonObject> change) { var directory = Install(id, null, Api()); var manifest = ReadManifest(directory); change(manifest); Save(directory, manifest); malformed.Add(id); }
static JsonObject ReadManifest(string directory) => JsonNode.Parse(File.ReadAllText(Path.Combine(directory, "plugin.json")))!.AsObject();
static void Save(string directory, JsonObject manifest) => File.WriteAllText(Path.Combine(directory, "plugin.json"), manifest.ToJsonString());
static JsonObject Ui(string slot, string element, int order, JsonArray? aliases = null)
{
    var ui = new JsonObject { ["slot"] = slot, ["entry"] = "main.js", ["element"] = element, ["title"] = "Owned fixture UI", ["order"] = order };
    if (aliases is not null) ui["aliases"] = aliases;
    return ui;
}
static bool Has(JsonObject catalog, string id) => catalog["plugins"]!.AsArray().Any(node => node!["id"]!.GetValue<string>() == id);
static JsonObject Plugin(JsonObject catalog, string id) => catalog["plugins"]!.AsArray().Single(node => node!["id"]!.GetValue<string>() == id)!.AsObject();
static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
static async Task Reject<T>(Func<Task<JsonObject>> action) where T : Exception { try { await action(); } catch (T) { return; } throw new Exception("Expected refusal: " + typeof(T).Name); }
static JsonObject Api(bool updated = false)
{
    var operations = new JsonArray(Operation("data.read", updated ? "data-new" : "data", directory: true), Operation("failure.read", "failure"), Operation("large.read", "large"), Operation("slow.read", "slow"), Operation("redirect.read", "redirect"), Operation("unsafe.read", "unsafe", readOnly: false), Operation("data.write", "data", method: "POST", directory: true), Operation("permission.read", "permission", permissions: new JsonArray("read.secret")));
    return new JsonObject { ["contractVersion"] = "1.0", ["description"] = updated ? "Updated owned public API" : "Owned public API", ["operations"] = operations };
}
static JsonObject Operation(string id, string suffix, string method = "GET", bool readOnly = true, bool directory = false, JsonArray? permissions = null)
{
    var parameters = new JsonArray();
    if (id != "data.read") parameters.Add(new JsonObject { ["name"] = "projectId", ["location"] = "path", ["required"] = true, ["schema"] = new JsonObject { ["type"] = "string" } });
    if (directory) parameters.Add(new JsonObject { ["name"] = "directory", ["location"] = "query", ["required"] = true, ["schema"] = new JsonObject { ["type"] = "string" } });
    return new JsonObject { ["id"] = id, ["description"] = "Owned fixture operation", ["method"] = method, ["path"] = "/projects/{projectId}/" + suffix, ["context"] = "project", ["readOnly"] = readOnly, ["parameters"] = parameters, ["responseSchema"] = new JsonObject { ["type"] = "object" }, ["permissions"] = permissions ?? new JsonArray() };
}
static JsonObject GlobalApi() => new() { ["contractVersion"] = "1.0", ["description"] = "Owned global fixture API", ["operations"] = new JsonArray(new JsonObject { ["id"] = "global.read", ["description"] = "Owned global read", ["method"] = "GET", ["path"] = "/global", ["context"] = "global", ["readOnly"] = true, ["parameters"] = new JsonArray(), ["responseSchema"] = new JsonObject { ["type"] = "object" }, ["permissions"] = new JsonArray() }, Operation("data.read", "data", directory: true)) };
sealed class Projects(Guid project, Guid foreign, string directory) : IPluginProjectContext
{
    public Task<string> RepositoryAsync(Guid projectId, CancellationToken token) => projectId == project || projectId == foreign ? Task.FromResult(directory) : throw new KeyNotFoundException("Unknown fixture project.");
    public Task DemandIdleAsync(Guid projectId, string path, CancellationToken token) => Task.CompletedTask;
}
sealed class Settings : IPluginProjectSettings
{
    private readonly ConcurrentDictionary<(Guid Project, string Plugin), bool> disabled = new();
    public Task<IReadOnlySet<string>> DisabledAsync(Guid projectId, CancellationToken token) => Task.FromResult<IReadOnlySet<string>>(disabled.Where(item => item.Key.Project == projectId && item.Value).Select(item => item.Key.Plugin).ToHashSet(StringComparer.Ordinal));
    public Task SetEnabledAsync(Guid projectId, string pluginId, bool enabled, CancellationToken token) { disabled[(projectId, pluginId)] = !enabled; return Task.CompletedTask; }
}
