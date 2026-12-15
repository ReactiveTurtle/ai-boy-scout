// Trusted generic harness. Plugin source executes ONLY inside the restricted offline Docker fixture.
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using ModuleContracts.Plugins;
using TodoGraph.Plugins.Host;
using TodoGraph.Api.Workshop;

using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
var token = deadline.Token;
var manifest = JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText("/checks/plugin.json"), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
var guardFixture = WorkshopAssignmentGuardFixture.Load("/checks");
if (manifest.RuntimeMode != "isolated-v1" || (manifest.Dependencies?.Count ?? 0) != 0 ||
    manifest.Exports.Count != 0 && !(guardFixture is not null && manifest.Exports.SequenceEqual(new[] { "assignment-guard" })))
    throw new InvalidOperationException("This fixture covers isolated consumers without dependencies and only the explicitly declared assignment-guard-v1 export profile; no blanket capability support.");
var integration = WorkshopPublicReadFixture.Load("/checks", manifest.Id, PluginPublicApiDeclaration.ValidateManifest, PluginPublicApiDeclaration.Bind);
using var declared = File.Exists("/checks/workshop.checks.json") ? JsonDocument.Parse(File.ReadAllText("/checks/workshop.checks.json")) : null;
var packages = "/tmp/workshop-plugins";
var package = Path.Combine(packages, manifest.Id); Directory.CreateDirectory(package);
foreach (var source in Directory.EnumerateFiles("/checks", "*", SearchOption.AllDirectories))
{
    var relative = Path.GetRelativePath("/checks", source);
    if (relative is "WorkshopSmoke.dll" or "WorkshopSmoke.runtimeconfig.json" or "WorkshopManifestPreflight.dll" or "WorkshopManifestPreflight.runtimeconfig.json" or "TodoGraph.Plugins.Host.dll" or "McMaster.NETCore.Plugins.dll") continue;
    var target = Path.Combine(package, relative); Directory.CreateDirectory(Path.GetDirectoryName(target)!); File.Copy(source, target);
}
if (guardFixture is not null)
{
    // Host fixture metadata, not author-owned installation/permission. All writes stay in scratch.
    File.WriteAllText(Path.Combine(package, ".todograph-installation.json"), "{\"projectId\":\"11111111-1111-1111-1111-111111111111\",\"projectName\":\"Owned guard fixture\"}");
    Directory.CreateDirectory("/tmp/workshop-project");
}
if (integration is not null)
{
    // The snapshot supplies JSON only; executable implementation is this fixed generic provider.
    var fixture = Path.Combine(packages, integration.ProviderId); Directory.CreateDirectory(fixture);
    File.Copy("/checks/WorkshopSmoke.dll", Path.Combine(fixture, "WorkshopSmoke.dll"));
    var provider = (JsonObject)integration.Provider.DeepClone(); provider["assembly"] = "WorkshopSmoke.dll";
    provider["contributions"] = new JsonArray(); provider["dependencies"] = new JsonArray(); provider["exports"] = new JsonArray();
    File.WriteAllText(Path.Combine(fixture, "plugin.json"), provider.ToJsonString());
}
var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [], ContentRootPath = "/tmp" });
builder.Logging.ClearProviders(); builder.WebHost.UseUrls("http://127.0.0.1:0");
builder.Services.AddSingleton<IPluginProjectContext, FixtureProjects>();
var settings = new FixtureSettings(); builder.Services.AddSingleton<IPluginProjectSettings>(settings);
using var logs = LoggerFactory.Create(options => options.AddConsole());
using var catalog = PluginCatalog.Discover(builder.Services, packages, logs.CreateLogger("Plugins"));
await using var app = builder.Build();
var reads = new List<int>();
app.Use(async (context, next) =>
{
    // A successful target handler with this one-use host ticket demonstrates guarded SDK dispatch.
    var admitted = context.Request.Headers.ContainsKey("X-TodoGraph-Public-Read");
    if (admitted && integration is not null)
    {
        var uri = context.Request.Path.ToString() + context.Request.QueryString.ToString();
        var index = integration.Calls.Select((call, index) => (call, index)).Where(item => uri == "/api/plugins/" + integration.ProviderId + item.call.RelativeUri).Select(item => item.index).DefaultIfEmpty(-1).Single();
        if (index >= 0) context.Response.OnStarting(() =>
        { if (context.Response.StatusCode == integration.Calls[index].StatusCode) lock (reads) reads.Add(index); return Task.CompletedTask; });
    }
    await next(context);
});
catalog.Map(app);
await app.StartAsync(token);
var runtime = app.Services.GetRequiredService<IsolatedPluginRuntime>();
if (runtime.Read(manifest.Id)?.State != "Running") throw new InvalidOperationException("Private plugin host failed to start: " + runtime.Read(manifest.Id)?.Message);
var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = new Uri(address), Timeout = TimeSpan.FromSeconds(5) };
await using var guardScope = app.Services.CreateAsyncScope();
var guardProxy = guardFixture is null ? null : guardScope.ServiceProvider.GetServices<IPluginAssignmentGuard>().Single();
var retainedGuardTasks = new List<Task>(); var retainedGuardErrors = new List<Exception>();
if (guardProxy is not null && (guardProxy.GetType().Assembly != typeof(PluginCatalog).Assembly || guardProxy.PluginId != manifest.Id || guardProxy.Contract != guardFixture!.Contract))
    throw new InvalidOperationException("assignment-guard-v1 requires the actual host-owned proxy and the exact declared contract.");
