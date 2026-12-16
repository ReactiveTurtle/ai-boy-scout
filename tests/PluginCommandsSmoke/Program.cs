using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Plugins;
using TodoGraph.Plugins.Host;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
if (args is ["--launch-presentation-only"]) { LaunchPresentationChecks.Run(); return; }
if (args is ["--release-date-only"]) { ReleaseDateChecks.Run(); return; }
if (args is ["--owned-engine-only"]) { await OwnedEngineChecks.RunAsync(); return; }
if (args is not [var fixtureDirectory, var outputDirectory]) throw new Exception("Pass owned fixture binaries and a new output directory.");
var root = Path.GetFullPath(outputDirectory); if (Directory.Exists(root)) throw new Exception("Output must be new.");
var packages = Path.Combine(root, "plugins"); Directory.CreateDirectory(packages);
var project = Guid.Parse("11111111-1111-1111-1111-111111111111"); var foreign = Guid.Parse("22222222-2222-2222-2222-222222222222");
var settings = new Settings(); using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(4)); var token = deadline.Token;
var target = Install("target-owned", project, Api());
var caller = Install("caller-owned", project, null);
Install("target-foreign", foreign, Api()); Install("caller-global", null, null);
var dependent = Install("target-dependent", project, Api()); var dependentManifest = Manifest(dependent); dependentManifest["dependencies"] = new JsonArray("target-owned"); Save(dependent, dependentManifest);
var malformed = new List<string>();
Bad("schema-null", op => op["requestSchema"] = null);
Bad("schema-read", op => { op["method"] = "GET"; op["readOnly"] = true; });
Bad("schema-global", op => { op["context"] = "global"; op["path"] = "/command"; op["parameters"] = new JsonArray(); });
Bad("schema-no-request", op => op["requestSchema"]!["required"] = new JsonArray());
Bad("schema-no-format", op => op["requestSchema"]!["properties"]!["requestId"]!.AsObject().Remove("format"));
Bad("schema-unknown", op => op["requestSchema"]!["$ref"] = "https://example.invalid/schema");
Bad("admission-unknown", op => op["hostAdmission"] = "unrestricted");
Bad("admission-case", op => op["HostAdmission"] = "application-command-v1");
Bad("admission-missing-fields", op => op["hostAdmission"] = "application-command-v1");
Bad("admission-boolean", op => op["hostAdmission"] = true);
var builder = WebApplication.CreateSlimBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Fixture:Receipts"] = Path.Combine(root, "receipts") });
builder.Services.AddSingleton<IPluginProjectSettings>(settings); builder.Services.AddScoped<IPluginProjectContext>(_ => new Projects(project, foreign, root));
using var logs = LoggerFactory.Create(options => options.ClearProviders()); var catalog = PluginCatalog.Discover(builder.Services, packages, logs.CreateLogger("Plugins"));
await using var app = builder.Build(); catalog.Map(app); await app.StartAsync(token);
using var http = new HttpClient { BaseAddress = new(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(35) };
await using var scope = app.Services.CreateAsyncScope(); var api = scope.ServiceProvider.GetRequiredService<IPluginPublicApi>();
var retained = new List<Task<JsonObject>>();
try
{
    var discovered = await http.GetFromJsonAsync<JsonObject>("/api/plugins", token) ?? throw new Exception("Missing catalog.");
    foreach (var id in malformed) Check(discovered["errors"]!.AsArray().Any(item => item!["id"]!.GetValue<string>() == id), "Invalid command schema accepted: " + id);
    var limits = (await api.CatalogAsync(project, token))["limits"]!;
    Check(limits["controlledMethods"]![0]!.GetValue<string>() == "GET" && limits["controlledCommandMethods"]![0]!.GetValue<string>() == "POST", "Read-only API was widened or commands were not described.");
    await Reject<UnauthorizedAccessException>(() => api.CommandAsync("target-owned", "command.run", "1.0", project, new(), Input(Guid.NewGuid()), token));
    var commandId = Guid.NewGuid(); var input = Input(commandId);
    var first = await Call(input); Check(first.Status == 200 && first.Body["body"]!["callerId"]!.GetValue<string>() == "caller-owned", "Installed caller did not reach actual target with host attribution.");
    Check(first.Body["requestId"]!.GetValue<string>() == commandId.ToString() && Effects(commandId) == 1, "RequestId/effect receipt missing.");
    Check((await Call(input)).Status == 200 && Effects(commandId) == 1, "Owner receipt did not deduplicate exact replay.");
    Check((await Call(Input(commandId, "changed"))).Body["statusCode"]!.GetValue<int>() == 409 && Effects(commandId) == 1, "Same RequestId accepted changed input.");
    var directId = Guid.NewGuid(); using (var response = await http.PostAsJsonAsync($"/api/plugins/target-owned/projects/{project}/commands", Input(directId), token))
        Check(response.StatusCode == HttpStatusCode.Forbidden && Effects(directId) == 0, "Direct HTTP fabricated command attribution.");
    foreach (var suffix in new[] { "commands/", "COMMANDS", "%63ommands" })
    {
        var variant = Guid.NewGuid(); using var response = await http.PostAsJsonAsync($"/api/plugins/target-owned/projects/{project}/" + suffix, Input(variant), token);
        Check(response.StatusCode == HttpStatusCode.Forbidden && Effects(variant) == 0, "Route spelling bypassed mandatory command admission: " + suffix);
    }
    using (var forged = new HttpRequestMessage(HttpMethod.Post, $"/api/plugins/target-owned/projects/{project}/commands") { Content = new StringContent(Input(Guid.NewGuid()).GetRawText(), Encoding.UTF8, "application/json") })
    { forged.Headers.Add("X-TodoGraph-Public-Command", "made-up"); using var response = await http.SendAsync(forged, token); Check(response.StatusCode == HttpStatusCode.Forbidden, "Forged ticket accepted."); }
    await Rejected(Input(Guid.NewGuid()), 409, version: "2.0");
    await Rejected(Input(Guid.NewGuid()), 404, operation: "not-declared");
    await Rejected(Input(Guid.NewGuid()), 403, operation: "legacy.post");
    await Rejected(Input(Guid.NewGuid()), 403, operation: "permission.run");
    await Rejected(Input(Guid.NewGuid()), 403, operation: "receipt.read");
    await Rejected(Input(Guid.NewGuid()), 403, targetId: "target-foreign", context: foreign);
    await Rejected(Input(Guid.NewGuid()), 403, callerId: "caller-global", targetId: "target-owned", context: foreign);
    await Rejected(Input(Guid.NewGuid()), 400, context: Guid.Empty);
    await Rejected(JsonSerializer.SerializeToElement(new { value = "no request" }), 400);
    await Rejected(Input(Guid.Empty), 400);
    await Rejected(JsonSerializer.SerializeToElement(new[] { "not an object" }), 400);
    await Rejected(JsonSerializer.SerializeToElement(new { requestId = 123, value = "not a UUID" }), 400);
    await Rejected(JsonSerializer.SerializeToElement(new { requestId = Guid.NewGuid(), projectId = foreign }), 400);
    using (var duplicate = JsonDocument.Parse("{\"requestId\":\"" + Guid.NewGuid() + "\",\"value\":1,\"value\":2}")) await Rejected(duplicate.RootElement, 400);
    using (var nested = JsonDocument.Parse("{\"requestId\":\"" + Guid.NewGuid() + "\",\"value\":{\"x\":1,\"x\":2}}")) await Rejected(nested.RootElement, 400);
    using (var deep = JsonDocument.Parse("{\"requestId\":\"" + Guid.NewGuid() + "\",\"value\":" + new string('[', 18) + "0" + new string(']', 18) + "}")) await Rejected(deep.RootElement, 400);
    await Rejected(Input(Guid.NewGuid(), new string('x', 65536)), 400);
    await Rejected(Input(Guid.NewGuid()), 400, arguments: new() { ["projectId"] = foreign.ToString() });
    await Rejected(Input(Guid.NewGuid()), 400, arguments: new() { ["headers"] = "spoof" });
    await settings.SetEnabledAsync(project, "caller-owned", false, token);
    await Rejected(Input(Guid.NewGuid()), 403);
    await settings.SetEnabledAsync(project, "caller-owned", true, token);
    await settings.SetEnabledAsync(project, "target-owned", false, token);
    await Rejected(Input(Guid.NewGuid()), 403);
    await Rejected(Input(Guid.NewGuid()), 403, targetId: "target-dependent");
    await settings.SetEnabledAsync(project, "target-owned", true, token);
    // Test dispatch-time checks with a real one-use host ticket, after initial admission.
    var callerRace = Guid.NewGuid(); var callerTicket = Ticket(callerRace);
    await settings.SetEnabledAsync(project, "caller-owned", false, token);
    Check(await SendTicket(callerTicket, Input(callerRace)) == 403 && Effects(callerRace) == 0, "Caller disable after admission reached the handler.");
    await settings.SetEnabledAsync(project, "caller-owned", true, token);
    var targetRace = Guid.NewGuid(); var targetTicket = Ticket(targetRace);
    await settings.SetEnabledAsync(project, "target-owned", false, token);
    Check(await SendTicket(targetTicket, Input(targetRace)) == 403 && Effects(targetRace) == 0, "Target disable after admission reached the handler.");
    await settings.SetEnabledAsync(project, "target-owned", true, token);
    var tamper = Guid.NewGuid(); Check(await SendTicket(Ticket(tamper), Input(tamper, "tampered")) == 403 && Effects(tamper) == 0, "Changed command body reached handler.");
    var once = Guid.NewGuid(); var onceTicket = Ticket(once);
    Check(await SendTicket(onceTicket, Input(once)) == 200 && await SendTicket(onceTicket, Input(once)) == 403 && Effects(once) == 1, "Ticket was reusable.");
    var expired = Guid.NewGuid(); Check(await SendTicket(Ticket(expired, expired: true), Input(expired)) == 403 && Effects(expired) == 0, "Expired ticket accepted.");
    var method = Guid.NewGuid();
    using (var wrongMethod = new HttpRequestMessage(HttpMethod.Get, $"/api/plugins/target-owned/projects/{project}/commands"))
    { wrongMethod.Headers.Add("X-TodoGraph-Public-Command", Ticket(method)); using var response = await http.SendAsync(wrongMethod, token); Check(response.StatusCode == HttpStatusCode.Forbidden && Effects(method) == 0, "Command ticket accepted wrong HTTP method."); }
    foreach (var mode in new[] { "bad-json", "large", "redirect", "slow" })
    {
        var lost = Guid.NewGuid(); var outcome = await Call(Input(lost, mode: mode), cancelAfter: mode == "slow" ? 700 : null);
        Check(outcome.Status == 409 && outcome.Body["unknown"]!.GetValue<bool>() && outcome.Body["requestId"]!.GetValue<string>() == lost.ToString(), "Lost response became retryable failure: " + mode);
        Check(Effects(lost) == 1, "Command was retried or not dispatched: " + mode);
        var receipt = await api.ReadAsync("target-owned", "receipt.read", "1.0", project, new() { ["requestId"] = lost.ToString() }, token);
        Check(receipt["statusCode"]!.GetValue<int>() == 200 && receipt["body"]!["requestId"]!.GetValue<string>() == lost.ToString(), "Original owner receipt cannot reconcile unknown command: " + mode);
    }
    var failed = Guid.NewGuid(); var failure = await Call(Input(failed, mode: "failure"));
    Check(failure.Status == 200 && failure.Body["statusCode"]!.GetValue<int>() == 409 && Effects(failed) == 1, "Explicit owner HTTP status was hidden or treated as no effect.");
    var cancelled = Guid.NewGuid(); var beforeDispatch = await Call(Input(cancelled), cancelAfter: 0);
    Check(!beforeDispatch.Body["unknown"]!.GetValue<bool>() && Effects(cancelled) == 0, "Pre-dispatch cancellation sent the command.");
    var runtime = app.Services.GetRequiredService<IsolatedPluginRuntime>(); var expected = "1.0.0";
    for (var round = 1; round <= 6; round++)
    {
        var completed = CallRetained(Input(Guid.NewGuid())); retained.Add(completed); await completed;
        var stale = Guid.NewGuid(); var staleTicket = Ticket(stale);
        var next = "1." + round + ".0"; var generation = round;
        var result = await runtime.ReloadAsync("target-owned", expected, _ => { var manifest = Manifest(target); manifest["version"] = next; manifest["api"] = Api(generation); Save(target, manifest); return Task.CompletedTask; }, TimeSpan.FromSeconds(12), token);
        Check(result.RetiredGenerations == round, "Command result/ticket retained target generation.");
        Check(await SendTicket(staleTicket, Input(stale)) == 409 && Effects(stale) == 0, "Old declaration ticket executed after target reload.");
        var callerResult = await runtime.ReloadAsync("caller-owned", expected, _ => { var manifest = Manifest(caller); manifest["version"] = next; Save(caller, manifest); return Task.CompletedTask; }, TimeSpan.FromSeconds(12), token);
        Check(callerResult.RetiredGenerations == round, "Completed command retained caller generation.");
        Check((await Call(Input(Guid.NewGuid()))).Body["body"]!["callerId"]!.GetValue<string>() == "caller-owned", "Caller-bound command broke after reload.");
        expected = next;
    }
    await File.WriteAllTextAsync(Path.Combine(root, "result.json"), new JsonObject { ["passed"] = true, ["realHttp"] = true, ["callerBound"] = true, ["ownerReceipts"] = true,
        ["dispatchRaces"] = true, ["unknownNotRetried"] = true, ["targetGenerationsRetired"] = 6, ["callerGenerationsRetired"] = 6, ["installed"] = false,
        ["hostSha256"] = Hash(typeof(PluginCatalog).Assembly.Location), ["contractsSha256"] = Hash(typeof(IPluginPublicApi).Assembly.Location) }.ToJsonString(), token);
    Console.WriteLine("PASS controlled plugin commands: actual caller/target HTTP, bounds, dispatch races, original receipts, unknown outcomes and six caller/target collections. " + root);
}
finally { http.CancelPendingRequests(); await app.StopAsync(token); GC.KeepAlive(retained); }

async Task<(int Status, JsonObject Body)> Call(JsonElement input, string callerId = "caller-owned", string targetId = "target-owned", string operation = "command.run", string version = "1.0", Guid? context = null, JsonObject? arguments = null, int? cancelAfter = null)
{
    var envelope = new JsonObject { ["input"] = JsonNode.Parse(input.GetRawText()), ["arguments"] = arguments ?? new() };
    using var response = await http.PostAsJsonAsync($"/api/plugins/{callerId}/projects/{project}/call?target={targetId}&operation={operation}&version={version}" +
        (context is null ? "" : "&contextProjectId=" + context) + (cancelAfter is null ? "" : "&cancelAfter=" + cancelAfter), envelope, token);
    return ((int)response.StatusCode, await response.Content.ReadFromJsonAsync<JsonObject>(token) ?? throw new Exception("Missing command JSON."));
}
async Task<JsonObject> CallRetained(JsonElement input) { var call = await Call(input); Check(call.Status == 200, "Retained command failed."); return call.Body; }
async Task Rejected(JsonElement input, int status, string callerId = "caller-owned", string targetId = "target-owned", string operation = "command.run", string version = "1.0", Guid? context = null, JsonObject? arguments = null)
{
    var result = await Call(input, callerId, targetId, operation, version, context, arguments);
    Check(result.Status == status && result.Body["unknown"]?.GetValue<bool>() != true, "Expected known pre-dispatch refusal " + status + ": " + result.Body);
    if (input.ValueKind == JsonValueKind.Object && input.TryGetProperty("requestId", out var requestId) && requestId.ValueKind == JsonValueKind.String && requestId.TryGetGuid(out var id)) Check(Effects(id, targetId, context ?? project) == 0, "Rejected command had an effect.");
}
string Ticket(Guid requestId, bool expired = false)
{
    var manifest = catalog.PublicManifest("target-owned"); var operation = PluginCatalog.DemandPublicOperation(manifest, "command.run", "1.0", project, true);
    var payload = PluginPublicCommand.Capture(Input(requestId));
    return catalog.RegisterPublicCall(new("target-owned", "command.run", "1.0", project, "caller-owned", $"/projects/{project}/commands", operation.ToJsonString(),
        DateTimeOffset.UtcNow.AddSeconds(expired ? -1 : 15), requestId, payload.Bytes.Length, payload.Digest));
}
async Task<int> SendTicket(string ticket, JsonElement input)
{
    using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/plugins/target-owned/projects/{project}/commands") { Content = new StringContent(input.GetRawText(), Encoding.UTF8, "application/json") };
    request.Headers.Add("X-TodoGraph-Public-Command", ticket); using var response = await http.SendAsync(request, token); return (int)response.StatusCode;
}
int Effects(Guid id, string targetId = "target-owned", Guid? context = null)
{
    var file = Path.Combine(root, "receipts", targetId, (context ?? project).ToString(), id.ToString("N") + ".json.effects");
    return File.Exists(file) ? File.ReadAllLines(file).Length : 0;
}
string Install(string id, Guid? owner, JsonObject? api)
{
    var directory = Path.Combine(packages, id); Directory.CreateDirectory(directory);
    foreach (var file in Directory.GetFiles(fixtureDirectory)) File.Copy(file, Path.Combine(directory, Path.GetFileName(file)));
    var manifest = new JsonObject { ["id"] = id, ["name"] = "Owned command fixture", ["version"] = "1.0.0", ["apiVersion"] = 1, ["runtimeMode"] = "isolated-v1", ["assembly"] = "CommandFixture.dll", ["dependencies"] = new JsonArray(), ["contributions"] = new JsonArray() };
    if (api is not null) manifest["api"] = api; Save(directory, manifest);
    if (owner is not null) File.WriteAllText(Path.Combine(directory, PluginInstallation.FileName), JsonSerializer.Serialize(new PluginInstallation(owner, "Owned fixture"), new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    return directory;
}
void Bad(string id, Action<JsonObject> mutate) { var directory = Install(id, null, Api()); var manifest = Manifest(directory); mutate(manifest["api"]!["operations"]![0]!.AsObject()); Save(directory, manifest); malformed.Add(id); }
static JsonObject Manifest(string directory) => JsonNode.Parse(File.ReadAllText(Path.Combine(directory, "plugin.json")))!.AsObject();
static void Save(string directory, JsonObject manifest) => File.WriteAllText(Path.Combine(directory, "plugin.json"), manifest.ToJsonString());
static JsonElement Input(Guid id, string value = "original", string mode = "normal") => JsonSerializer.SerializeToElement(new { requestId = id.ToString(), value, mode });
static JsonObject Api(int generation = 0)
{
    var command = new JsonObject { ["id"] = "command.run", ["description"] = "Bounded owned command generation " + generation, ["method"] = "POST", ["path"] = "/projects/{projectId}/commands", ["context"] = "project", ["readOnly"] = false,
        ["parameters"] = new JsonArray(), ["requestSchema"] = new JsonObject { ["type"] = "object", ["properties"] = new JsonObject { ["requestId"] = new JsonObject { ["type"] = "string", ["format"] = "uuid" }, ["value"] = new JsonObject { ["type"] = "string" }, ["mode"] = new JsonObject { ["type"] = "string" } }, ["required"] = new JsonArray("requestId", "value"), ["additionalProperties"] = false },
        ["responseSchema"] = new JsonObject { ["type"] = "object" }, ["permissions"] = new JsonArray() };
    var legacy = command.DeepClone().AsObject(); legacy["id"] = "legacy.post"; legacy["path"] = "/projects/{projectId}/legacy"; legacy.Remove("requestSchema");
    var permission = command.DeepClone().AsObject(); permission["id"] = "permission.run"; permission["path"] = "/projects/{projectId}/permission"; permission["permissions"] = new JsonArray("command.secret");
    var read = new JsonObject { ["id"] = "receipt.read", ["description"] = "Read the exact original owner receipt", ["method"] = "GET", ["path"] = "/projects/{projectId}/receipts/{requestId}", ["context"] = "project", ["readOnly"] = true,
        ["parameters"] = new JsonArray(new JsonObject { ["name"] = "requestId", ["location"] = "path", ["required"] = true, ["schema"] = new JsonObject { ["type"] = "string" } }), ["responseSchema"] = new JsonObject { ["type"] = "object" }, ["permissions"] = new JsonArray() };
    return new() { ["contractVersion"] = "1.0", ["description"] = "Owned command fixture", ["operations"] = new JsonArray(command, legacy, permission, read) };
}
static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
static string Hash(string path) { using var file = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(file)); }
static async Task Reject<T>(Func<Task<JsonObject>> action) where T : Exception { try { await action(); } catch (T) { return; } throw new Exception("Expected " + typeof(T).Name); }
sealed class Projects(Guid project, Guid foreign, string directory) : IPluginProjectContext
{
    public Task<string> RepositoryAsync(Guid projectId, CancellationToken token) => projectId == project || projectId == foreign ? Task.FromResult(directory) : throw new KeyNotFoundException("Unknown owned project.");
    public Task DemandIdleAsync(Guid projectId, string path, CancellationToken token) => Task.CompletedTask;
}
sealed class Settings : IPluginProjectSettings
{
    private readonly ConcurrentDictionary<(Guid Project, string Plugin), bool> disabled = new();
    public Task<IReadOnlySet<string>> DisabledAsync(Guid projectId, CancellationToken token) => Task.FromResult<IReadOnlySet<string>>(disabled.Where(item => item.Key.Project == projectId && item.Value).Select(item => item.Key.Plugin).ToHashSet(StringComparer.Ordinal));
    public Task SetEnabledAsync(Guid projectId, string pluginId, bool enabled, CancellationToken token) { disabled[(projectId, pluginId)] = !enabled; return Task.CompletedTask; }
}
