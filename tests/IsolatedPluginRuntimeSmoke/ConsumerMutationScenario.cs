using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModuleContracts.Applications;
using ModuleContracts.Plugins;
using TodoGraph.Plugins.Host;

internal static class ConsumerMutationScenario
{
    private const string Consumer = "mutation-consumer", Owner = "mutation-owner";
    private static readonly Guid Project = Guid.Parse("11111111-1111-1111-1111-111111111111");
    internal static async Task RunAsync(string binaries)
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromMinutes(4)); var token = budget.Token;
        var root = Path.Combine(Path.GetFullPath(binaries), "proof-" + Guid.NewGuid().ToString("N"));
        var data = Path.Combine(root, "data"); Directory.CreateDirectory(data); File.WriteAllText(Path.Combine(data, "intent.txt"), "own fixture");
        Install(Owner, "1.0.0", "owner-1.0.0"); Install(Consumer, "1.0.0", "consumer-1.0.0");
        using var policy = new Policy(data); var settings = new Settings();
        WebApplication Build(bool admission)
        {
            var builder = WebApplication.CreateSlimBuilder(); builder.WebHost.UseUrls("http://127.0.0.1:0"); builder.Logging.ClearProviders();
            builder.Services.AddScoped<IPluginProjectContext>(_ => new Projects(Project, data)); builder.Services.AddSingleton<IPluginProjectSettings>(settings);
            if (admission) builder.Services.AddSingleton<IWorktreeMutationAdmission>(policy);
            using var logs = LoggerFactory.Create(options => options.ClearProviders());
            var catalog = PluginCatalog.Discover(builder.Services, Path.Combine(root, "plugins"), logs.CreateLogger("Plugins"));
            var app = builder.Build(); catalog.Map(app); return app;
        }
        WorktreeMutationContext Request(string mode = "normal", string guard = "normal")
        {
            var request = new WorktreeMutationContext(Project, Guid.NewGuid(), data, data);
            File.WriteAllText(Marker(request, ".consumer-mode"), mode); File.WriteAllText(Marker(request, ".mode"), guard); return request;
        }
        async Task<string> Call(WebApplication app, WorktreeMutationContext request)
        {
            using var http = new HttpClient { BaseAddress = new(app.Urls.Single()), Timeout = TimeSpan.FromSeconds(45) };
            using var response = await http.PostAsync($"/api/plugins/{Consumer}/projects/{request.ProjectId}/mutation/{request.RequestId}", null, token);
            return await response.Content.ReadAsStringAsync(token);
        }
        await using (var missing = Build(false))
        {
            await missing.StartAsync(token); var request = Request();
            Check((await Call(missing, request)).Contains("Host policy mutation не подключена", StringComparison.Ordinal) && !Exists(request, ".effect"), "Missing host policy reached private callback");
            await missing.StopAsync(token);
        }
        await using var app = Build(true); await app.StartAsync(token);
        var runtime = app.Services.GetRequiredService<IsolatedPluginRuntime>();
        Check(runtime.Read(Consumer)?.State == "Running" && runtime.Read(Owner)?.State == "Running", "Private consumer/owner did not start");
        var retained = new List<Task>(); var errors = new List<Exception>();
        async Task Worker(WorktreeMutationContext request)
        {
            File.WriteAllText(Path.Combine(data, "worker-next"), request.RequestId.ToString());
            await Wait(() => Exists(request, ".worker-result"), token);
        }
        async Task Denied(WorktreeMutationContext request)
        {
            var result = await Call(app, request); Check(result != "ok" && !Exists(request, ".effect"), "Denied private callback executed: " + result);
        }
        async Task ReloadRefused(string id)
        {
            var published = false;
            errors.Add(await Failure(() => runtime.ReloadAsync(id, runtime.Read(id)!.Version, _ => { published = true; return Task.CompletedTask; }, TimeSpan.FromMilliseconds(150), token)));
            Check(!published && runtime.Read(id)?.State == "Running", "Held mutation allowed publication or failed to restore admission");
        }
        try
        {
            var normal = Request(); Check(await Call(app, normal) == "ok" && !Held(normal), "Private API import failed");
            Check(Exists(normal, ".scope-disposed") && Exists(normal, ".policy-disposed"), "Import returned before cleanup");
            var worker = Request(); await Worker(worker); Check(File.ReadAllText(Marker(worker, ".worker-result")) == "ok", "Private worker import failed");

            policy.Required = null; var beforePin = Request(); Check(await Call(app, beforePin) == "ok" && Exists(beforePin, ".entered"), "Selected guarded owner was skipped before durable pin"); policy.Required = IPluginWorktreeMutationGuard.ContractId;
            policy.Selected = "missing-owner"; await Denied(Request()); policy.Selected = Owner;
            policy.Required = "unknown"; await Denied(Request()); policy.Required = IPluginWorktreeMutationGuard.ContractId;
            policy.Refuse = true; await Denied(Request()); policy.Refuse = false;
            policy.ChangeContext = true; await Denied(Request()); policy.ChangeContext = false;
            await settings.SetEnabledAsync(Project, Owner, false, token); await Denied(Request()); await settings.SetEnabledAsync(Project, Owner, true, token);
            await settings.SetEnabledAsync(Project, "dependency-proof", false, token); await Denied(Request()); await settings.SetEnabledAsync(Project, "dependency-proof", true, token);
            await Denied(Request("normal", "throw-enter"));

            foreach (var target in new[] { Consumer, Owner })
            {
                var changing = Request("normal", "hold-enter"); var pending = Call(app, changing); retained.Add(pending);
                await Wait(() => Exists(changing, ".entered"), token); await settings.SetEnabledAsync(Project, target, false, token);
                File.WriteAllText(Marker(changing, ".release"), "own gate");
                Check(await pending != "ok" && !Exists(changing, ".effect") && !Held(changing), "Disable after await reached callback: " + target);
                await settings.SetEnabledAsync(Project, target, true, token);
            }
            var stalePolicy = Request("normal", "hold-enter"); var staleTask = Call(app, stalePolicy); retained.Add(staleTask);
            await Wait(() => Exists(stalePolicy, ".entered"), token); policy.RefuseRevalidation = true;
            File.WriteAllText(Marker(stalePolicy, ".release"), "own gate");
            Check(await staleTask != "ok" && !Exists(stalePolicy, ".effect"), "Policy was not revalidated after guard acquisition"); policy.RefuseRevalidation = false;

            var held = Request("hold"); var holding = Call(app, held); retained.Add(holding);
            await Wait(() => Exists(held, ".effect"), token); Check(Held(held), "API callback has no native fixture fence");
            await ReloadRefused(Consumer); await ReloadRefused(Owner);
            File.WriteAllText(Marker(held, ".callback-release"), "own release"); Check(await holding == "ok", "Held callback failed");

            var cleaning = Request("normal", "hold-dispose"); var cleaningTask = Call(app, cleaning); retained.Add(cleaningTask);
            await Wait(() => Exists(cleaning, ".lease-disposing"), token); await ReloadRefused(Consumer); await ReloadRefused(Owner);
            Check(Held(cleaning) && !cleaningTask.IsCompleted, "Private guard cleanup released early");
            File.WriteAllText(Marker(cleaning, ".release"), "own cleanup"); Check(await cleaningTask == "ok", "Cleanup failed");

            var policyCleaning = Request(); policy.HoldCleanup = policyCleaning.RequestId;
            var policyTask = Call(app, policyCleaning); retained.Add(policyTask);
            await Wait(() => Exists(policyCleaning, ".policy-disposing"), token); await ReloadRefused(Consumer); await ReloadRefused(Owner);
            File.WriteAllText(Marker(policyCleaning, ".policy-release"), "own policy cleanup"); Check(await policyTask == "ok", "Policy cleanup failed"); policy.HoldCleanup = Guid.Empty;

            var active = Enumerable.Range(0, 4).Select(_ => Request("hold")).ToArray();
            var workerTask = Worker(active[0]); retained.Add(workerTask);
            await Wait(() => Exists(active[0], ".effect"), token);
            var apiTasks = active.Skip(1).Select(request => Call(app, request)).ToArray(); retained.AddRange(apiTasks);
            await Wait(() => active.All(request => Exists(request, ".effect")), token);
            var overflow = Request(); await Denied(overflow);
            Check(!Exists(overflow, ".policy-entered") && !Exists(overflow, ".entered") && policy.Maximum == 4, "API/worker budget was not shared before admission");
            foreach (var request in active) File.WriteAllText(Marker(request, ".callback-release"), "own bounded release");
            await workerTask; Check((await Task.WhenAll(apiTasks)).All(value => value == "ok"), "Mixed callback failed");

            using (var cancellation = new CancellationTokenSource())
            {
                // Real caller-bound proxy with the current generation; callback intentionally delays cleanup.
                await using var scope = new IsolatedHostScope(app.Services.GetRequiredService<IServiceScopeFactory>());
                var import = new IsolatedWorktreeMutations(scope, Consumer, Generation(runtime, Consumer));
                var request = Request(); var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var operation = import.ExecuteAsync(request, async ct => { entered.SetResult(); try { await Task.Delay(Timeout.Infinite, ct); } finally { await release.Task; } }, cancellation.Token); retained.Add(operation);
                await entered.Task.WaitAsync(token); cancellation.Cancel();
                Check(!operation.IsCompleted && Held(request), "Caller cancellation released protection before finally");
                try { await ReloadRefused(Consumer); await ReloadRefused(Owner); } finally { release.TrySetResult(); }
                errors.Add(await Failure(() => operation)); Check(!Held(request), "Cancelled operation leaked fence");
            }

            var version = "1.0.0";
            var oldIdentity = Generation(runtime, Consumer);
            for (var round = 1; round <= 6; round++)
            {
                foreach (var mode in new[] { "normal", "throw", "dispose-failure", "scope-failure" })
                {
                    var request = Request(mode == "throw" ? "throw" : "normal", mode is "dispose-failure" or "scope-failure" ? mode : "normal");
                    var task = Call(app, request); retained.Add(task); var result = await task;
                    Check((mode == "normal") == (result == "ok") && !result.Contains("IsolatedRuntimeFixture", StringComparison.Ordinal), "Private error escaped: " + result);
                    Check(!Held(request), "Failure leaked guard");
                }
                var requestFromWorker = Request(); await Worker(requestFromWorker);
                var next = "1." + round + ".0";
                foreach (var id in new[] { Consumer, Owner })
                {
                    var status = await runtime.ReloadAsync(id, version, _ => { Install(id, next, (id == Consumer ? "consumer" : "owner") + "-1.1.0"); return Task.CompletedTask; }, TimeSpan.FromSeconds(15), token);
                    Check(status.RetiredGenerations == round, "Private caller/owner generation retained: " + id);
                }
                version = next;
            }
            await using (var oldScope = new IsolatedHostScope(app.Services.GetRequiredService<IServiceScopeFactory>()))
            {
                var oldImport = new IsolatedWorktreeMutations(oldScope, Consumer, oldIdentity); var effect = false;
                errors.Add(await Failure(() => oldImport.ExecuteAsync(Request(), _ => { effect = true; return Task.CompletedTask; }, token)));
                Check(!effect, "Old import silently entered replacement generation");
            }

            var shutdown = Request("hold-finally"); var shutdownWorker = Worker(shutdown); retained.Add(shutdownWorker);
            await Wait(() => Exists(shutdown, ".effect"), token);
            var stop = app.StopAsync(token);
            await Wait(() => Exists(shutdown, ".callback-cleanup"), token);
            Check(Held(shutdown) && !stop.IsCompleted && File.ReadAllText(Marker(shutdown, ".callback-cleanup")) == "workerTokenCancelled=False", "Shutdown did not signal mutation before worker/slot drain");
            await using (var stoppedScope = new IsolatedHostScope(app.Services.GetRequiredService<IServiceScopeFactory>()))
            {
                var stoppedImport = new IsolatedWorktreeMutations(stoppedScope, Consumer, Generation(runtime, Consumer)); var effect = false;
                errors.Add(await Failure(() => stoppedImport.ExecuteAsync(Request(), _ => { effect = true; return Task.CompletedTask; }, token)));
                Check(!effect, "Shutdown admitted new mutation");
            }
            File.WriteAllText(Marker(shutdown, ".callback-release"), "own shutdown cleanup"); await shutdownWorker; await stop;
            Check(!Held(shutdown) && policy.Active == 0, "Shutdown leaked protected operation");
            Check(errors.All(error => error.GetType().Assembly == typeof(Exception).Assembly && error.InnerException is null), "Private error/type retained by caller");
            GC.KeepAlive(retained); GC.KeepAlive(errors);
            await File.WriteAllTextAsync(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new
            {
                passed = true, actualPrivateDllApiAndWorker = true, callerGenerationBound = true, missingPolicyRefused = true,
                selectedGuardBeforeFirstPin = true, revalidatedAfterAcquisition = true, consumerAndOwnerHeldThroughCleanup = true,
                maximumActive = policy.Maximum, waitingCapacity = 0, callerCancellationWaitsFinally = true,
                consumerCollections = 6, ownerCollections = 6, shutdownCancellationBeforeDrain = true, applicationStop = false,
                actualBindingGitPolicy = false, removalIntegrated = false, installed = false
            }), token);
            Console.WriteLine("PASS caller-generation mutation/private worker/cleanup/12collections/shutdown: " + root);
        }
        finally
        {
            foreach (var mode in Directory.GetFiles(data, "*.consumer-mode"))
            {
                var path = mode[..^".consumer-mode".Length];
                File.WriteAllText(path + ".callback-release", "own final cleanup"); File.WriteAllText(path + ".release", "own final cleanup"); File.WriteAllText(path + ".policy-release", "own final cleanup");
            }
        }
        void Install(string id, string version, string source)
        {
            var package = Path.Combine(root, "plugins", id); Directory.CreateDirectory(package);
            foreach (var file in Directory.GetFiles(Path.Combine(binaries, source))) File.Copy(file, Path.Combine(package, Path.GetFileName(file)), true);
            File.WriteAllText(Path.Combine(package, "plugin.json"), JsonSerializer.Serialize(new { id, name = "Own consumer mutation fixture", version, apiVersion = 1, assembly = "RuntimeFixture.dll", runtimeMode = "isolated-v1", dependencies = new[] { "dependency-proof" }, exports = id == Owner ? new[] { IPluginWorktreeMutationGuard.ContractId } : [], contributions = Array.Empty<object>() }));
            File.WriteAllText(Path.Combine(package, PluginInstallation.FileName), JsonSerializer.Serialize(new PluginInstallation(Project, "Own fixture"), new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            var dependency = Path.Combine(root, "plugins", "dependency-proof"); Directory.CreateDirectory(dependency);
            File.WriteAllText(Path.Combine(dependency, "plugin.json"), """{"id":"dependency-proof","name":"Own dependency","version":"1.0.0","apiVersion":1,"contributions":[]}""");
        }
    }
    // Test-only host identity inspection, no private assembly/instance is retained or modified.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static Guid Generation(IsolatedPluginRuntime runtime, string id)
    {
        var slots = (ConcurrentDictionary<string, IsolatedPluginSlot>)typeof(IsolatedPluginRuntime).GetField("slots", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(runtime)!;
        var generation = (IsolatedPluginGeneration)typeof(IsolatedPluginSlot).GetField("generation", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(slots[id])!;
        return generation.Id;
    }
    private static string Marker(WorktreeMutationContext request, string suffix) => Path.Combine(request.Directory, request.RequestId.ToString("N") + suffix);
    private static bool Exists(WorktreeMutationContext request, string suffix) => File.Exists(Marker(request, suffix));
    private static bool Held(WorktreeMutationContext request) { try { using var file = new FileStream(Marker(request, ".lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); return false; } catch (IOException) { return true; } }
    private static async Task<Exception> Failure(Func<Task> action) { try { await action(); } catch (Exception error) { return error; } throw new Exception("Expected refusal"); }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static async Task Wait(Func<bool> ready, CancellationToken token) { using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(15)); while (!ready()) await Task.Delay(20, timeout.Token); }

    private sealed class Policy(string root) : IWorktreeMutationAdmission, IDisposable
    {
        internal string? Selected { get; set; } = Owner;
        internal string? Required { get; set; } = IPluginWorktreeMutationGuard.ContractId;
        internal bool Refuse { get; set; }
        internal bool ChangeContext { get; set; }
        internal bool RefuseRevalidation { get; set; }
        internal Guid HoldCleanup { get; set; }
        internal int Active, Maximum;
        public async Task<IWorktreeMutationAdmissionScope> EnterAsync(string consumerId, WorktreeMutationContext expected, CancellationToken token)
        {
            Check(consumerId == Consumer && expected.ProjectId == Project && expected.Repository == root, "Host policy saw unbound consumer/context");
            if (Refuse) throw new InvalidOperationException("Own policy refusal before effect");
            await File.WriteAllTextAsync(Marker(expected, ".policy-entered"), "own policy", token);
            var active = Interlocked.Increment(ref Active);
            int seen; do { seen = Maximum; if (seen >= active) break; } while (Interlocked.CompareExchange(ref Maximum, active, seen) != seen);
            return new Scope(this, ChangeContext ? expected with { RequestId = Guid.NewGuid() } : expected, expected, Selected, Required);
        }
        private sealed class Scope(Policy policy, WorktreeMutationContext context, WorktreeMutationContext original, string? selected, string? required) : IWorktreeMutationAdmissionScope
        {
            public WorktreeMutationContext Context => context;
            public string? SelectedOwnerId => selected;
            public string? RequiredGuardContract => required;
            public Task RevalidateAsync(CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                if (policy.RefuseRevalidation || policy.Selected != selected || policy.Required != required) throw new InvalidOperationException("Own policy changed after await");
                return Task.CompletedTask;
            }
            public async ValueTask DisposeAsync()
            {
                try
                {
                    if (policy.HoldCleanup == original.RequestId)
                    {
                        File.WriteAllText(Marker(original, ".policy-disposing"), "own cleanup");
                        while (!Exists(original, ".policy-release")) await Task.Delay(20);
                    }
                    File.WriteAllText(Marker(original, ".policy-disposed"), "own cleanup complete");
                }
                finally { Interlocked.Decrement(ref policy.Active); }
            }
        }
        public void Dispose() => Check(Active == 0, "Own policy disposed with live scopes");
    }
}
