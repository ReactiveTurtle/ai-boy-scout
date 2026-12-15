using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Plugins;
using TodoGraph.PluginSupport;

internal static class SnapshotStorageChecks
{
    public static async Task RunAsync()
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("This sharing-violation fixture requires Windows; it is not a Linux storage PASS.");
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(45)); var token = budget.Token;
        var output = Path.GetFullPath(Path.Combine("artifacts/worktree-cadence/storage", Guid.NewGuid().ToString("N")));
        var root = Path.Combine(output, "repository"); var data = Path.Combine(output, "data"); Directory.CreateDirectory(root);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["BackgroundReadCache:DataDirectory"] = data, ["BackgroundReadCache:IntervalSeconds"] = "2" }).Build();
        await using var provider = new ServiceCollection().AddSingleton<IPluginProjectContext>(new Projects(root))
            .AddSingleton<IPluginProjectAvailability>(new Availability()).BuildServiceProvider();
        var project = Guid.NewGuid(); using var cache = new Cache(provider.GetRequiredService<IServiceScopeFactory>(), config);
        JsonObject Observe(string part, bool refresh = false) => cache.Observe(project, root, "", part, refresh);
        async Task Until(Func<bool> predicate)
        { while (!predicate()) { token.ThrowIfCancellationRequested(); await Task.Delay(25, token); } }
        Observe("catalog"); Observe("sizes"); await cache.StartAsync(token);
        await Until(() => Observe("catalog")["loaded"]!.GetValue<bool>() && Observe("sizes")["loaded"]!.GetValue<bool>());
        var before = Observe("catalog");
        var file = Path.Combine(data, "storage-error-fixture", "read-snapshots", PluginGit.Digest(project + "\n\ncatalog") + ".json");
        using (var locked = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            // Windows File.Move may return a path-less access-denied message for a sharing lock.
            // Compare with the real filesystem failure, not an assumed localized message format.
            var probe = file + ".probe.tmp"; string? expectedFailure = null;
            try
            {
                await File.WriteAllTextAsync(probe, "probe", token);
                try { File.Move(probe, file, true); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { expectedFailure = error.Message; }
            }
            finally { if (File.Exists(probe)) File.Delete(probe); }
            Check(!string.IsNullOrWhiteSpace(expectedFailure), "Fixture did not reproduce a real locked-file replacement failure");
            Observe("catalog", true);
            await Until(() => Observe("catalog")["storageError"] is not null);
            var failed = Observe("catalog");
            Check(failed["snapshot"]!.ToJsonString() == before["snapshot"]!.ToJsonString() && failed["observedAt"]!.ToJsonString() == before["observedAt"]!.ToJsonString(), "Persistence failure destroyed last-good snapshot/time");
            var failure = failed["storageError"]!.GetValue<string>();
            await File.WriteAllTextAsync(Path.Combine(output, "write-failure.json"), failed.ToJsonString(), token);
            Check(failure == "Не удалось сохранить снимок: " + expectedFailure, "Concrete write failure was replaced with a generic disk/ACL guess: " + failure);
            Check(Observe("sizes")["storageError"] is null, "One part's storage error leaked into another part");
            var healthyTime = Observe("sizes")["observedAt"]!.ToJsonString(); Observe("sizes", true);
            await Until(() => Observe("sizes")["observedAt"]!.ToJsonString() != healthyTime);
            Check(Observe("catalog")["storageError"] is not null, "A healthy sibling cleared another entry's failure");
        }
        Observe("catalog", true);
        await Until(() => Observe("catalog")["storageError"] is null && Observe("catalog")["error"] is null && Observe("catalog")["observedAt"]!.ToJsonString() != before["observedAt"]!.ToJsonString());
        Check(Observe("sizes")["storageError"] is null, "Recovery affected the healthy sibling");
        await cache.StopAsync(token);
        await File.WriteAllTextAsync(Path.Combine(output, "result.json"), """{"passed":true,"actualWindowsSharingFailure":true,"retainedSnapshotAndTime":true,"concreteCause":true,"partIsolation":true,"siblingSuccessCannotClearFailure":true,"sameEntryRecoveryClearsError":true,"productionStorageUntouched":true}""", token);
        Console.WriteLine("PASS address-bound snapshot write failure/recovery: " + output);
    }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    private sealed class Projects(string root) : IPluginProjectContext
    {
        public Task<string> RepositoryAsync(Guid project, CancellationToken token) => Task.FromResult(root);
        public Task DemandIdleAsync(Guid project, string directory, CancellationToken token) => Task.CompletedTask;
    }
    private sealed class Availability : IPluginProjectAvailability
    { public Task<bool> EnabledAsync(string plugin, Guid project, CancellationToken token) => Task.FromResult(true); }
    private sealed class Cache(IServiceScopeFactory scopes, IConfiguration configuration) : BackgroundReadCache(scopes, configuration, "storage-error-fixture")
    {
        private long sequence;
        protected override IReadOnlyList<string> Parts => ["catalog", "sizes"];
        protected override Task<JsonObject> ReadAsync(IServiceProvider services, Guid project, string repository, string directory, string part, CancellationToken token)
            => Task.FromResult(new JsonObject { ["version"] = Interlocked.Increment(ref sequence) });
    }
}
