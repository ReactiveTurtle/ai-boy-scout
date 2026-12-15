using System.Text.Json;
using TodoGraph.Plugins.Host;

internal static class RestartPipeScenario
{
    internal static async Task RunAsync(string catalog, string artifacts, IsolatedPluginRuntime runtime, CancellationToken token)
    {
        Directory.CreateDirectory(artifacts);
        var session = "restart-owned-pipe-proof"; var operation = Guid.NewGuid();
        var request = new PluginMaintenanceRequest("RestartPrepare", catalog, "engine-proof", operation,
            ExpectedVersion: "1.0.0", SessionId: session, SecondPluginId: "provider-proof", SecondExpectedVersion: "1.0.0");
        async Task<PluginMaintenanceReply> Send(PluginMaintenanceRequest value) => await PluginMaintenanceClient.SendAsync(value, token);
        async Task<PluginMaintenanceReply> Terminal()
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(10));
            PluginMaintenanceReply reply;
            do { await Task.Delay(20, timeout.Token); reply = await Send(new("RestartStatus", catalog, OperationId: operation)); }
            while (reply.State is "RestartPreparing" or "RestartCancelling");
            return reply;
        }
        void Check(bool value, string error) { if (!value) throw new Exception(error); }
        Check((await Send(request)).State == "Rejected", "Missing workspace lock files allowed restart via pipe.");
        foreach (var name in new[] { "todograph-update.lock", "build-test.lock" })
            await File.WriteAllTextAsync(Path.Combine(artifacts, name), JsonSerializer.Serialize(new { sessionId = session, mode = "Exclusive" }), token);
        Check((await Send(request)).State == "Rejected", "Stale metadata without held handles allowed restart.");
        using (var deployment = Lease("todograph-update.lock", session, "Exclusive"))
        {
            Check((await Send(request)).State == "Rejected", "Only one held lease allowed restart.");
            using var verification = Lease("build-test.lock", session, "Exclusive");
            Check((await Send(request with { SessionId = "foreign-proof" })).State == "Rejected", "Foreign session used another updater's leases.");
            // Deliberately discard the acceptance reply: exact Status recovers it without another UUID.
            var accepted = await Send(request); Check(accepted.State == "RestartPreparing", "Restart not accepted under real own Exclusive fixture leases: " + accepted.Message);
            var ready = await Terminal(); Check(ready.State == "RestartPrepared", "Pipe restart did not finish: " + ready.Message);
            Check(runtime.Read("engine-proof")?.State == "RestartPrepared" && runtime.Read("provider-proof")?.State == "RestartPrepared", "Pipe reply did not reflect runtime admission.");
            Check((await Send(request)).State == "RestartPrepared", "Exact restart replay was not idempotent.");
            Check((await Send(request with { SecondExpectedVersion = "8.0.0" })).State == "Rejected", "Changed payload reused the original UUID.");
            var cancelled = await Send(new("RestartCancel", catalog, OperationId: operation, SessionId: session));
            Check(cancelled.State is "RestartCancelling" or "RestartCancelled", "Addressed cancel refused: " + cancelled.Message);
            Check((await Terminal()).State == "RestartCancelled", "Pair did not resume after addressed pipe cancel.");
            Check((await Send(new("RestartCancel", catalog, OperationId: operation, SessionId: session))).State == "RestartCancelled", "Cancel replay was not idempotent.");
            Check((await Send(request)).State == "RestartCancelled", "Prepare replay restarted an already cancelled UUID.");
        }
        Console.WriteLine("PASS actual local CurrentUserOnly restart pipe: absent/stale/partial/foreign lease refusals, bounded pair, exact Status/replay/payload and addressed cancel. Only own workspace lock fixtures.");

        FileStream Lease(string name, string owner, string mode)
        {
            var stream = new FileStream(Path.Combine(artifacts, name), FileMode.Create, FileAccess.ReadWrite, FileShare.Read);
            JsonSerializer.Serialize(stream, new { sessionId = owner, mode }); stream.Flush(true); return stream;
        }
    }
}
