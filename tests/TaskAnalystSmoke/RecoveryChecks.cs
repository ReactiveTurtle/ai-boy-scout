using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.TaskAnalysis;
using TodoGraph.Infrastructure.Persistence;

static class RecoveryChecks
{
    public static async Task RunAsync(IServiceProvider services, Wire wire, Chats chats,
        Func<Task<TodoGraph.Api.TaskAnalysis.TaskAnalysisView>> submit, Func<long, Task> capture,
        Func<long, Task<TaskAnalysisDetail>> detail, CancellationToken token)
    {
        TaskAnalysisRunner Runner() => ActivatorUtilities.CreateInstance<TaskAnalysisRunner>(services);
        var request = await submit(); await capture(request.Id);
        var attempts = 0; var created = chats.Created;
        wire.Handler = async (peer, session, ct) =>
        {
            if (++attempts == 1)
            {
                Wire.Payload(await peer.Tool("analysis_read", new() { ["fileId"] = 1, ["offset"] = 0, ["length"] = 100 }, session, ct));
                peer.Disconnect();
                await Task.Delay(Timeout.Infinite, ct);
                throw new Exception("Disconnected work must be cancelled.");
            }
            var file = Wire.Payload(await peer.Tool("analysis_files", new() { ["after"] = 0 }, session, ct))["files"]![0]!;
            Check(file["readThrough"]!.GetValue<int>() == 100, "Reconnected tools retain exact raw progress");
            return await wire.ReviewAll(peer, session, ct);
        };
        try { await Runner().ProcessAsync(request.Id, token); }
        finally { wire.Handler = null; }
        Check((await detail(request.Id)).Analysis.Status == "Completed" && attempts == 2 && chats.Created == created + 1,
            "A lost real MCP WebSocket reconnects and completes in the same chat instead of failing the analysis");

        var restart = await submit(); await capture(restart.Id);
        using (var host = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            wire.Handler = async (peer, session, ct) =>
            {
                Wire.Payload(await peer.Tool("analysis_read", new() { ["fileId"] = 1, ["offset"] = 0, ["length"] = 100 }, session, ct));
                host.Cancel(); ct.ThrowIfCancellationRequested(); return "never";
            };
            try { await Runner().ProcessAsync(restart.Id, host.Token); throw new Exception("Host cancellation expected."); }
            catch (OperationCanceledException) when (host.IsCancellationRequested) { }
            finally { wire.Handler = null; }
        }
        var suspended = await detail(restart.Id); created = chats.Created;
        var native = Chats.Native(suspended.Analysis.ChatId!.Value);
        wire.Answers[native + "/" + OpenCodeTaskAnalysisAgent.MessageId(suspended.Analysis.ChatId.Value, restart.Id)] =
            "STALE REPORT: MCP server is not available";
        await Runner().ProcessAsync(restart.Id, token);
        var resumed = await detail(restart.Id);
        Check(resumed.Analysis.Status == "Completed" && !resumed.Report!.Contains("STALE REPORT") && chats.Created == created &&
            resumed.Analysis.SnapshotId == suspended.Analysis.SnapshotId,
            "Fresh runner ignores late tools-unavailable report, keeps chat/snapshot and continues remaining evidence");
        using var context = JsonDocument.Parse(wire.AnalystContexts.Last());
        Check(context.RootElement.TryGetProperty("recovery", out var recovery) && recovery.ValueKind == JsonValueKind.Object,
            "Recovery identity and progress instructions reach the actual analyst before tools");
        Check(wire.Envelopes.Contains(native + "/" + OpenCodeTaskAnalysisAgent.MessageId(suspended.Analysis.ChatId.Value, restart.Id, 1)),
            "Recovered turn has its own deterministic identity, never the outage-result identity");

        // Abrupt host loss cannot run finally. Recreate its durable Running state after an already-used budget.
        var crashed = await submit(); await capture(crashed.Id);
        using (var host = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            wire.Handler = (peer, session, ct) => { host.Cancel(); return Task.FromCanceled<string>(ct); };
            try { await Runner().ProcessAsync(crashed.Id, host.Token); throw new Exception("Crash fixture cancellation expected."); }
            catch (OperationCanceledException) when (host.IsCancellationRequested) { }
            finally { wire.Handler = null; }
        }
        await using (var crashScope = services.CreateAsyncScope())
            await crashScope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().TaskAnalyses.Where(x => x.Id == crashed.Id)
                .ExecuteUpdateAsync(update => update.SetProperty(x => x.AgentTurnState, "Running")
                    .SetProperty(x => x.AgentTurn, OpenCodeTaskAnalysisAgent.MaxRecoveries)
                    .SetProperty(x => x.LeaseOwner, "dead-host").SetProperty(x => x.LeaseUntil, 0L), token);
        var beforeCrashRecovery = wire.Calls;
        await Runner().ProcessAsync(crashed.Id, token);
        Check((await detail(crashed.Id)).Analysis.Status == "Failed" && wire.Calls == beforeCrashRecovery,
            "Abrupt Running recovery interrupts the abandoned turn without resetting the durable attempt budget");

        var looping = await submit(); await capture(looping.Id); attempts = 0;
        wire.Handler = async (peer, session, ct) =>
        {
            attempts++; peer.Disconnect(); await Task.Delay(Timeout.Infinite, ct); return "never";
        };
        try { await Runner().ProcessAsync(looping.Id, token); }
        finally { wire.Handler = null; }
        Check((await detail(looping.Id)).Analysis.Status == "Failed" && attempts <= 4,
            "Repeated broken tools stop after a bounded recovery budget");
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
        Check(await db.TaskAnalyses.AsNoTracking().CountAsync(x => x.Id == restart.Id, token) == 1,
            "Infrastructure recovery creates no successor analysis or fresh capture");
        Console.WriteLine("PASS: real MCP disconnect/reconnect, same-chat shutdown recovery, late-report fencing, deterministic recovery IDs and durable retry limit.");
    }

    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
}
