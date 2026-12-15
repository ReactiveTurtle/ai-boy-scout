using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.Materials;
using TodoGraph.Api.TaskAnalysis;
using TodoGraph.Application.Processes;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

static class RangeExecutionChecks
{
    public static async Task RunAsync(IServiceProvider services, Wire wire, Chats chats, MaterialSnapshotStore store,
        Guid project, Guid task, Guid run, string root, CancellationToken token, string? browserOrigin = null)
    {
        TaskAnalysisRunner Runner() => ActivatorUtilities.CreateInstance<TaskAnalysisRunner>(services);
        async Task<TaskAnalysisRecord> Row(long id) { await using var s = services.CreateAsyncScope(); return await s.ServiceProvider.GetRequiredService<TodoGraphDbContext>().TaskAnalyses.AsNoTracking().SingleAsync(a => a.Id == id, token); }
        async Task Control(long id, string action)
        {
            await using var s = services.CreateAsyncScope(); var row = await Row(id);
            await s.ServiceProvider.GetRequiredService<TaskAnalysisControl>().ApplyAsync(project, task, id, action, new(Guid.NewGuid(), row.Revision), token);
        }
        var facts = new ConcurrentDictionary<int, string>();
        Task<string> Reply(string context, string _, CancellationToken ct)
        {
            using var doc = JsonDocument.Parse(context); var packet = doc.RootElement;
            var conclusion = packet.GetProperty("mode").GetString() == "Review"
                ? "CONTROLLED source " + packet.GetProperty("content").GetProperty("evidence")[0].GetProperty("source").GetProperty("offset").GetInt32()
                : string.Join("\n", packet.GetProperty("content").GetProperty("notes").EnumerateArray().Select(n => n.GetProperty("conclusion").GetString()));
            return Task.FromResult(JsonSerializer.Serialize(new { conclusion, blockedReason = (string?)null }));
        }
        wire.CumulativeHandler = Reply; wire.RepairHandler = (_, _, _) => Task.FromResult("{\"conclusion\":\"CONTROLLED original citation preserved\",\"blockedReason\":null}");
        async Task<long> Seed(int slots, int limit = 100, bool enable = true)
        {
            var snapshot = new MaterialSnapshot(Guid.NewGuid(), project, task, run, "forensic", "complete", DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, false, [], []);
            var data = JsonSerializer.Serialize(new { data = new { messages = Enumerable.Range(0, 4000).Select(i => new { id = "msg_range_" + i,
                text = "Pinned observation " + i + " " + Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N") }) } });
            var source = await store.WriteAsync(snapshot, "todograph.json", Encoding.UTF8.GetBytes(data), token);
            await store.SaveAsync(snapshot with { Files = new[] { source } }, token);
            var chat = await chats.CreateAsync(new("Controlled range root", root, null), token);
            await using var s = services.CreateAsyncScope(); var db = s.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var row = new TaskAnalysisRecord { ProjectId = project, TaskId = task, RunId = run, RequestId = Guid.NewGuid(), SnapshotId = snapshot.Id, ChatId = chat.ChatId,
                Status = "Analyzing", ActiveTaskId = task, CreatedAt = DateTimeOffset.UtcNow, Cumulative = true, CumulativeInitialized = true, ProjectionVersion = 3,
                PassLimit = limit, BudgetStartedAt = DateTimeOffset.UtcNow,
                InputJson = JsonSerializer.Serialize(new TaskAnalysisInput(new ProcessDto(Guid.NewGuid(), "Fixture", false, "openai/gpt-6.1-sol", "high", null, []), root, DateTimeOffset.UtcNow, true, []), TaskAnalysisEvidence.Json) };
            db.TaskAnalyses.Add(row); await db.SaveChangesAsync(token);
            db.TaskAnalysisFiles.Add(new() { AnalysisId = row.Id, FileId = 1, SnapshotId = snapshot.Id, Path = source.Path, Sha256 = source.Sha256, Characters = data.Length }); await db.SaveChangesAsync(token);
            // First real production serial visit creates the prefix which adoption must preserve, not reread.
            await Runner().ProcessAsync(row.Id, token); await Control(row.Id, "pause"); await Runner().ProcessAsync(row.Id, token);
            if (!enable) return row.Id;
            var before = await Row(row.Id); var calls = wire.CumulativeContexts.Count;
            await using var enableScope = services.CreateAsyncScope(); var control = enableScope.ServiceProvider.GetRequiredService<TaskAnalysisRangeControl>();
            var request = new TaskAnalysisControlRequest(Guid.NewGuid(), before.Revision);
            await control.EnableAsync(project, task, row.Id, request, token, slots);
            await control.EnableAsync(project, task, row.Id, request, token, slots);
            var after = await Row(row.Id);
            Check(after.Status == "Paused" && after.BudgetPasses == before.BudgetPasses && after.ExecutionVersion == 2 && wire.CumulativeContexts.Count == calls,
                "Same-ID adoption/replay preserves prefix/notes/budget without dispatch/resume.");
            await Control(row.Id, "resume"); return row.Id;
        }
        async Task Pump(long id, bool resume = false)
        {
            for (var n = 0; n < 100; n++)
            {
                var row = await Row(id); if (row.Status is "Completed" or "Partial") return;
                if (row.Status == "Paused") { Check(resume, "Unexpected range pause: " + row.PauseReason); await Control(id, "resume"); }
                await Runner().ProcessAsync(id, token);
            }
            throw new Exception("Range fixture exceeded bounded visits.");
        }
        var single = await Seed(1); await Pump(single);
        Check((await Row(single)).Status == "Completed", "Single-slot production range path reaches ALL-note synthesis.");

        var browserPaused = browserOrigin == null ? 0 : await Seed(1, enable: false);
        var parallel = await Seed(4); var entered = 0;
        int heldOffset;
        await using (var s = services.CreateAsyncScope()) heldOffset = await s.ServiceProvider.GetRequiredService<TodoGraphDbContext>().TaskAnalysisFiles.Where(f => f.AnalysisId == parallel).Select(f => f.AnalysisThrough).SingleAsync(token);
        var four = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = browserOrigin == null ? new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) : RangeBrowserChecks.First;
        wire.CumulativeHandler = async (context, session, ct) =>
        {
            using var input = JsonDocument.Parse(context); var first = input.RootElement.GetProperty("content").GetProperty("evidence")[0].GetProperty("source").GetProperty("offset").GetInt32();
            var position = Interlocked.Increment(ref entered); if (position == 4) four.TrySetResult(); await four.Task.WaitAsync(ct);
            if (first == heldOffset) await release.Task.WaitAsync(ct);
            else if (browserOrigin != null) await RangeBrowserChecks.Later.Task.WaitAsync(ct);
            return await Reply(context, session, ct);
        };
        var running = Runner().ProcessAsync(parallel, token); await four.Task.WaitAsync(token);
        var competingCalls = wire.CumulativeContexts.Count;
        await Runner().ProcessAsync(parallel, token);
        Check(wire.CumulativeContexts.Count == competingCalls, "Competing coordinator cannot multiply persisted slot claims.");
        if (browserOrigin != null)
        {
            try { await RangeBrowserChecks.RunAsync(browserOrigin, project, task, browserPaused, parallel, root, token); }
            catch { release.TrySetResult(); RangeBrowserChecks.Later.TrySetResult(); try { await running; } catch (Exception) { } throw; }
        }
        else
        {
        await Until(async () =>
        {
            await using var s = services.CreateAsyncScope(); var db = s.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            return await db.TaskAnalysisReceipts.CountAsync(r => r.AnalysisId == parallel, token) >= 4;
        }, token);
        await using (var s = services.CreateAsyncScope())
        {
            var db = s.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
            var file = await db.TaskAnalysisFiles.SingleAsync(f => f.AnalysisId == parallel, token);
            var ranges = await (from r in db.TaskAnalysisRanges join receipt in db.TaskAnalysisReceipts on r.PassId equals receipt.PassId where r.AnalysisId == parallel select r).ToArrayAsync(token);
            Check(ranges.Sum(r => r.End - r.Offset) > file.AnalysisThrough && (await Row(parallel)).BudgetPasses == 4, "Four actual adapter calls share budget; later ranges accepted while contiguous cursor stops at held hole.");
        }
        }
        release.TrySetResult(); await running; wire.CumulativeHandler = Reply; await Pump(parallel);

        var budget = await Seed(4, limit: 5);
        await Runner().ProcessAsync(budget, token); await Runner().ProcessAsync(budget, token);
        Check((await Row(budget)).Status == "Paused" && (await Row(budget)).BudgetPasses == 5, "Global call limit shared by slots, not multiplied.");
        await Pump(budget, resume: true);

        var hundred = await Seed(4);
        await using (var s = services.CreateAsyncScope()) await s.ServiceProvider.GetRequiredService<TodoGraphDbContext>().TaskAnalyses.Where(a => a.Id == hundred)
            .ExecuteUpdateAsync(u => u.SetProperty(a => a.BudgetPasses, 97), token);
        var beforeHundred = wire.CumulativeContexts.Count; await Runner().ProcessAsync(hundred, token);
        Check((await Row(hundred)).Status == "Paused" && (await Row(hundred)).BudgetPasses == 100 && wire.CumulativeContexts.Count == beforeHundred + 3,
            "Exactly three remaining global reservations; no101st dispatch or per-slot100 multiplier.");

        var repaired = await Seed(4, limit: 4); var oversizedOnce = 0;
        wire.CumulativeHandler = (context, session, ct) => Interlocked.Increment(ref oversizedOnce) == 1
            ? Task.FromResult(JsonSerializer.Serialize(new { conclusion = "CONTROLLED original citation preserved " + new string('ж', 8100), blockedReason = (string?)null })) : Reply(context, session, ct);
        var repairCalls = wire.RepairContexts.Count; await Runner().ProcessAsync(repaired, token);
        Check((await Row(repaired)).Status == "Paused" && (await Row(repaired)).BudgetPasses == 4 && wire.RepairContexts.Count == repairCalls,
            "Oversized raw answer preserved at call boundary; no free fifth repair call.");
        long repairedPass; string rawInput;
        await using (var s = services.CreateAsyncScope())
        {
            var db = s.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); var p = await db.TaskAnalysisPasses.SingleAsync(p => p.AnalysisId == repaired && p.OriginalAnswer != null, token);
            repairedPass = p.Id; rawInput = p.InputJson;
            Check(p.OutputRepairState == "Pending" && !await db.TaskAnalysisReceipts.AnyAsync(r => r.PassId == p.Id, token), "Unrepaired answer never manufactures range acceptance.");
        }
        wire.CumulativeHandler = Reply; await Control(repaired, "resume"); await Pump(repaired, resume: true);
        Check(wire.RepairContexts.Count == repairCalls + 1 && wire.CumulativeContexts.Count(c => c == rawInput) == 1,
            "Existing output compactor uses one shared-budget call without raw evidence reread.");
        await using (var s = services.CreateAsyncScope())
        {
            var p = await s.ServiceProvider.GetRequiredService<TodoGraphDbContext>().TaskAnalysisPasses.SingleAsync(p => p.Id == repairedPass, token);
            Check(p.OriginalAnswer != null && p.OutputRepairState == "Completed" && p.Conclusion!.Contains("original citation"), "Original/provenance preserved after parallel repair.");
        }

        foreach (var deadline in new[] { false, true })
        {
            var paused = await Seed(4); entered = 0; four = new(TaskCreationOptions.RunContinuationsAsynchronously);
            wire.CumulativeHandler = async (_, _, ct) => { if (Interlocked.Increment(ref entered) == 4) four.TrySetResult(); await Task.Delay(Timeout.Infinite, ct); return "never"; };
            var interrupts = wire.Interrupts; running = Runner().ProcessAsync(paused, token); await four.Task.WaitAsync(token);
            if (deadline)
            {
                await using var s = services.CreateAsyncScope(); await s.ServiceProvider.GetRequiredService<TodoGraphDbContext>().TaskAnalyses.Where(a => a.Id == paused)
                    .ExecuteUpdateAsync(u => u.SetProperty(a => a.BudgetStartedAt, DateTimeOffset.UtcNow.AddMinutes(-31)), token);
            }
            else await Control(paused, "pause");
            await running;
            Check((await Row(paused)).Status == "Paused" && wire.Interrupts - interrupts == 4, "Pause/deadline drains all four native-owned packets.");
            wire.CumulativeHandler = Reply; await Control(paused, "resume"); await Pump(paused);
        }

        var restart = await Seed(4);
        using (var host = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            var savedAnswers = 0;
            wire.CumulativeAfterAnswer = () => { if (Interlocked.Increment(ref savedAnswers) == 4) host.Cancel(); };
            try { await Runner().ProcessAsync(restart, host.Token); } catch (OperationCanceledException) when (host.IsCancellationRequested) { }
            finally { wire.CumulativeAfterAnswer = null; }
        }
        await Pump(restart);
        await using (var s = services.CreateAsyncScope())
        {
            var db = s.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); var files = await db.TaskAnalysisFiles.Where(f => f.AnalysisId == restart).ToArrayAsync(token);
            Check(files.All(f => f.AnalysisThrough == f.ProjectionCharacters) && await db.TaskAnalysisReceipts.CountAsync(r => r.AnalysisId == restart, token) == await db.TaskAnalysisPasses.CountAsync(p => p.AnalysisId == restart && p.Status == "Completed", token),
                "Restart preserves receipts and includes every Review/Synthesis note exactly once.");
        }
        var unknown = await Seed(4);
        using (var host = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            entered = 0; four = new(TaskCreationOptions.RunContinuationsAsynchronously);
            wire.CumulativeHandler = async (_, _, ct) => { if (Interlocked.Increment(ref entered) == 4) four.TrySetResult(); await Task.Delay(Timeout.Infinite, ct); return "never"; };
            running = Runner().ProcessAsync(unknown, host.Token); await four.Task.WaitAsync(token); host.Cancel();
            try { await running; } catch (OperationCanceledException) when (host.IsCancellationRequested) { }
        }
        wire.CumulativeHandler = Reply;
        var unknownCalls = wire.CumulativeContexts.Count; await Runner().ProcessAsync(unknown, token);
        Check((await Row(unknown)).Status == "Paused" && wire.CumulativeContexts.Count == unknownCalls, "Unknown inactive native outcome pauses without a blind resend.");
        await Control(unknown, "resume"); await Runner().ProcessAsync(unknown, token);
        Check((await Row(unknown)).Status == "Paused" && wire.CumulativeContexts.Count == unknownCalls, "Manual resume cannot clear unknown-outcome latch or manufacture a fresh attempt.");
        wire.CumulativeHandler = null; wire.RepairHandler = null;
        await File.WriteAllTextAsync(Path.Combine(root, "range-execution-result.json"), JsonSerializer.Serialize(new { status = "PASS", single, parallel, budget, restart, liveModelCalls = 0 }), token);
        Console.WriteLine("PASS: native-adapter production range1/4 slots, same-ID adoption, out-of-order/hole, global budgets, four-turn user/deadline drain and restart/ALL-note synthesis.");
    }
    static async Task Until(Func<Task<bool>> check, CancellationToken token) { while (!await check()) await Task.Delay(10, token); }
    static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
