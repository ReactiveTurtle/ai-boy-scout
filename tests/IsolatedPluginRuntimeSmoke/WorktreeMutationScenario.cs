using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Plugins;
using TodoGraph.Plugins.Host;

internal static class WorktreeMutationScenario
{
    private const string Id = "mutation-owner";
    private static readonly Guid Project = Guid.Parse("11111111-1111-1111-1111-111111111111");
    internal static async Task RunAsync(string binaries)
    {
        var root = Path.Combine(Path.GetFullPath(binaries), "proof-" + Guid.NewGuid().ToString("N"));
        using var budget = new CancellationTokenSource(TimeSpan.FromMinutes(3)); var token = budget.Token;
        foreach (var mode in new[] { "missing", "undeclared", "singleton", "keyed", "duplicate", "wrong-id", "wrong-contract" })
        {
            var fixture = Fixture(root, mode, binaries, mode == "undeclared" ? "valid" : mode, mode != "undeclared");
            await using var denied = Build(fixture, new Settings()); await denied.StartAsync(token);
            Check(denied.Services.GetRequiredService<IsolatedPluginRuntime>().Read(Id)?.State == "Failed", "Invalid guard accepted: " + mode);
            Check(Directory.GetFiles(Path.Combine(fixture, "data"), "*.worker.started").Length == 0, "Worker ran before guard validation");
            await denied.StopAsync(token);
        }
        var live = Fixture(root, "live", binaries, "valid", true); var data = Path.Combine(live, "data"); var settings = new Settings();
        await using var app = Build(live, settings); await app.StartAsync(token);
        var runtime = app.Services.GetRequiredService<IsolatedPluginRuntime>();
        Check(!app.Services.GetServices<IPluginWorktreeMutationGuard>().Any(), "Private guard exposed in root DI/import");
        var tasks = new List<Task>(); var errors = new List<Exception>();
        var cleanupGates = new List<TaskCompletionSource>();
        WorktreeMutationContext Request(string mode = "normal")
        {
            var request = new WorktreeMutationContext(Project, Guid.NewGuid(), data, data);
            File.WriteAllText(Marker(request, ".mode"), mode); return request;
        }
        async Task Invoke(WorktreeMutationContext request, string owner = Id, CancellationToken? ct = null)
        {
            var task = runtime.ExecuteWorktreeMutationAsync(owner, request, async _ =>
            {
                Check(Held(request), "Callback entered without owner guard");
                await File.WriteAllTextAsync(Marker(request, ".effect"), "one own fixture marker");
            }, ct ?? token); tasks.Add(task); await task;
        }
        async Task Denied(WorktreeMutationContext request, string owner = Id)
        {
            errors.Add(await Failure(() => Invoke(request, owner))); Check(!File.Exists(Marker(request, ".effect")), "Denied callback executed");
        }
        try
        {
            var normal = Request(); await Invoke(normal);
            Check(!Held(normal) && File.Exists(Marker(normal, ".scope-disposed")), "Scope returned before guard cleanup");
            await Denied(Request(), "missing-owner");
            await Denied(Request() with { ProjectId = Guid.NewGuid() });
            await Denied(Request() with { Repository = Path.Combine(data, "wrong-root") });
            await Denied(Request("throw-enter")); await Denied(Request("null"));
            await settings.SetEnabledAsync(Project, Id, false, token); await Denied(Request());
            await settings.SetEnabledAsync(Project, Id, true, token);
            await settings.SetEnabledAsync(Project, "dependency-proof", false, token); await Denied(Request());
            await settings.SetEnabledAsync(Project, "dependency-proof", true, token);

            var changing = Request("hold-enter"); var changingTask = Invoke(changing); tasks.Add(changingTask);
            await Wait(() => File.Exists(Marker(changing, ".entered")), token);
            await settings.SetEnabledAsync(Project, Id, false, token);
            File.WriteAllText(Marker(changing, ".release"), "release own enter");
            errors.Add(await Failure(() => changingTask));
            Check(!File.Exists(Marker(changing, ".effect")) && !Held(changing), "Disable during acquisition reached callback or leaked guard");
            await settings.SetEnabledAsync(Project, Id, true, token);

            using var cancel = new CancellationTokenSource();
            var held = Request(); var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            cleanupGates.Add(release);
            var operation = runtime.ExecuteWorktreeMutationAsync(Id, held, async _ => { entered.SetResult(); await release.Task; }, cancel.Token); tasks.Add(operation);
            await entered.Task.WaitAsync(token); cancel.Cancel();
            Check(Held(held) && !operation.IsCompleted, "Cancellation released guard before callback ended");
            var published = false;
            errors.Add(await Failure(() => runtime.ReloadAsync(Id, "1.0.0", _ => { published = true; return Task.CompletedTask; }, TimeSpan.FromMilliseconds(150), token)));
            Check(!published && Held(held) && runtime.Read(Id)?.State == "Running", "Held callback allowed unload");
            release.SetResult(); await operation;
            Check(!Held(held), "Guard leaked after callback completion");

            var disposing = Request("hold-dispose"); var disposingTask = Invoke(disposing); tasks.Add(disposingTask);
            await Wait(() => File.Exists(Marker(disposing, ".lease-disposing")), token);
            errors.Add(await Failure(() => runtime.ReloadAsync(Id, "1.0.0", _ => { published = true; return Task.CompletedTask; }, TimeSpan.FromMilliseconds(150), token)));
            Check(Held(disposing) && !disposingTask.IsCompleted && !published, "Async cleanup escaped owner generation");
            File.WriteAllText(Marker(disposing, ".release"), "release own disposal"); await disposingTask;

            var active = Enumerable.Range(0, 4).Select(_ => Request()).ToArray();
            var gates = active.Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
            var releases = active.Select(_ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).ToArray();
            cleanupGates.AddRange(releases);
            var pending = active.Select((request, index) => runtime.ExecuteWorktreeMutationAsync(Id, request,
                async _ => { gates[index].SetResult(); await releases[index].Task; }, token)).ToArray(); tasks.AddRange(pending);
            await Task.WhenAll(gates.Select(gate => gate.Task)).WaitAsync(token);
            var overflow = Request(); await Denied(overflow);
            Check(!File.Exists(Marker(overflow, ".entered")), "Bound overflow entered plugin code");
            foreach (var gate in releases) gate.SetResult(); await Task.WhenAll(pending);

            using var http = new HttpClient { BaseAddress = new(app.Urls.Single()) };
            var version = "1.0.0";
            for (var round = 1; round <= 6; round++)
            {
                foreach (var mode in new[] { "normal", "throw-enter", "dispose-failure", "scope-failure" })
                {
                    var request = Request(mode);
                    if (mode == "normal") await Invoke(request); else errors.Add(await Failure(() => Invoke(request)));
                }
                var failing = Request();
                var task = runtime.ExecuteWorktreeMutationAsync(Id, failing, _ => throw new InvalidOperationException("Owned host callback error"), token); tasks.Add(task);
                errors.Add(await Failure(() => task)); Check(!Held(failing), "Callback exception leaked native guard");
                var next = "1." + round + ".0";
                var result = await runtime.ReloadAsync(Id, version, _ =>
                {
                    var package = Path.Combine(live, "plugins", Id); Copy(Path.Combine(binaries, "v2"), package); Manifest(package, next, true); return Task.CompletedTask;
                }, TimeSpan.FromSeconds(15), token);
                Check(result.RetiredGenerations == round, "Retained tasks/errors kept private guard generation alive");
                var actual = await http.GetFromJsonAsync<JsonElement>($"/api/plugins/{Id}/projects/{Project}/version", token);
                Check(actual.GetProperty("dllVersion").GetString() == "1.1.0.0", "Actual private DLL was not replaced"); version = next;
            }
            Check(errors.All(error => error.GetType().Assembly == typeof(Exception).Assembly && error.InnerException is null &&
                !error.ToString().Contains("IsolatedRuntimeFixture", StringComparison.Ordinal)), "Private exception escaped after generation release");

            var shutdown = Request(); var shutdownEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var shutdownRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            cleanupGates.Add(shutdownRelease);
            var duringStop = runtime.ExecuteWorktreeMutationAsync(Id, shutdown, async _ => { shutdownEntered.SetResult(); await shutdownRelease.Task; }, token); tasks.Add(duringStop);
            await shutdownEntered.Task.WaitAsync(token); var stop = app.StopAsync(token);
            await Wait(() => runtime.Read(Id)?.State == "Stopping", token);
            Check(!stop.IsCompleted && Held(shutdown), "Shutdown released/Stopped owner resources before callback end");
            shutdownRelease.SetResult(); await duringStop; await stop;
            Check(!Held(shutdown), "Shutdown leaked guard after callback cleanup");
            GC.KeepAlive(tasks); GC.KeepAlive(errors);
            await File.WriteAllTextAsync(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new
            {
                passed = true, actualIsolatedPrivateDll = true, hostOnlyNotPluginImport = true, heldCallbackAndDisposal = true,
                cancellationDoesNotReleaseEarly = true, maximumActive = 4, waitingCapacity = 0, repeatAvailabilityChecks = true,
                retainedTasksAndSanitizedErrors = true, collectedOwnerGenerations = 6, shutdownWaitsWithoutStop = true,
                durableBindingImplemented = false, removalIntegrated = false, canonicalKitLinked = false, installed = false
            }), token);
            Console.WriteLine("PASS host-owned mutation guard lifecycle/limits/6collections: " + root);
        }
        finally
        {
            foreach (var gate in cleanupGates) gate.TrySetResult();
            foreach (var entered in Directory.GetFiles(data, "*.entered")) File.WriteAllText(entered.Replace(".entered", ".release"), "own cleanup");
        }
    }
    private static string Fixture(string root, string name, string binaries, string binary, bool declared)
    {
        var fixture = Path.Combine(root, name); var package = Path.Combine(fixture, "plugins", Id);
        Copy(Path.Combine(binaries, binary), package); Manifest(package, "1.0.0", declared);
        File.WriteAllText(Path.Combine(package, PluginInstallation.FileName), JsonSerializer.Serialize(new PluginInstallation(Project, "Own fixture"), new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        var dependency = Path.Combine(fixture, "plugins", "dependency-proof"); Directory.CreateDirectory(dependency);
        File.WriteAllText(Path.Combine(dependency, "plugin.json"), """{"id":"dependency-proof","name":"Own dependency","version":"1.0.0","apiVersion":1,"contributions":[]}""");
        Directory.CreateDirectory(Path.Combine(fixture, "data")); File.WriteAllText(Path.Combine(fixture, "data", "intent.txt"), "own durable fixture"); return fixture;
    }
    private static void Manifest(string package, string version, bool declared) => File.WriteAllText(Path.Combine(package, "plugin.json"), JsonSerializer.Serialize(new
    { id = Id, name = "Own mutation owner", version, apiVersion = 1, assembly = "RuntimeFixture.dll", runtimeMode = "isolated-v1", dependencies = new[] { "dependency-proof" }, exports = declared ? new[] { IsolatedExports.WorktreeMutationGuard } : [], contributions = Array.Empty<object>() }));
    private static WebApplication Build(string fixture, Settings settings)
    {
        var builder = WebApplication.CreateSlimBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
        builder.Services.AddScoped<IPluginProjectContext>(_ => new Projects(Project, Path.Combine(fixture, "data"))); builder.Services.AddSingleton<IPluginProjectSettings>(settings);
        using var logs = LoggerFactory.Create(options => options.ClearProviders());
        var catalog = PluginCatalog.Discover(builder.Services, Path.Combine(fixture, "plugins"), logs.CreateLogger("Plugins")); var app = builder.Build(); catalog.Map(app); return app;
    }
    private static string Marker(WorktreeMutationContext request, string suffix) => Path.Combine(request.Directory, request.RequestId.ToString("N") + suffix);
    private static bool Held(WorktreeMutationContext request)
    {
        try { using var file = new FileStream(Marker(request, ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); return false; }
        catch (IOException) { return true; }
    }
    private static async Task<Exception> Failure(Func<Task> action)
    { try { await action(); } catch (Exception error) { return error; } throw new Exception("Expected failure"); }
    private static async Task Wait(Func<bool> condition, CancellationToken token)
    { using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(15)); while (!condition()) await Task.Delay(20, timeout.Token); }
    private static void Copy(string from, string to)
    { Directory.CreateDirectory(to); foreach (var file in Directory.GetFiles(from)) File.Copy(file, Path.Combine(to, Path.GetFileName(file)), true); }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
