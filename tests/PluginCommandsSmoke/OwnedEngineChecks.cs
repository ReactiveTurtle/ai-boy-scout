using ApplicationLaunch.Runtime;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Applications;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Plugins;
using TodoGraph.Plugins.Host;

internal static class OwnedEngineChecks
{
    private const string Owner = "owned-launch-proof";
    private static readonly Guid Project = Guid.Parse("11111111-1111-1111-1111-111111111111");
    internal static async Task RunAsync()
    {
        Check(typeof(TodoGraph.PluginSupport.PluginGit).Assembly.GetType("ApplicationLaunch.Runtime.ApplicationLaunchEngine") is null,
            "Nested runtime source leaked into PluginSupport assembly.");
        var own = new PluginManifest(Owner, "Owned fixture", "1.0.0", 1, "fixture.dll", [])
            { RuntimeMode = "isolated-v1", Exports = ["application-launch-engine", "application-launch-provider"] };
        var registrations = new[] { ServiceDescriptor.Singleton<IApplicationLaunchEngine, NoEngine>(), ServiceDescriptor.Singleton<IApplicationLaunchProvider, NoProvider>() };
        IsolatedExports.Validate(own); IsolatedExports.ValidateRegistrations(own, registrations);
        var engine = own with { Id = "another-engine-proof", Exports = ["application-launch-engine"] };
        var provider = own with { Exports = ["application-launch-provider"], Dependencies = [engine.Id] };
        var enabled = new ProjectPluginCatalog(Project, [Row(Owner), Row(engine.Id)]);
        Check(ApplicationLaunchCapabilityContracts.Allows(own, own, enabled), "Self-owned engine capability refused.");
        Check(ApplicationLaunchCapabilityContracts.Allows(provider, engine, enabled), "Arbitrary declared engine dependency refused.");
        Check(!ApplicationLaunchCapabilityContracts.Allows(provider with { Dependencies = [] }, engine, enabled), "Undeclared peer engine admitted.");
        Check(!ApplicationLaunchCapabilityContracts.Allows(provider, engine with { Exports = [] }, enabled), "Plain dependency mistaken for engine.");
        Check(!ApplicationLaunchCapabilityContracts.Allows(provider, engine, enabled with { Plugins = [Row(Owner)] }), "Missing engine admitted.");
        Check(!ApplicationLaunchCapabilityContracts.Allows(provider, engine, enabled with { Plugins = [Row(Owner), Row(engine.Id) with { Enabled = false }] }), "Disabled engine admitted.");
        Check(!ApplicationLaunchCapabilityContracts.Allows(own, own, enabled with { Plugins = [Row(Owner) with { Enabled = false }] }), "Disabled owner bypassed.");
        if (!OperatingSystem.IsWindows()) { Console.WriteLine("PASS generic self/dependency engine capability guards. Windows admission check SKIPPED on this OS; no native proof."); return; }

        var identity = new DelayedIdentity(); var settings = new Settings();
        var services = new ServiceCollection();
        services.AddSingleton<IPluginProjectScope>(new Ownership()); services.AddSingleton<IPluginProjectSettings>(settings);
        services.AddSingleton<IPluginProjectContext>(new Projects()); services.AddSingleton<IGitWorktreeIdentityReader>(identity);
        await using var container = services.BuildServiceProvider();
        using var runtime = new ApplicationLaunchEngine(Owner, container.GetRequiredService<IServiceScopeFactory>(), TimeProvider.System);
        var request = new ApplicationProcessRequest(Project, Guid.NewGuid(), @"C:\owned-fixture\worktree", ".", "fixture.ps1", []);
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var tasks = new List<Task<IManagedApplicationProcess>> { runtime.StartAsync(request, cancel.Token) };
        await identity.Entered.Task.WaitAsync(cancel.Token);
        for (var index = 0; index < 32; index++) tasks.Add(runtime.StartAsync(request with { OwnerId = Guid.NewGuid() }, cancel.Token));
        var overflow = await Failure(() => runtime.StartAsync(request, cancel.Token));
        Check(overflow is InvalidOperationException && overflow.Message.Contains("Очередь"), "Owner-wide bounded start admission did not reject overflow.");
        Check(identity.Reads == 1, "Concurrent callers entered heavy identity validation together.");
        cancel.Cancel();
        foreach (var task in tasks) Check(await Failure(() => task) is OperationCanceledException, "Queued admission did not release on cancellation.");
        using var again = new CancellationTokenSource(); var resumed = runtime.StartAsync(request, again.Token);
        Check(identity.Reads == 2, "Cancelled queue retained its active slot."); again.Cancel(); await Failure(() => resumed);
        settings.Disabled.Add(Owner);
        Check(await Failure(() => runtime.StartAsync(request, CancellationToken.None)) is InvalidOperationException && identity.Reads == 2, "Disabled owner reached validation.");
        settings.Disabled.Clear();
        Check(await Failure(() => runtime.StartAsync(request with { ProjectId = Guid.NewGuid() }, CancellationToken.None)) is InvalidOperationException && identity.Reads == 2, "Foreign project reached validation.");
        Console.WriteLine("PASS self/dependency engine capability; native-runtime owner guards and shared admission: one active validation/32 waiters, overflow/cancel/reuse. No OS process or SM command started.");
    }
    private static ProjectPluginInfo Row(string id) => new(id, id, "1.0.0", true, true, true, null);
    private static void Check(bool value, string error) { if (!value) throw new Exception(error); }
    private static async Task<Exception> Failure(Func<Task> action) { try { await action(); } catch (Exception error) { return error; } throw new Exception("Expected refusal did not occur."); }
    private sealed class DelayedIdentity : IGitWorktreeIdentityReader
    {
        internal int Reads; internal readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<GitWorktreeIdentity> ReadAsync(string repository, string directory, CancellationToken token)
        {
            Interlocked.Increment(ref Reads); Entered.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token); throw new Exception("Unreachable; no native process may start in this check.");
        }
    }
    private sealed class Ownership : IPluginProjectScope { public bool Allows(string id, Guid project) => id == Owner && project == Project; }
    private sealed class Projects : IPluginProjectContext
    {
        public Task<string> RepositoryAsync(Guid project, CancellationToken token) => Task.FromResult(@"C:\owned-fixture");
        public Task DemandIdleAsync(Guid project, string directory, CancellationToken token) => Task.CompletedTask;
    }
    private sealed class Settings : IPluginProjectSettings
    {
        internal readonly HashSet<string> Disabled = new(StringComparer.Ordinal);
        public Task<IReadOnlySet<string>> DisabledAsync(Guid project, CancellationToken token) => Task.FromResult<IReadOnlySet<string>>(Disabled);
        public Task SetEnabledAsync(Guid project, string id, bool enabled, CancellationToken token) { if (enabled) Disabled.Remove(id); else Disabled.Add(id); return Task.CompletedTask; }
    }
    private sealed class NoEngine : IApplicationLaunchEngine
    {
        public bool Supported => false;
        public Task<IManagedApplicationProcess> StartAsync(ApplicationProcessRequest request, CancellationToken token) => throw new NotSupportedException();
    }
    private sealed class NoProvider : IApplicationLaunchProvider
    {
        public string PluginId => Owner;
        public Task<IManagedApplicationProcess> StartAsync(ApplicationServiceLaunchRequest request, CancellationToken token) => throw new NotSupportedException();
    }
}
