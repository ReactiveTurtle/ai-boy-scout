using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Plugins;
using TodoGraph.Plugins.Host;

internal static class AssignmentGuardScenario
{
    private const string Id = "guard-proof";
    private static readonly Guid Project = Guid.Parse("11111111-1111-1111-1111-111111111111");
    internal static async Task RunAsync(string binaries)
    {
        var root = Path.GetFullPath(Path.Combine(binaries, "guards-" + Guid.NewGuid().ToString("N")));
        Directory.CreateDirectory(root);
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3)); var token = deadline.Token;
        var cases = new List<string>();
        foreach (var mode in new[] { "missing", "undeclared", "duplicate", "keyed", "singleton", "wrong-id", "empty-contract" })
        {
            var fixture = Fixture(root, mode, binaries, mode == "missing" ? "v1" : mode == "undeclared" ? "guard-v1" : "guard-" + mode,
                mode == "undeclared" ? [] : [IsolatedExports.AssignmentGuard]);
            await using var app = Build(fixture, new Settings()); await app.StartAsync(token);
            var state = app.Services.GetRequiredService<IsolatedPluginRuntime>().Read(Id);
            Check(state?.State == "Failed", "Invalid private guard accepted: " + mode + " " + state);
            Check(Directory.GetFiles(Path.Combine(fixture, "data"), "*.worker.started").Length == 0, "Worker ran before guard registration/metadata validation: " + mode);
            if (mode != "undeclared")
            {
                await using var scope = app.Services.CreateAsyncScope();
                var proxy = scope.ServiceProvider.GetServices<IPluginAssignmentGuard>().Single();
                var error = await Failure(() => proxy.ValidateAsync(Project, Request(), true, token));
                Check(error is InvalidOperationException, "Failed package guard did not fail closed");
            }
            await app.StopAsync(token); cases.Add("private registration refused: " + mode);
        }
        foreach (var (label, mode, exports) in new (string, string, string[]?)[]
        {
            ("unknown", "isolated-v1", ["unsupported-capability"]),
            ("duplicate", "isolated-v1", ["assignment-guard", "assignment-guard"]),
            ("null", "isolated-v1", null), ("startup", "startup", ["assignment-guard"])
        })
        {
            var fixture = Fixture(root, "manifest-" + label, binaries, "guard-v1", exports, mode);
            var log = Path.Combine(fixture, "constructors.log"); Environment.SetEnvironmentVariable("TODOGRAPH_FIXTURE_CONSTRUCTOR_LOG", log);
            try
            {
                await using var app = Build(fixture, new Settings()); await app.StartAsync(token);
                Check(app.Services.GetRequiredService<IsolatedPluginRuntime>().Read(Id) is null &&
                    !app.Services.GetServices<IPluginAssignmentGuard>().Any() && !File.Exists(log), "Invalid manifest ran package constructor or registered root export: " + label);
                await app.StopAsync(token);
            }
            finally { Environment.SetEnvironmentVariable("TODOGRAPH_FIXTURE_CONSTRUCTOR_LOG", null); }
            cases.Add("manifest refused before DLL: " + label);
        }

        var live = Fixture(root, "live", binaries, "guard-v1", [IsolatedExports.AssignmentGuard]);
        var data = Path.Combine(live, "data"); var settings = new Settings();
        await using (var app = Build(live, settings))
        {
            await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
            var runtime = app.Services.GetRequiredService<IsolatedPluginRuntime>();
            await using var scope = app.Services.CreateAsyncScope();
            var proxy = scope.ServiceProvider.GetServices<IPluginAssignmentGuard>().Single();
            Check(proxy.GetType().Assembly == typeof(PluginCatalog).Assembly && proxy.PluginId == Id && proxy.Contract == "Owned guard contract v1", "Root kept plugin-owned implementation or invalid metadata");
            var retainedTasks = new List<Task>(); var retainedErrors = new List<Exception>();
            async Task Call(string instruction, bool fail = false, bool before = true)
            {
                var request = Request(instruction); var task = proxy.ValidateAsync(Project, request, before, token); retainedTasks.Add(task);
                if (fail) retainedErrors.Add(await Failure(() => task)); else await task;
                Check(request.Context.Count == 0, "Plugin mutated caller-retained context");
                var entered = await File.ReadAllTextAsync(Path.Combine(data, "guard." + request.RequestId + ".entered"), token);
                Check(entered.EndsWith("|" + before, StringComparison.Ordinal) && File.Exists(Path.Combine(data, "guard." + request.RequestId + ".disposed")), "Private scope/boolean dispatch did not complete");
            }
            await Call("ok"); await Call("ok", before: false);
            await Call("throw", fail: true); await Call("cancel", fail: true); await Call("dispose-failure", fail: true);
            Check(retainedErrors.All(error => error.GetType().Assembly == typeof(Exception).Assembly && error.InnerException is null &&
                !error.ToString().Contains("IsolatedRuntimeFixture", StringComparison.Ordinal)), "Plugin exception/type/stack escaped to root");
            var scopeIds = Directory.GetFiles(data, "guard.*.entered").Select(file => File.ReadAllText(file).Split('|')[0]).ToArray();
            Check(scopeIds.Distinct().Count() == scopeIds.Length, "Private guard scope was reused");

            async Task Denied(Guid project, ApprovedPluginAssignment request)
            {
                retainedErrors.Add(await Failure(() => proxy.ValidateAsync(project, request, true, token)));
                Check(!File.Exists(Path.Combine(data, "guard." + request.RequestId + ".entered")), "Host guard denial executed plugin code");
            }
            await Denied(Guid.NewGuid(), Request()); await Denied(Project, Request() with { PluginId = "foreign-plugin" });
            await settings.SetEnabledAsync(Project, Id, false, token); await Denied(Project, Request());
            await settings.SetEnabledAsync(Project, Id, true, token);
            await settings.SetEnabledAsync(Project, "dependency-proof", false, token); await Denied(Project, Request());
            await settings.SetEnabledAsync(Project, "dependency-proof", true, token);

            var heldRequest = Request("hold"); var held = proxy.ValidateAsync(Project, heldRequest, true, token); retainedTasks.Add(held);
            await WaitFile(Path.Combine(data, "guard." + heldRequest.RequestId + ".entered"), token);
            var published = false;
            var reload = runtime.ReloadAsync(Id, "1.0.0", _ => { published = true; return Task.CompletedTask; }, TimeSpan.FromMilliseconds(400), token);
            await Wait(() => runtime.Read(Id)?.State == "Draining", token);
            await Denied(Project, Request());
            Check(await Failure(() => reload) is OperationCanceledException && !published && runtime.Read(Id)?.State == "Running", "Held guard did not block unload/publication or restore Running on deadline");
            await File.WriteAllTextAsync(Path.Combine(data, "guard." + heldRequest.RequestId + ".release"), "release", token); await held;
            Check(File.Exists(Path.Combine(data, "guard." + heldRequest.RequestId + ".disposed")), "Lease returned before private scope disposal");
            var disposingRequest = Request("hold-dispose"); var disposing = proxy.ValidateAsync(Project, disposingRequest, true, token); retainedTasks.Add(disposing);
            await WaitFile(Path.Combine(data, "guard." + disposingRequest.RequestId + ".disposing"), token);
            Check(await Failure(() => runtime.ReloadAsync(Id, "1.0.0", _ => { published = true; return Task.CompletedTask; }, TimeSpan.FromMilliseconds(150), token)) is OperationCanceledException &&
                !published && !disposing.IsCompleted, "Guard disposal escaped the generation lease");
            await File.WriteAllTextAsync(Path.Combine(data, "guard." + disposingRequest.RequestId + ".release"), "release", token); await disposing;
            cases.Add("root proxy/private scopes, success/failure/cancellation/dispose exceptions retained safely; ownership/disabled/dependency/misaddress checks; held call blocks drain and new work");

            var package = Path.Combine(live, "plugins", Id);
            var original = Path.Combine(live, "original"); Copy(package, original); File.Delete(Path.Combine(original, PluginInstallation.FileName));
            var incompatible = Path.Combine(live, "incompatible"); Copy(original, incompatible);
            WriteManifest(incompatible, "1.1.0", [], "isolated-v1");
            Check(await Failure(() => Task.Run(() => PluginPackageTransaction.Prepare(Path.Combine(live, "plugins"), PluginUpdateStartupFence.StoreFor(Path.Combine(live, "plugins")), Guid.NewGuid(), Id, "1.0.0", original, incompatible), token)) is InvalidDataException,
                "Transaction accepted a root export contract change");

            // A fresh host below isolates the retained-task collection measurement from fault cases above.
            await app.StopAsync(token);
            GC.KeepAlive(retainedTasks); GC.KeepAlive(retainedErrors); GC.KeepAlive(proxy);
        }

        var reloadFixture = Fixture(root, "collection", binaries, "guard-v1", [IsolatedExports.AssignmentGuard]);
        // This package has no dependants; its own dependency membership stays stable through updates.
        await using (var app = Build(reloadFixture, new Settings()))
        {
            await app.StartAsync(token); using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
            var runtime = app.Services.GetRequiredService<IsolatedPluginRuntime>();
            await using var scope = app.Services.CreateAsyncScope(); var proxy = scope.ServiceProvider.GetServices<IPluginAssignmentGuard>().Single();
            var tasks = new List<Task>(); var errors = new List<Exception>();
            var expected = "1.0.0";
            for (var round = 1; round <= 6; round++)
            {
                foreach (var action in new[] { "ok", "throw", "cancel", "dispose-failure" })
                {
                    var task = proxy.ValidateAsync(Project, Request(action), true, token); tasks.Add(task);
                    if (action == "ok") await task; else errors.Add(await Failure(() => task));
                }
                var version = "1." + round + ".0";
                var result = await runtime.ReloadAsync(Id, expected, _ =>
                {
                    var package = Path.Combine(reloadFixture, "plugins", Id); Copy(Path.Combine(binaries, "guard-v2"), package);
                    WriteManifest(package, version, [IsolatedExports.AssignmentGuard], "isolated-v1"); return Task.CompletedTask;
                }, TimeSpan.FromSeconds(12), token);
                var response = await http.GetFromJsonAsync<VersionView>($"/api/plugins/{Id}/projects/{Project}/version", token);
                Check(result.RetiredGenerations == round && response?.DllVersion == "1.1.0.0", "Guard calls retained old ALC or actual DLL was not replaced");
                expected = version;
            }
            await runtime.ReloadAsync(Id, expected, _ =>
            {
                var package = Path.Combine(reloadFixture, "plugins", Id); Copy(Path.Combine(binaries, "guard-changed-contract"), package);
                WriteManifest(package, "1.7.0", [IsolatedExports.AssignmentGuard], "isolated-v1"); return Task.CompletedTask;
            }, TimeSpan.FromSeconds(12), token);
            var stale = Request(); errors.Add(await Failure(() => proxy.ValidateAsync(Project, stale, true, token)));
            Check(proxy.Contract == "Owned guard contract v1" && !File.Exists(Path.Combine(reloadFixture, "data", "guard." + stale.RequestId + ".entered")),
                "Long-lived proxy silently moved old consent to a new contract");
            await using (var freshScope = app.Services.CreateAsyncScope())
            {
                var fresh = freshScope.ServiceProvider.GetServices<IPluginAssignmentGuard>().Single();
                Check(fresh.Contract == "Owned guard contract v2", "New root scope retained obsolete contract metadata");
                await fresh.ValidateAsync(Project, Request(), true, token);
            }
            await app.StopAsync(token);
            GC.KeepAlive(tasks); GC.KeepAlive(errors); GC.KeepAlive(proxy);
        }
        cases.Add("6 actual DLL reloads/collected generations with the same live root proxy, completed tasks and sanitized exceptions retained");
        cases.Add("additional changed-contract reload: old proxy preserves pinned metadata and rejects invocation, fresh root scope can validate new proposal");
        await File.WriteAllTextAsync(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new { passed = true, cases, retiredGenerations = 7, installed = false }, new JsonSerializerOptions { WriteIndented = true }), token);
        Console.WriteLine("PASS isolated assignment-guard exports: " + cases.Count + " cases, 7 collected generations. " + root);
    }

    private static ApprovedPluginAssignment Request(string instruction = "ok") => new(Guid.NewGuid(), Id, ".", null, "fixture/model", null, "Explicit fixture action", instruction, new JsonObject());
    private static string Fixture(string root, string name, string binaries, string binary, string[]? exports, string mode = "isolated-v1")
    {
        var fixture = Path.Combine(root, name); var package = Path.Combine(fixture, "plugins", Id);
        Copy(Path.Combine(binaries, binary), package); WriteManifest(package, "1.0.0", exports, mode);
        File.WriteAllText(Path.Combine(package, PluginInstallation.FileName), JsonSerializer.Serialize(new PluginInstallation(Project, "Owned fixture"), new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        var dependency = Path.Combine(fixture, "plugins/dependency-proof"); Directory.CreateDirectory(dependency);
        File.WriteAllText(Path.Combine(dependency, "plugin.json"), "{\"id\":\"dependency-proof\",\"name\":\"Dependency\",\"version\":\"1.0.0\",\"apiVersion\":1,\"contributions\":[]}");
        Directory.CreateDirectory(Path.Combine(fixture, "data")); File.WriteAllText(Path.Combine(fixture, "data/intent.txt"), "durable-intent"); return fixture;
    }
    private static void WriteManifest(string package, string version, string[]? exports, string mode) => File.WriteAllText(Path.Combine(package, "plugin.json"), JsonSerializer.Serialize(new
    { id = Id, name = "Owned guard fixture", version, apiVersion = 1, assembly = "RuntimeFixture.dll", contributions = Array.Empty<object>(), dependencies = new[] { "dependency-proof" }, runtimeMode = mode, exports }));
    private static WebApplication Build(string fixture, Settings settings)
    {
        var builder = WebApplication.CreateSlimBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
        builder.Services.AddScoped<IPluginProjectContext>(_ => new Projects(Project, Path.Combine(fixture, "data")));
        builder.Services.AddSingleton<IPluginProjectSettings>(settings);
        using var logs = LoggerFactory.Create(options => options.ClearProviders());
        var catalog = PluginCatalog.Discover(builder.Services, Path.Combine(fixture, "plugins"), logs.CreateLogger("Plugins"));
        var app = builder.Build(); catalog.Map(app); return app;
    }
    private static async Task<Exception> Failure(Func<Task> action)
    { try { await action(); } catch (Exception error) { return error; } throw new Exception("Expected refusal did not happen"); }
    private static async Task Wait(Func<bool> condition, CancellationToken token)
    { var until = DateTime.UtcNow.AddSeconds(10); while (!condition()) { if (DateTime.UtcNow > until) throw new Exception("Fixture condition timed out"); await Task.Delay(20, token); } }
    private static Task WaitFile(string path, CancellationToken token) => Wait(() => File.Exists(path), token);
    private static void Copy(string source, string target)
    { Directory.CreateDirectory(target); foreach (var file in Directory.GetFiles(source)) File.Copy(file, Path.Combine(target, Path.GetFileName(file)), true); }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