var checks = declared is not null && declared.RootElement.TryGetProperty("requests", out var requests) ? requests.EnumerateArray().Select(item => item.Clone()).ToArray() : [];
if (checks.Length > 20 || declared is not null && guardFixture is null && checks.Length == 0) throw new InvalidOperationException("Declare 1–20 HTTP assertions (guard-only profiles may omit requests).");
foreach (var check in checks)
{
    var path = check.GetProperty("path").GetString()!;
    if (!path.StartsWith("/api/plugins/" + manifest.Id + "/", StringComparison.Ordinal) || path.Contains("..") || path.Contains('\\') || path.Any(char.IsControl))
        throw new InvalidOperationException("Assertions must address this plugin's local routes only.");
}
async Task ExerciseGuard()
{
    if (guardFixture is null || guardProxy is null) return;
    foreach (var scenario in guardFixture.Cases)
    {
        var context = (JsonObject)scenario.Context.DeepClone(); var before = context.ToJsonString();
        var request = new ApprovedPluginAssignment(Guid.NewGuid(), manifest.Id, "/tmp/workshop-project", null, "fixture/model", null,
            "Synthetic assignment guard check; no session submission or real Git action.", "Validate the declared synthetic guard context only.", context);
        var task = guardProxy.ValidateAsync(WorkshopPublicReadFixture.Project, request, scenario.BeforeSubmission, token); retainedGuardTasks.Add(task);
        Exception? error = null;
        try { await task; } catch (Exception failure) when (failure is not OutOfMemoryException and not StackOverflowException) { error = failure; retainedGuardErrors.Add(failure); }
        var kind = error switch { null => null, UnauthorizedAccessException => "Unauthorized", ArgumentException => "Argument", KeyNotFoundException => "NotFound", InvalidOperationException => "Invalid", _ => "Unexpected" };
        if (scenario.Outcome == "Allowed" ? error is not null : error is null || kind != scenario.Error)
            throw new InvalidOperationException("assignment-guard-v1 unexpected outcome for phase=" + scenario.BeforeSubmission + ": expected " + scenario.Outcome + "/" + scenario.Error + ", observed " + kind + ". " + error?.Message);
        if (context.ToJsonString() != before) throw new InvalidOperationException("Guard changed the caller-retained context.");
        if (error is not null && (error.GetType().Assembly != typeof(Exception).Assembly || error.InnerException is not null))
            throw new InvalidOperationException("Guard leaked a private exception/type to the host.");
        if (scenario.Outcome != "Allowed") continue;
        async Task Denied(Guid project, ApprovedPluginAssignment input, Type expected)
        {
            var denied = guardProxy.ValidateAsync(project, input, scenario.BeforeSubmission, token); retainedGuardTasks.Add(denied);
            try { await denied; } catch (Exception failure) when (failure.GetType() == expected) { retainedGuardErrors.Add(failure); return; }
            throw new InvalidOperationException("assignment-guard-v1 host ownership/disabled/misaddress denial failed.");
        }
        settings.DisabledId = manifest.Id;
        try { await Denied(WorkshopPublicReadFixture.Project, request, typeof(UnauthorizedAccessException)); }
        finally { settings.DisabledId = null; }
        await Denied(Guid.Parse("22222222-2222-2222-2222-222222222222"), request, typeof(UnauthorizedAccessException));
        await Denied(WorkshopPublicReadFixture.Project, request with { PluginId = "foreign-guard-fixture" }, typeof(InvalidOperationException));
    }
}
async Task Exercise()
{
    await ExerciseGuard();
    var sentinels = integration?.Calls.Select(_ => "contract-fixture-" + Guid.NewGuid().ToString("N")).ToArray() ?? [];
    if (integration is not null) await File.WriteAllTextAsync("/tmp/workshop-public-read-sentinels.json", JsonSerializer.Serialize(sentinels), token);
    lock (reads) reads.Clear();
    var observed = new HashSet<int>();
    foreach (var check in checks)
    {
        var path = check.GetProperty("path").GetString()!;
        using var response = await http.GetAsync(path, HttpCompletionOption.ResponseHeadersRead, token);
        if ((int)response.StatusCode != check.GetProperty("status").GetInt32()) throw new InvalidOperationException("Unexpected HTTP status for " + path + ": " + response.StatusCode);
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        using var body = new MemoryStream(); var buffer = new byte[4096]; int count;
        while ((count = await stream.ReadAsync(buffer, token)) > 0)
        { if (body.Length + count > 65536) throw new InvalidOperationException("Response exceeds 64 KiB."); body.Write(buffer, 0, count); }
        var text = System.Text.Encoding.UTF8.GetString(body.ToArray());
        for (var index = 0; index < sentinels.Length; index++) if (text.Contains(sentinels[index], StringComparison.Ordinal)) observed.Add(index);
        if (check.TryGetProperty("contains", out var contains) && !text.Contains(contains.GetString()!, StringComparison.Ordinal))
            throw new InvalidOperationException("Missing expected response content for " + path);
    }
    if (integration is not null)
    {
        int[] actual; lock (reads) actual = reads.ToArray();
        if (observed.Count != integration.Calls.Count || integration.Calls.Where((call, index) => actual.Count(item => item == index) != call.Count).Any())
            throw new InvalidOperationException("Public-read integration needs actual guarded SDK dispatch with every declared argument/count and fresh sentinel results in consumer HTTP responses; static/fake results do not prove integration.");
    }
}
if (integration is not null)
{
    var api = app.Services.GetRequiredService<IPluginPublicApi>();
    foreach (var call in integration.Calls)
    {
        var discovery = await api.CatalogAsync(call.ProjectId, token);
        if (!discovery["plugins"]!.AsArray().Any(item => item!["id"]!.GetValue<string>() == integration.ProviderId)) throw new InvalidOperationException("Data-declared provider is not discoverable through the actual runtime catalogue.");
        var description = await api.DescribeAsync(integration.ProviderId, call.ProjectId, token);
        if (!description["api"]!["operations"]!.AsArray().Any(item => item!["id"]!.GetValue<string>() == call.OperationId)) throw new InvalidOperationException("Missing data-declared operation descriptor.");
        async Task Refused(Func<Task> action)
        { try { await action(); } catch (Exception error) when (error is UnauthorizedAccessException or ArgumentException or InvalidOperationException or KeyNotFoundException) { return; } throw new InvalidOperationException("A negative public-read guard accepted an invalid call."); }
        if (call.ProjectId is not null)
        {
            settings.DisabledId = integration.ProviderId;
            await Refused(() => api.ReadAsync(integration.ProviderId, call.OperationId, call.ContractVersion, call.ProjectId, call.Arguments, token));
            if (!(await api.DescribeAsync(manifest.Id, call.ProjectId, token))["available"]!.GetValue<bool>()) throw new InvalidOperationException("Optional source disabled its consumer.");
            settings.DisabledId = null;
            await Refused(() => api.ReadAsync(integration.ProviderId, call.OperationId, call.ContractVersion, Guid.NewGuid(), call.Arguments, token));
        }
        await Refused(() => api.ReadAsync(integration.ProviderId, call.OperationId, call.ContractVersion + ".999", call.ProjectId, call.Arguments, token));
        var injected = (JsonObject)call.Arguments.DeepClone(); injected["$undeclaredTransport"] = "forbidden";
        await Refused(() => api.ReadAsync(integration.ProviderId, call.OperationId, call.ContractVersion, call.ProjectId, injected, token));
    }
}
await Exercise();
var original = Version.Parse(manifest.Version); var expected = manifest.Version;
var node = JsonNode.Parse(File.ReadAllText(Path.Combine(package, "plugin.json")))!.AsObject();
for (var round = 1; round <= 6; round++)
{
    var next = new Version(original.Major, original.Minor, Math.Max(0, original.Build) + round).ToString();
    var state = await runtime.ReloadAsync(manifest.Id, expected, _ =>
    { node["version"] = next; File.WriteAllText(Path.Combine(package, "plugin.json"), node.ToJsonString()); return Task.CompletedTask; }, TimeSpan.FromSeconds(5), token);
    if (state.State != "Running" || state.RetiredGenerations != round) throw new InvalidOperationException("Private generation was not collected; no lifecycle PASS.");
    expected = next; await Exercise();
}
await app.StopAsync(token);
Console.WriteLine("PASS actual PluginCatalog isolated-v1: private DI/routes/workers, declared HTTP assertions=" + checks.Length + ", collected generations=6. Public-read contract fixture assertions=" + (integration?.Calls.Count ?? 0) + ". assignment-guard-v1 guard assertions=" + (guardFixture?.Cases.Count ?? 0) + ". Declared synthetic profiles only, NOT real provider/business E2E, uncovered dependency/export, native process/session or installation proof.");
GC.KeepAlive(guardProxy); GC.KeepAlive(retainedGuardTasks); GC.KeepAlive(retainedGuardErrors);
if (integration is not null) Console.WriteLine(JsonSerializer.Serialize(new { profile = WorkshopPublicReadFixture.Profile, providerId = integration.ProviderId,
    calls = integration.Calls.Select(call => new { call.OperationId, call.ContractVersion, call.ProjectId, call.Arguments, call.Count, call.StatusCode }), evidence = "contract-fixture-only" }));

