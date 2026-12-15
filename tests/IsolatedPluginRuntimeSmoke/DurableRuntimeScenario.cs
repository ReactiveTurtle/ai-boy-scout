using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Plugins;
using TodoGraph.Plugins.Host;

internal static class DurableRuntimeScenario
{
    private const string Id = "isolated-proof";
    private static readonly Guid Project = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Operation = Guid.Parse("bbbbbbbb-1111-2222-3333-cccccccccccc");

    internal static async Task RunRetirementFenceAsync(string binaryRoot)
    {
        const string replacement = "replacement-proof", direct = "direct-proof", transitive = "transitive-proof", neighbor = "legacy-proof";
        string[] all = [Id, replacement, direct, transitive, neighbor];
        var root = Path.Combine(Path.GetFullPath(binaryRoot), "retirement-startup-" + Guid.NewGuid().ToString("N"));
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2)); var token = deadline.Token;
        const string logVariable = "TODOGRAPH_FIXTURE_CONSTRUCTOR_LOG";
        var oldLog = Environment.GetEnvironmentVariable(logVariable);

        string Create(string name)
        {
            var fixture = Fixture(root, name, binaryRoot);
            foreach (var (id, dependencies) in new (string, string[])[] { (replacement, []), (direct, [replacement]), (transitive, [direct]) })
            {
                var folder = Path.Combine(fixture, "plugins", id);
                Package(Path.Combine(binaryRoot, id), folder, id, "1.0.0");
                var file = Path.Combine(folder, "plugin.json");
                var manifest = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
                manifest["dependencies"] = JsonSerializer.SerializeToNode(dependencies);
                File.WriteAllText(file, manifest.ToJsonString());
            }
            return fixture;
        }

        static string RetirementStore(string fixture) => PluginUpdateStartupFence.StoreFor(Path.Combine(fixture, "plugins")) + ".retirements";
        static void Pair(string fixture) => Directory.CreateDirectory(Path.Combine(RetirementStore(fixture), "pairs", Id, replacement, Operation.ToString("N")));

        async Task Verify(string name, Action<string> writeEvidence, string[] blocked, string[] addressed,
            Func<string, WebApplication, HttpClient, Task>? afterStartup = null)
        {
            var fixture = Create(name);
            writeEvidence(fixture);
            var log = Path.Combine(fixture, "constructor.log"); File.WriteAllText(log, "");
            Environment.SetEnvironmentVariable(logVariable, log);
            await using var app = Build(fixture);
            await app.StartAsync(token); using var http = Client(app);
            try
            {
                var health = await http.GetFromJsonAsync<JsonElement>("/api/health", token);
                Check(health.GetProperty("process").GetInt32() == Environment.ProcessId, name + ": wrong host");
                var runtime = app.Services.GetRequiredService<IsolatedPluginRuntime>();
                var catalog = await http.GetFromJsonAsync<JsonElement>("/api/plugins", token);
                var errors = catalog.GetProperty("errors").EnumerateArray().ToArray();
                var actualAddressed = errors.Where(item => item.TryGetProperty("code", out var code) && code.GetString() == "PluginRetirementUnresolved")
                    .Select(item => item.GetProperty("id").GetString()).Order(StringComparer.Ordinal);
                Check(actualAddressed.SequenceEqual(addressed.Order(StringComparer.Ordinal)), name + ": wrong retirement diagnostics");
                var running = all.Except(blocked).ToArray();
                foreach (var id in running)
                    Check(runtime.Read(id)?.State == "Running" && (await Read(http, id, token)).DllVersion == "1.0.0.0", name + ": not callable: " + id);
                foreach (var id in blocked)
                {
                    using var response = await http.GetAsync($"/api/plugins/{id}/projects/{Project}/version", token);
                    Check(runtime.Read(id) is null && response.StatusCode == HttpStatusCode.NotFound && errors.Any(e => e.GetProperty("id").GetString() == id),
                        name + ": expected refusal before runtime and routing: " + id);
                }
                if (afterStartup is not null) await afterStartup(fixture, app, http);
                Check(File.ReadAllLines(log).Order(StringComparer.Ordinal).SequenceEqual(running.Select(id => id + "|1.0.0.0").Order(StringComparer.Ordinal)),
                    name + ": unexpected DLL constructor execution; inspect " + log);
                Console.WriteLine($"PASS {name}: callable [{string.Join(", ", running)}]; no constructor/slot/route [{string.Join(", ", blocked)}]");
            }
            finally { await app.StopAsync(token); }
        }

        try
        {
            await Verify("no-evidence", _ => { }, [], []);
            await Verify("unresolved-pair", Pair, [Id, replacement, direct, transitive], [Id, replacement]);
            await Verify("malformed-owner-claim", fixture =>
            {
                var owner = Directory.CreateDirectory(Path.Combine(RetirementStore(fixture), "claims", Id)).FullName;
                File.WriteAllText(Path.Combine(owner, Operation.ToString("N") + ".json"), "not JSON");
            }, [Id], [Id]);
            await Verify("unattributed-root-entry", fixture =>
            {
                Directory.CreateDirectory(Path.Combine(RetirementStore(fixture), "not-a-namespace"));
                var evidence = PluginRetirementEvidence.Read(Path.Combine(fixture, "plugins"));
                Check(evidence.Observations.Count == 0 && evidence.Diagnostics.Single().KnownIds.Count == 0,
                    "Expected a diagnostic without a plugin ID");
            }, [], []);
            await Verify("ordinary-update-uuid", _ => { }, [], [], async (fixture, app, http) =>
            {
                var transaction = Prepare(fixture);
                var catalog = app.Services.GetRequiredService<PluginCatalog>();
                var runtime = app.Services.GetRequiredService<IsolatedPluginRuntime>();
                var before = await Read(http, Id, token);
                var manifest = runtime.Manifest(Id)!;
                var updateFence = PluginUpdateStartupFence.Read(Path.Combine(fixture, "plugins")).Single();
                Check(updateFence.Verified && updateFence.Id == Id && updateFence.OperationId == Operation, "Expected a verified ordinary update fence with the exact UUID");
                catalog.DemandIsolatedMaintenance(manifest, transaction.Installed, Operation);
                Pair(fixture);
                try
                {
                    await runtime.ReloadTransactionAsync(transaction, TimeSpan.FromSeconds(10), token);
                    throw new Exception("Exact ordinary update UUID bypassed retirement evidence");
                }
                catch (InvalidOperationException error) when (error.Message == PluginRetirementStartupFence.Message) { }
                var after = await Read(http, Id, token);
                Check(Open(fixture).Journal.Phase == PluginUpdatePhase.Prepared && after == (before with { ScopeId = after.ScopeId }),
                    "Blocked update published or disturbed the original generation");
                Console.WriteLine($"PASS exact ordinary UUID {Operation:N} refused by retirement guard; journal remained Prepared");
            });
            File.WriteAllText(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new { passed = true, isolated = true,
                cases = new[] { "no-evidence", "unresolved-pair", "malformed-owner-claim", "unattributed-root-entry", "ordinary-update-uuid" } }));
            Console.WriteLine("PASS retirement startup fixtures: " + root);
        }
        finally { Environment.SetEnvironmentVariable(logVariable, oldLog); }
    }

    internal static async Task RunAsync(string binaryRoot)
    {
        var root = Path.Combine(Path.GetFullPath(binaryRoot), "durable-runtime"); Directory.CreateDirectory(root);
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(3)); var token = deadline.Token;
        var cases = new List<string>();
        try
        {
            var success = Fixture(root, "success", binaryRoot);
            await using (var app = Build(success))
            {
                await app.StartAsync(token); using var http = Client(app);
                var core = await http.GetStringAsync("/api/health", token); var old = await Read(http, Id, token); var neighbor = await Read(http, "legacy-proof", token);
                var transaction = Prepare(success);
                await File.WriteAllTextAsync(Path.Combine(transaction.Installed, "user-state.txt"), "last old worker write after Prepare", token);
                Environment.SetEnvironmentVariable("TODOGRAPH_FIXTURE_UPDATE_JOURNAL", transaction.JournalPath);
                var runtime = app.Services.GetRequiredService<IsolatedPluginRuntime>();
                var result = await runtime.ReloadTransactionAsync(transaction, TimeSpan.FromSeconds(15), token);
                Environment.SetEnvironmentVariable("TODOGRAPH_FIXTURE_UPDATE_JOURNAL", null);
                var fresh = await Read(http, Id, token);
                Check(result.State == "Running" && result.RetiredGenerations == 1 && fresh.DllVersion == "1.1.0.0" && fresh.SingletonId != old.SingletonId, "Durable reload did not change actual DLL/generation");
                Check(transaction.Journal.Phase == PluginUpdatePhase.Completed &&
                    File.ReadAllText(Path.Combine(transaction.Installed, "user-state.txt")) == "last old worker write after Prepare", "Terminal phase or final old data missing");
                Check(await http.GetStringAsync("/api/health", token) == core && (await Read(http, "legacy-proof", token)).SingletonId == neighbor.SingletonId, "Durable reload restarted core/neighbor");
                await app.StopAsync(token);
            }
            await AssertStarted(success, "1.1.0.0", token); cases.Add("real transactional reload/constructor intent/latest data/collection/neighbor unchanged; Completed restart");

            foreach (var phase in new[] { "Preparing", "Prepared", "Ready", "PreviousMoved", "Published", "ExecutionPossible", "corrupt", "missing" })
            {
                var fixture = Fixture(root, phase, binaryRoot); var transaction = Prepare(fixture);
                if (phase is "Ready" or "PreviousMoved" or "Published" or "ExecutionPossible") transaction.CaptureQuiescedData();
                if (phase is "PreviousMoved" or "Published" or "ExecutionPossible") transaction.MovePrevious();
                if (phase is "Published" or "ExecutionPossible") transaction.Publish();
                if (phase == "ExecutionPossible") transaction.MarkExecutionPossible();
                var originalJournal = File.ReadAllText(transaction.JournalPath);
                if (phase == "Preparing")
                {
                    var preparing = JsonNode.Parse(originalJournal)!; preparing["phase"] = "Preparing";
                    await File.WriteAllTextAsync(transaction.JournalPath, preparing.ToJsonString(), token);
                }
                if (phase == "corrupt") await File.WriteAllTextAsync(transaction.JournalPath, "{corrupt fixture journal", token);
                if (phase == "missing") File.Move(transaction.JournalPath, transaction.JournalPath + ".retained");
                await AssertFenced(fixture, token);
                if (phase == "ExecutionPossible")
                {
                    Refuses(transaction.RestoreBeforeExecution, "external data"); await AssertFenced(fixture, token);
                }
                else
                {
                    if (phase is "corrupt" or "missing") await File.WriteAllTextAsync(transaction.JournalPath, originalJournal, token);
                    var reopened = Open(fixture);
                    if (phase is "Preparing" or "Prepared" or "corrupt" or "missing") reopened.AbandonBeforePublication(); else reopened.RestoreBeforeExecution();
                    await AssertStarted(fixture, "1.0.0.0", token);
                }
                cases.Add("startup fence " + phase + ", unaffected neighbor and explicit recovery only");
            }

            var bypass = Fixture(root, "bypass", binaryRoot);
            await using (var app = Build(bypass))
            {
                await app.StartAsync(token); using var http = Client(app); var before = await Read(http, Id, token);
                var transaction = Prepare(bypass); var runtime = app.Services.GetRequiredService<IsolatedPluginRuntime>(); var published = false;
                var foreignStore = PluginPackageTransaction.Prepare(Path.Combine(bypass, "plugins"), Path.Combine(bypass, "another-store"), Guid.NewGuid(), Id, "1.0.0", Path.Combine(bypass, "previous"), Path.Combine(bypass, "next"));
                await RefusesAsync(() => runtime.ReloadTransactionAsync(foreignStore, TimeSpan.FromSeconds(10), token), "этому host/catalog/store");
                await RefusesAsync(() => runtime.ReloadAsync(Id, "1.0.0", _ => { published = true; return Task.CompletedTask; }, TimeSpan.FromSeconds(10), token), "транзакция");
                Check(!published && (await Read(http, Id, token)).SingletonId == before.SingletonId, "Pending transaction was bypassed by old callback seam");
                File.WriteAllText(Path.Combine(transaction.Next, "RuntimeFixture.dll"), "Owned tampered staged DLL, never execute");
                await RefusesAsync(() => runtime.ReloadTransactionAsync(transaction, TimeSpan.FromSeconds(10), token), "fingerprint changed");
                Check((await Read(http, Id, token)).SingletonId == before.SingletonId, "Failed transaction preflight stopped the old generation");
                transaction.AbandonBeforePublication(); await app.StopAsync(token);
            }
            cases.Add("legacy callback cannot bypass pending transaction");

            var interrupted = Fixture(root, "killed-constructor", binaryRoot);
            var start = new ProcessStartInfo("dotnet") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var argument in new[] { typeof(DurableRuntimeScenario).Assembly.Location, "--transaction-child", interrupted }) start.ArgumentList.Add(argument);
            using (var child = Process.Start(start)!)
            {
                var output = child.StandardOutput.ReadToEndAsync(token); var errors = child.StandardError.ReadToEndAsync(token);
                try
                {
                    var until = DateTime.UtcNow.AddSeconds(30);
                    while (!File.Exists(Path.Combine(interrupted, "constructor-gate.entered")))
                    {
                        if (child.HasExited) throw new Exception("Fixture child exited: " + await output + await errors);
                        if (DateTime.UtcNow > until) throw new Exception("New constructor did not reach its guarded execution-intent gate");
                        await Task.Delay(20, token);
                    }
                    Check(Open(interrupted).Journal.Phase == PluginUpdatePhase.ExecutionPossible, "New constructor started without persisted intent");
                }
                finally { if (!child.HasExited) child.Kill(entireProcessTree: true); await child.WaitForExitAsync(token); }
            }
            await AssertFenced(interrupted, token); Refuses(Open(interrupted).RestoreBeforeExecution, "external data");
            cases.Add("real host process killed inside new constructor; next startup does not execute affected DLL");
            await File.WriteAllTextAsync(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new { passed = true, cases,
                scope = "Real owned PluginCatalog/DLL/HTTP processes. No external IPC, host admission/CLI or installed fixture." }, new JsonSerializerOptions { WriteIndented = true }), token);
            Console.WriteLine("PASS durable runtime/startup fence: " + cases.Count + " scenarios. " + root);
        }
        finally
        {
            foreach (var name in new[] { "TODOGRAPH_FIXTURE_UPDATE_JOURNAL", "TODOGRAPH_FIXTURE_CONSTRUCTOR_LOG", "TODOGRAPH_FIXTURE_CONSTRUCTOR_GATE" }) Environment.SetEnvironmentVariable(name, null);
        }
    }

    internal static async Task RunInterruptedChildAsync(string fixture)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2)); var token = deadline.Token;
        await using var app = Build(fixture); await app.StartAsync(token); var transaction = Prepare(fixture);
        Environment.SetEnvironmentVariable("TODOGRAPH_FIXTURE_UPDATE_JOURNAL", transaction.JournalPath);
        Environment.SetEnvironmentVariable("TODOGRAPH_FIXTURE_CONSTRUCTOR_GATE", Path.Combine(fixture, "constructor-gate"));
        await app.Services.GetRequiredService<IsolatedPluginRuntime>().ReloadTransactionAsync(transaction, TimeSpan.FromSeconds(60), token);
        throw new Exception("Fixture constructor gate unexpectedly returned");
    }

    private static async Task AssertFenced(string fixture, CancellationToken token)
    {
        var log = Path.Combine(fixture, "constructor.log"); await File.WriteAllTextAsync(log, "", token);
        Environment.SetEnvironmentVariable("TODOGRAPH_FIXTURE_CONSTRUCTOR_LOG", log);
        await using var app = Build(fixture); await app.StartAsync(token); using var http = Client(app);
        var catalog = await http.GetFromJsonAsync<JsonElement>("/api/plugins", token);
        Check(!catalog.GetProperty("plugins").EnumerateArray().Any(item => item.GetProperty("id").GetString() == Id) &&
            catalog.GetProperty("errors").EnumerateArray().Any(item => item.GetProperty("id").GetString() == Id && item.TryGetProperty("code", out var code) && code.GetString() == "PluginUpdateRecoveryRequired"), "Pending/corrupt operation did not produce an addressed startup fence");
        Check(!File.ReadAllText(log).Contains(Id + "|") && app.Services.GetRequiredService<IsolatedPluginRuntime>().Read(Id) is null, "Fenced DLL constructor or private runtime executed");
        Check((await Read(http, "legacy-proof", token)).DllVersion == "1.0.0.0", "Recovery fence blocked an unrelated package");
        Check((await http.GetAsync($"/api/plugins/{Id}/projects/{Project}/version", token)).StatusCode == HttpStatusCode.NotFound, "Fenced API was mapped");
        await app.StopAsync(token); Environment.SetEnvironmentVariable("TODOGRAPH_FIXTURE_CONSTRUCTOR_LOG", null);
    }

    private static async Task AssertStarted(string fixture, string dllVersion, CancellationToken token)
    {
        await using var app = Build(fixture); await app.StartAsync(token); using var http = Client(app);
        Check((await Read(http, Id, token)).DllVersion == dllVersion, "Terminal/recovered operation did not allow the expected DLL");
        await app.StopAsync(token);
    }
    private static WebApplication Build(string fixture)
    {
        var builder = WebApplication.CreateSlimBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
        builder.Services.AddScoped<IPluginProjectContext>(_ => new Projects(Project, Path.Combine(fixture, "data")));
        builder.Services.AddSingleton<IPluginProjectSettings>(new Settings());
        using var logs = LoggerFactory.Create(options => options.ClearProviders());
        var catalog = PluginCatalog.Discover(builder.Services, Path.Combine(fixture, "plugins"), logs.CreateLogger("Plugins"));
        var core = Guid.NewGuid(); var app = builder.Build(); catalog.Map(app); app.MapGet("/api/health", () => Results.Json(new { core, process = Environment.ProcessId })); return app;
    }
    private static PluginPackageTransaction Prepare(string fixture) => PluginPackageTransaction.Prepare(Path.Combine(fixture, "plugins"), PluginUpdateStartupFence.StoreFor(Path.Combine(fixture, "plugins")), Operation, Id, "1.0.0", Path.Combine(fixture, "previous"), Path.Combine(fixture, "next"));
    private static PluginPackageTransaction Open(string fixture) => PluginPackageTransaction.Open(Path.Combine(fixture, "plugins"), PluginUpdateStartupFence.StoreFor(Path.Combine(fixture, "plugins")), Id, Operation);
    private static HttpClient Client(WebApplication app) => new() { BaseAddress = new(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(15) };
    private static async Task<VersionView> Read(HttpClient http, string id, CancellationToken token) => await http.GetFromJsonAsync<VersionView>($"/api/plugins/{id}/projects/{Project}/version", token) ?? throw new Exception("Empty plugin response");
    internal static string Fixture(string root, string name, string binaryRoot)
    {
        var fixture = Path.Combine(root, name); Directory.CreateDirectory(Path.Combine(fixture, "data")); File.WriteAllText(Path.Combine(fixture, "data/intent.txt"), "durable-intent");
        Package(Path.Combine(binaryRoot, "v1"), Path.Combine(fixture, "previous"), Id, "1.0.0");
        Package(Path.Combine(binaryRoot, "v2"), Path.Combine(fixture, "next"), Id, "1.1.0");
        var installed = Path.Combine(fixture, "plugins", Id); Directory.CreateDirectory(installed);
        foreach (var file in Directory.EnumerateFiles(Path.Combine(fixture, "previous"))) File.Copy(file, Path.Combine(installed, Path.GetFileName(file)));
        File.WriteAllText(Path.Combine(installed, PluginInstallation.FileName), JsonSerializer.Serialize(new PluginInstallation(Project, "Owned durable fixture"), new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        File.WriteAllText(Path.Combine(installed, "user-state.txt"), "initial durable data");
        Package(Path.Combine(binaryRoot, "legacy"), Path.Combine(fixture, "plugins/legacy-proof"), "legacy-proof", "1.0.0"); // Historical neighbor ID, now private too.
        return fixture;
    }
    internal static void Package(string binary, string destination, string id, string version)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(binary).Where(file => Path.GetFileName(file) is not ("plugin.json" or PluginInstallation.FileName or "disabled")))
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)));
        File.WriteAllText(Path.Combine(destination, "plugin.json"), JsonSerializer.Serialize(new { id, name = "Durable runtime " + id, version, apiVersion = 1, assembly = "RuntimeFixture.dll", runtimeMode = "isolated-v1", contributions = Array.Empty<object>() }));
    }
    private static void Refuses(Action action, string message)
    {
        try { action(); } catch (InvalidOperationException error) { Check(error.Message.Contains(message, StringComparison.OrdinalIgnoreCase), error.Message); return; }
        throw new Exception("Expected refusal: " + message);
    }
    private static async Task RefusesAsync(Func<Task> action, string message)
    {
        try { await action(); } catch (Exception error) when (error is InvalidOperationException or IOException or InvalidDataException)
        { Check(error.Message.Contains(message, StringComparison.OrdinalIgnoreCase), error.Message); return; }
        throw new Exception("Expected refusal: " + message);
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
