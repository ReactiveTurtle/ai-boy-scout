using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.PluginSupport;

internal static class RefreshScheduleScenario
{
    public static async Task RunAsync(IServiceScopeFactory scopes, IConfiguration config, string repository, CancellationToken token)
    {
        var project = Guid.NewGuid();
        using var cache = new Scheduled(scopes, config, "schedule-fixture");
        JsonObject Read(bool force = false) => cache.Observe(project, repository, repository, "catalog", force);
        async Task<JsonObject> Until(Func<JsonObject, bool> predicate)
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            for (;;) { var value = Read(); if (predicate(value)) return value; if (DateTime.UtcNow > deadline) throw new Exception("Schedule fixture timeout: " + value); await Task.Delay(20, token); }
        }
        static void Check(bool value, string message) { if (!value) throw new Exception(message); }
        Check(Read()["nextRefreshAt"] is null, "Cold cache invented next due");
        await cache.StartAsync(token);
        await Until(_ => cache.Count == 1); cache.Release.Release();
        var first = await Until(v => v["nextRefreshAt"] is not null);
        var oldDue = first["nextRefreshAt"]!.GetValue<DateTimeOffset>();
        var oldTime = first["observedAt"]!.GetValue<DateTimeOffset>();
        await Task.Delay(200, token);
        var queued = Read(true);
        Check(queued["nextRefreshAt"] is null && queued["observedAt"]!.GetValue<DateTimeOffset>() == oldTime, "Click changed last-good time or retained stale next due");
        await Until(_ => cache.Count == 2);
        Read(true); Read(true); // Coalesce into one extra pass, not parallel or unbounded reads.
        cache.Release.Release(); await Until(_ => cache.Count == 3);
        Check(Read()["nextRefreshAt"] is null, "Queued second pass exposed a fake schedule");
        cache.Release.Release();
        var refreshed = await Until(v => v["nextRefreshAt"] is not null);
        var due = refreshed["nextRefreshAt"]!.GetValue<DateTimeOffset>();
        var observed = refreshed["observedAt"]!.GetValue<DateTimeOffset>();
        Check(due > oldDue && due >= observed.AddSeconds(2) && due < observed.AddSeconds(2.5), "Forced read did not reset next due to completion + interval");
        Check(cache.Count == 3, "In-flight refresh duplicated reads");
        await Task.Delay(200, token); cache.Fail = true; Read(true);
        await Until(_ => cache.Count == 4); cache.Release.Release();
        var failed = await Until(v => v["nextRefreshAt"] is not null && v["error"] is not null);
        Check(failed["observedAt"]!.GetValue<DateTimeOffset>() == observed && failed["nextRefreshAt"]!.GetValue<DateTimeOffset>() > due, "Failure changed last-good time or failed to reschedule");
        Check(failed["snapshot"]!.ToJsonString() == refreshed["snapshot"]!.ToJsonString(), "Failure discarded last-good snapshot");
        await cache.StopAsync(token);

        using var capacity = new Scheduled(scopes, config, "capacity-fixture");
        for (var i = 0; i < 64; i++) capacity.Observe(project, repository, Path.Combine(repository, i.ToString()), "catalog");
        Check(capacity.Observe(project, repository, Path.Combine(repository, "0"), "catalog")["contextLimitReached"]!.GetValue<bool>(), "Existing context cannot expose capacity recovery");
        try { capacity.Observe(project, repository, Path.Combine(repository, "65"), "catalog"); throw new Exception("Capacity silently expanded"); }
        catch (InvalidOperationException error) { Check(error.Message.Contains("лимит 64"), "Capacity error lost actionable cause"); }
        capacity.Forget(project, Path.Combine(repository, "0"), "catalog");
        capacity.Observe(project, repository, Path.Combine(repository, "65"), "catalog");
        Check(capacity.Watches(project)["items"]!.AsArray().Count == 64, "Explicit capacity recovery failed");
        Console.WriteLine("PASS forced refresh: idle/in-flight/coalescing/next due/failure retains success time/64-context recovery");
    }
    private sealed class Scheduled(IServiceScopeFactory scopes, IConfiguration config, string owner) : BackgroundReadCache(scopes, config, owner)
    {
        public readonly SemaphoreSlim Release = new(0);
        public int Count;
        public volatile bool Fail;
        protected override async Task<JsonObject> ReadAsync(IServiceProvider services, Guid project, string repository, string directory, string part, CancellationToken token)
        {
            var count = Interlocked.Increment(ref Count); await Release.WaitAsync(token);
            if (Fail) throw new IOException("Fixture failed read");
            return new() { ["count"] = count };
        }
        public override void Dispose() { base.Dispose(); Release.Dispose(); }
    }
}