internal sealed class FixtureProjects : IPluginProjectContext
{
    public Task<string> RepositoryAsync(Guid id, CancellationToken token)
    { token.ThrowIfCancellationRequested(); if (id != WorkshopPublicReadFixture.Project) throw new KeyNotFoundException("Only the explicit owned fixture project is available."); Directory.CreateDirectory("/tmp/workshop-project"); return Task.FromResult("/tmp/workshop-project"); }
    public async Task DemandIdleAsync(Guid projectId, string directory, CancellationToken token)
    { if (directory != await RepositoryAsync(projectId, token)) throw new UnauthorizedAccessException("Outside owned fixture project."); }
}
internal sealed class FixtureSettings : IPluginProjectSettings
{
    public string? DisabledId { get; set; }
    public Task<IReadOnlySet<string>> DisabledAsync(Guid projectId, CancellationToken token) => Task.FromResult<IReadOnlySet<string>>(DisabledId is { } id ? new HashSet<string> { id } : new HashSet<string>());
    public Task SetEnabledAsync(Guid projectId, string pluginId, bool enabled, CancellationToken token) => throw new NotSupportedException("Fixture settings are read-only.");
}

// One trusted implementation, driven exclusively by validated package JSON. Never loaded on the host.
public sealed class SyntheticPublicReadJsonPlugin : ITodoGraphPlugin
{
    public void ConfigureServices(IServiceCollection services) { }
    public void MapEndpoints(Microsoft.AspNetCore.Routing.IEndpointRouteBuilder endpoints)
    {
        var consumerId = JsonNode.Parse(File.ReadAllText("/checks/plugin.json"))!["id"]!.GetValue<string>();
        var fixture = WorkshopPublicReadFixture.Load("/checks", consumerId, PluginPublicApiDeclaration.ValidateManifest, PluginPublicApiDeclaration.Bind)!;
        foreach (var operation in fixture.Provider["api"]!["operations"]!.AsArray())
        {
            var operationId = operation!["id"]!.GetValue<string>();
            var path = operation["path"]!.GetValue<string>().Replace("{projectId}", "{projectId:guid}", StringComparison.Ordinal);
            endpoints.MapGet(path, async (HttpContext context) =>
            {
                var relative = context.Request.Path.ToString() + context.Request.QueryString.ToString();
                var index = fixture.Calls.Select((call, index) => (call, index)).Where(item => item.call.OperationId == operationId && item.call.RelativeUri == relative).Select(item => item.index).DefaultIfEmpty(-1).Single();
                if (index < 0) return Results.Json(new JsonObject { ["error"] = "Request does not match a declared JSON fixture expectation." }, statusCode: 400);
                var sentinels = JsonNode.Parse(await File.ReadAllTextAsync("/tmp/workshop-public-read-sentinels.json", context.RequestAborted))!.AsArray();
                var body = WorkshopPublicReadFixture.Substitute(fixture.Calls[index].Response, sentinels[index]!.GetValue<string>());
                return Results.Json(body, statusCode: fixture.Calls[index].StatusCode);
            });
        }
    }
}
