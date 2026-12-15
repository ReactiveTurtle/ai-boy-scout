using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.GitWorkspaces;
using ModuleContracts.Plugins;
using TodoGraph.GitWorktreesPlugin;

internal static class SizeCadenceChecks
{
    public static async Task RunAsync()
    {
        using var budget = new CancellationTokenSource(TimeSpan.FromSeconds(45)); var token = budget.Token;
        var output = Path.GetFullPath(Path.Combine("artifacts/worktree-cadence/native", Guid.NewGuid().ToString("N")));
        var root = Path.Combine(output, "repository"); var second = Path.Combine(output, "second");
        Directory.CreateDirectory(root); Directory.CreateDirectory(second);
        await File.WriteAllTextAsync(Path.Combine(root, "file"), "first", token);
        await File.WriteAllTextAsync(Path.Combine(second, "file"), "second", token);
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> {
            ["BackgroundReadCache:DataDirectory"] = Path.Combine(output, "data"), ["BackgroundReadCache:IntervalSeconds"] = "2" }).Build();
        var project = Guid.NewGuid(); var reader = new Inventory(root, second); var sizes = new CountingSizes();
        await using var provider = new ServiceCollection().AddSingleton<IPluginProjectContext>(new Projects(root))
            .AddSingleton<IPluginProjectAvailability>(new Availability()).AddSingleton<IGitWorktreeSummaryReader>(reader)
            .AddSingleton<WorktreeSizeReader>(sizes).BuildServiceProvider();
        var scopes = provider.GetRequiredService<IServiceScopeFactory>();
        JsonObject Observe(WorktreeCatalog cache) => cache.ObserveSizes(project, root);
        JsonArray Rows(WorktreeCatalog cache) => Observe(cache)["snapshot"]!["worktrees"]!.AsArray();
        bool Drained(WorktreeCatalog cache) => Observe(cache)["snapshot"] is not null && Rows(cache).Count == 2 &&
            Rows(cache).All(row => row!["bytes"] is not null && row["pending"]!.GetValue<bool>() == false) && Observe(cache)["nextRefreshAt"] is not null;
        async Task Until(Func<bool> predicate, string message)
        { while (!predicate()) { token.ThrowIfCancellationRequested(); await Task.Delay(25, token); } Check(predicate(), message); }
        string? Time(WorktreeCatalog cache, string path) => Rows(cache).Single(row => row!["path"]!.GetValue<string>() == path)!["observedAt"]?.ToJsonString();
        string? secondTime; int completedCalls;
        using (var cache = new WorktreeCatalog(scopes, config))
        {
            Observe(cache); await cache.StartAsync(token); await Until(() => Drained(cache), "Initial size pass did not finish");
            var state = Observe(cache); var updated = state["observedAt"]!.GetValue<DateTimeOffset>(); var next = state["nextRefreshAt"]!.GetValue<DateTimeOffset>();
            Check(state["intervalSeconds"]!.GetValue<double>() == 1800, "Default size interval is not1800s");
            Check(cache.Observe(project, root, "", "catalog")["intervalSeconds"]!.GetValue<double>() == 2, "Size policy changed Git catalogue cadence");
            Check((next - updated).TotalSeconds is >= 1799 and <= 1801, "Worker due time differs from completion+30min");
            completedCalls = sizes.Calls.Values.Sum(); var catalogueCalls = reader.Calls;
            await Task.Delay(2500, token);
            Check(sizes.Calls.Values.Sum() == completedCalls, "Size worker started a new automatic pass before30min");
            Check(reader.Calls > catalogueCalls, "Independent Git refresh stopped while sizes are idle");
            secondTime = Time(cache, second); var beforeRoot = sizes.Calls.GetValueOrDefault(root); var beforeSecond = sizes.Calls.GetValueOrDefault(second);
            cache.RefreshSize(project, root, root);
            await Until(() => sizes.Calls.GetValueOrDefault(root) > beforeRoot && Drained(cache), "Manual targeted refresh did not run");
            Check(sizes.Calls.GetValueOrDefault(root) == beforeRoot + 1 && sizes.Calls.GetValueOrDefault(second) == beforeSecond, "Targeted refresh restarted the whole pass");
            Check(Time(cache, second) == secondTime, "Manual refresh changed a sibling's success time");
            Check(sizes.MaximumActive == 1, "Manual/API/background scans overlapped");
            completedCalls = sizes.Calls.Values.Sum(); await cache.StopAsync(token);
        }
        using (var restarted = new WorktreeCatalog(scopes, config))
        {
            Check(Observe(restarted)["loaded"]!.GetValue<bool>(), "Restart lost last-good sizes");
            await restarted.StartAsync(token); await Task.Delay(1200, token);
            Check(sizes.Calls.Values.Sum() == completedCalls, "Restart bypassed the saved30min cadence");
            Check(Observe(restarted)["nextRefreshAt"] is not null, "Restored completed pass has no future schedule");
            await restarted.StopAsync(token);
        }
        await File.WriteAllTextAsync(Path.Combine(output, "result.json"), """{"passed":true,"sizeIntervalSeconds":1800,"gitIntervalSeconds":2,"advertisedAndScheduled":true,"idleNotRescanned":true,"manualTargetOnly":true,"siblingTimePreserved":true,"maximumActive":1,"restartSchedule":true,"fullThirtyMinuteWallClockNotRun":true}""", token);
        Console.WriteLine("PASS30min size cadence/manual/sibling/restart: " + output);
    }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    private sealed class Projects(string root) : IPluginProjectContext
    {
        public Task<string> RepositoryAsync(Guid project, CancellationToken token) => Task.FromResult(root);
        public Task DemandIdleAsync(Guid project, string directory, CancellationToken token) => Task.CompletedTask;
    }
    private sealed class Availability : IPluginProjectAvailability
    { public Task<bool> EnabledAsync(string plugin, Guid project, CancellationToken token) => Task.FromResult(true); }
    private sealed class Inventory(params string[] paths) : IGitWorktreeSummaryReader
    {
        public int Calls;
        public Task<GitWorktreeListing> ReadAsync(string repository, CancellationToken token)
        {
            Interlocked.Increment(ref Calls); var now = DateTimeOffset.UtcNow;
            return Task.FromResult(new GitWorktreeListing(repository, now, paths.Select(path => new GitWorktreeListEntry(path, true, null, "main", path == repository, false, false,
                new("Ready", null, true, false, 0, false, null, "None", null, null, now, now))).ToArray()));
        }
    }
    private sealed class CountingSizes : WorktreeSizeReader
    {
        public readonly ConcurrentDictionary<string, int> Calls = new(StringComparer.OrdinalIgnoreCase);
        private int active; public int MaximumActive;
        public override async Task<(long Bytes, long SkippedLinks)> ReadAsync(string directory, CancellationToken token, IReadOnlyList<string>? excludedWorktrees = null)
        {
            var running = Interlocked.Increment(ref active); MaximumActive = Math.Max(MaximumActive, running); Calls.AddOrUpdate(directory, 1, (_, old) => old + 1);
            try { return await base.ReadAsync(directory, token, excludedWorktrees); }
            finally { Interlocked.Decrement(ref active); }
        }
    }
}
