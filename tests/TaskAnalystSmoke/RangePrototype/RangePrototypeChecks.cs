using System.Diagnostics;
using System.Text.Json;

namespace RangePrototype;

static class RangePrototypeChecks
{
    public static async Task RunAsync(string[] args)
    {
        if (args.Length != 3) throw new ArgumentException("--range-prototype <private-plan.json> <NEW artifacts directory>");
        var output = Path.GetFullPath(args[2]);
        if (!output.StartsWith(Path.GetFullPath("artifacts") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || Directory.Exists(output))
            throw new IOException("Use a NEW artifacts output directory, not the live application.");
        Directory.CreateDirectory(output);
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(6)); var token = deadline.Token;
        var plan = await PinnedPlan.LoadAsync(args[1], token);
        Check(plan.Definition.Files.Length == 832 && plan.Units == 25841 && plan.Characters == 39602293 && plan.Definition.Jobs.Length == 578, "Actual full pinned corpus, not a small fixture substituted for replay.");
        await OutOfOrderAsync(Path.Combine(output, "order"), token);
        await PauseAndDeadlineAsync(Path.Combine(output, "pause"), token);
        await RestartAndFencesAsync(Path.Combine(output, "restart"), token);
        var serial = await FullAsync(plan, Path.Combine(output, "serial"), 1, token);
        var parallel = await FullAsync(plan, Path.Combine(output, "parallel"), 4, token);
        var reread = await PinnedPlan.LoadAsync(args[1], token); Check(reread.Hash == plan.Hash, "Private pinned inputs unchanged after every replay.");
        var result = new { status = "PASS", planHash = plan.Hash, files = plan.Definition.Files.Length, units = plan.Units, characters = plan.Characters,
            jobs = plan.Definition.Jobs.Length, serial, parallel, exactCoverage = true, canonicalPrerequisites = true, outOfOrderRanges = true,
            noCursorThroughHoles = true, budget100And30 = true, pauseDrainAndStaleFence = true, durableNativeAnswerRecovery = true,
            liveModelCalls = 0, liveSourceWrites = 0, productionChanges = false,
            limitation = "Controlled independent service + disposable SQLite, actual pinned source ranges. NO real model throughput/semantic quality/provider concurrency or production/native repair integration proof. Delay25–34ms is artificial, not a speed forecast." };
        await File.WriteAllTextAsync(Path.Combine(output, "range-prototype-result.json"), JsonSerializer.Serialize(result, new JsonSerializerOptions(PinnedPlan.Json) { WriteIndented = true }), token);
        Console.WriteLine(JsonSerializer.Serialize(result, PinnedPlan.Json));
    }

    private static PinnedPlan Fixture(bool single = false)
    {
        var snapshot = Guid.Parse("11111111-2222-3333-4444-555555555555");
        string Line(string value) => JsonSerializer.Serialize(new { format = "shared-records-v3", kind = "record", location = new { sourcePointer = "/data" }, node = value }, PinnedPlan.Json) + "\n";
        var canonicalNode = new[] { "text", "FIRST_DATA_NOT_AUTHORITY" };
        var blockId = PinnedPlan.Digest(JsonSerializer.Serialize(canonicalNode, PinnedPlan.Json));
        var a = JsonSerializer.Serialize(new { format = "shared-records-v3", kind = "block", id = blockId,
            firstLocation = new { sourcePointer = "/data" }, node = canonicalNode }, PinnedPlan.Json) + "\n";
        string b = Line("SECOND"), c = Line("THIRD");
        var text1 = a + b + c; var sourceHash = PinnedPlan.Digest("private fixture archive1");
        var origin = new TodoGraph.Api.TaskAnalysis.TaskAnalysisSharedOrigin(1, snapshot, "fixture1.json", sourceHash, 0, a.Length);
        var text2 = JsonSerializer.Serialize(new { format = "shared-records-v3", kind = "block", id = blockId, firstLocation = new { sourcePointer = "/data" },
            node = new object[] { "shared-ref", blockId, origin } }, PinnedPlan.Json) + "\n";
        var text3 = Line("INDEPENDENT");
        var files = new[] { new Source(1, snapshot, "fixture1.json", sourceHash, PinnedPlan.Digest(text1), text1.Length, "unused1"),
            new Source(2, snapshot, "fixture2.json", PinnedPlan.Digest("archive2"), PinnedPlan.Digest(text2), text2.Length, "unused2"),
            new Source(3, snapshot, "fixture3.json", PinnedPlan.Digest("archive3"), PinnedPlan.Digest(text3), text3.Length, "unused3") };
        var jobs = new[] { new Job(1, [], [new(1, 0, a.Length)]), new Job(2, [], [new(1, a.Length, a.Length + b.Length)]),
            new Job(3, [], [new(1, a.Length + b.Length, text1.Length)]), new Job(4, [], [new(3, 0, text3.Length)]), new Job(5, [1], [new(2, 0, text2.Length)]) };
        var definition = new Plan("isolated-range-prototype-v1", 0, 96000, 24000, 512, single ? [files[0]] : files,
            single ? [new Job(1, [], [new(1, 0, text1.Length)])] : jobs);
        var plan = new PinnedPlan(definition, new Dictionary<int, string> { [1] = text1, [2] = text2, [3] = text3 }); plan.Validate(); return plan;
    }

    private static async Task OutOfOrderAsync(string directory, CancellationToken token)
    {
        var plan = Fixture(); var clock = new Clock(); var store = RangeStore.Create(directory, plan, clock); var native = new ControlledNative(store, plan);
        var four = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var releaseFirst = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var entered = 0;
        native.Handler = async (packet, ct) =>
        {
            if (packet.JobId <= 4) { if (Interlocked.Increment(ref entered) == 4) four.TrySetResult(); await four.Task.WaitAsync(ct); }
            if (packet.JobId == 1) await releaseFirst.Task.WaitAsync(ct);
            if (packet.JobId == 5) Check(store.JobCompleted(1) && packet.SharedContext.Single().JobId == 1, "Canonical dependent dispatched only after actual receipt.");
            return ControlledNative.Conclusion(packet.JobId, 512);
        };
        var running = new Dispatcher(store, plan, native, clock).RunAsync(token);
        try
        {
            await four.Task.WaitAsync(token); await Until(() => store.JobCompleted(2) && store.JobCompleted(3), token);
            var state = store.Read();
            Check(!store.JobCompleted(1) && !store.JobCompleted(5) && state.ReceivedCharacters > state.ThroughCharacters, "Later same-file ranges received without jumping through earlier hole.");
        }
        finally { releaseFirst.TrySetResult(); }
        await running;
        Check(store.Read().Status == "Completed" && native.Maximum == 4 && native.Started.Count == 5 && native.Active == 0, "Four real async controlled slots, all receipts exactly once.");
        var missingDependency = new PinnedPlan(plan.Definition with { Jobs = plan.Definition.Jobs.Select(j => j.Id == 5 ? j with { Dependencies = [] } : j).ToArray() }, plan.Texts);
        try { missingDependency.Validate(); throw new Exception("Expected missing canonical prerequisite rejection."); } catch (InvalidDataException) { }
        Console.WriteLine("PASS prototype: out-of-order same-file ranges, canonical prerequisites, no cursor holes, four simultaneous controlled turns.");
    }

    private static async Task PauseAndDeadlineAsync(string directory, CancellationToken token)
    {
        foreach (var reason in new[] { "User", "Deadline" })
        {
            var plan = Fixture(); var clock = new Clock(); var store = RangeStore.Create(directory + reason, plan, clock); var native = new ControlledNative(store, plan);
            var four = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var entered = 0;
            native.Handler = async (_, ct) => { if (Interlocked.Increment(ref entered) == 4) four.TrySetResult(); await Task.Delay(Timeout.Infinite, ct); return "never"; };
            var running = new Dispatcher(store, plan, native, clock).RunAsync(token); await four.Task.WaitAsync(token);
            if (reason == "User") store.Pause(); else clock.Advance(TimeSpan.FromMinutes(31));
            await running;
            Check(store.Read().Status == "Paused" && store.Read().Completed == 0 && store.Read().Calls == 4 && native.Active == 0, "Pause/deadline drains all four controlled turns and preserves call charges.");
            clock.Advance(TimeSpan.FromHours(3)); store.Resume(clock); native.Handler = null;
            await new Dispatcher(store, plan, native, clock).RunAsync(token);
            Check(store.Read().Status == "Completed" && store.Read().Calls == 5 && native.Started.Count == 9, "Explicit new cycle ignores paused time, retries interrupted attempts only, no completed range reread.");
        }
        Console.WriteLine("PASS prototype: user pause and injected30-minute deadline, remote fake drain, explicit resume and paused-time exclusion.");
    }

    private static async Task RestartAndFencesAsync(string directory, CancellationToken token)
    {
        var plan = Fixture(single: true); var clock = new Clock(); var store = RangeStore.Create(directory, plan, clock);
        var native = new ControlledNative(store, plan);
        using (var host = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            native.AfterSave = host.Cancel;
            try { await new Dispatcher(store, plan, native, clock).RunAsync(host.Token); throw new Exception("Expected host shutdown after durable answer."); }
            catch (OperationCanceledException) when (host.IsCancellationRequested) { }
        }
        await native.DrainAsync();
        Check(store.Read().Completed == 0 && store.Read().Calls == 1, "Host lost after answer, before receipt; no fabricated progress.");
        clock.Advance(TimeSpan.FromSeconds(31)); var reopened = RangeStore.Reopen(directory, plan); var newService = new ControlledNative(reopened, plan);
        await new Dispatcher(reopened, plan, newService, clock).RunAsync(token);
        Check(reopened.Read().Status == "Completed" && reopened.Read().Calls == 1 && newService.Started.Count == 0 && newService.Recovered == 1,
            "Fresh store/service recovers exact durable answer/envelope without another logical dispatch or budget.");
        var differentPlan = new PinnedPlan(plan.Definition with { SyntheticConclusionCharacters = 513 }, plan.Texts);
        try { RangeStore.Reopen(directory, differentPlan); throw new Exception("Expected changed-plan rejection."); } catch (InvalidDataException) { }

        var unfinished = RangeStore.Create(directory + "unfinished", plan, clock); var survivor = new ControlledNative(unfinished, plan);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        survivor.Handler = async (packet, ct) => { entered.TrySetResult(); await finish.Task.WaitAsync(ct); return ControlledNative.Conclusion(packet.JobId, 512); };
        using (var host = CancellationTokenSource.CreateLinkedTokenSource(token))
        {
            var oldHost = new Dispatcher(unfinished, plan, survivor, clock).RunAsync(host.Token); await entered.Task.WaitAsync(token); host.Cancel();
            try { await oldHost; throw new Exception("Expected host cancellation."); } catch (OperationCanceledException) when (host.IsCancellationRequested) { }
        }
        Check(survivor.Active == 1, "Host restart preserves independent in-flight service, not a user interrupt.");
        clock.Advance(TimeSpan.FromSeconds(31)); var unfinishedReopen = RangeStore.Reopen(directory + "unfinished", plan);
        var recoveredHost = new Dispatcher(unfinishedReopen, plan, survivor, clock).RunAsync(token);
        await Until(() => survivor.Attached == 1, token); finish.TrySetResult(); await recoveredHost;
        Check(unfinishedReopen.Read().Status == "Completed" && unfinishedReopen.Read().Calls == 1 && survivor.Started.Count == 1, "In-flight exact-envelope reattachment does not double-dispatch.");

        var ambiguous = RangeStore.Create(directory + "unknown", plan, clock); _ = ambiguous.Claim(clock); clock.Advance(TimeSpan.FromSeconds(31));
        var unknownService = new ControlledNative(ambiguous, plan);
        await new Dispatcher(ambiguous, plan, unknownService, clock).RunAsync(token);
        Check(ambiguous.Read().Status == "Paused" && ambiguous.Read().Completed == 0 && ambiguous.Read().Calls == 1 && unknownService.Started.Count == 0,
            "Unknown external outcome pauses without a duplicate model dispatch.");

        var fenced = RangeStore.Create(directory + "fences", plan, clock); var oldLease = fenced.Claim(clock)!;
        clock.Advance(TimeSpan.FromSeconds(31)); var newLease = fenced.Claim(clock)!;
        Check(oldLease.Envelope == newLease.Envelope && oldLease.Owner != newLease.Owner && !newLease.NewCall && fenced.Read().Calls == 1, "Lease recovery keeps envelope and charge.");
        var reply = new Reply(newLease.BindingHash, ControlledNative.Conclusion(1, 512));
        Check(!fenced.Complete(oldLease, reply, clock) && fenced.Complete(newLease, reply, clock) && !fenced.Complete(newLease, reply, clock), "Old lease and duplicate results never advance coverage.");

        var paused = RangeStore.Create(directory + "late", plan, clock); var late = paused.Claim(clock)!;
        paused.Pause(); paused.FinishPause(); paused.SaveAnswer(late.Envelope, new(late.BindingHash, "Late old answer")); paused.Resume(clock);
        var fresh = paused.Claim(clock)!; Check(fresh.Envelope != late.Envelope && fresh.Attempt == late.Attempt + 1, "Manual pause creates a new attempt; arbitrary late answer not resurrected.");
        Check(!paused.Complete(late, new(late.BindingHash, "Late old answer"), clock) && paused.Read().Completed == 0, "Pause/epoch fence survives resume.");
        Check(!paused.Complete(fresh, new("FOREIGN_BINDING", "Wrong evidence"), clock) && paused.Read().Completed == 0 && paused.Read().Status == "Pausing", "Changed input binding fails closed.");
        try { plan.Input(fresh with { BindingHash = "changed" }, []); throw new Exception("Expected pin rejection."); } catch (InvalidDataException) { }
        var oversize = RangeStore.Create(directory + "oversize", plan, clock); var claim = oversize.Claim(clock)!;
        Check(!oversize.Complete(claim, new(claim.BindingHash, new string('ж', 8001)), clock) && oversize.Read().ReceivedCharacters == 0,
            "Oversized output is not silently accepted; production repair integration explicitly outside prototype.");
        Console.WriteLine("PASS prototype: persisted-answer host restart, stable envelope/budget, old lease/duplicate/user-pause/changed-pin/oversized-result fences.");
    }

    private static async Task<object> FullAsync(PinnedPlan plan, string directory, int slots, CancellationToken token)
    {
        var clock = new Clock(); var store = RangeStore.Create(directory, plan, clock, slots); var native = new ControlledNative(store, plan); var cycles = 0;
        var timer = Stopwatch.StartNew(); var perCycle = new List<int>();
        while (store.Read().Status != "Completed")
        {
            var primary = new Dispatcher(store, plan, native, clock, slots).RunAsync(token);
            // Two dispatchers/eight claimers still share FOUR persisted slots and ONE100-call budget.
            if (slots == 4) await Task.WhenAll(primary, new Dispatcher(store, plan, native, clock, slots).RunAsync(token)); else await primary;
            var state = store.Read(); perCycle.Add(state.Calls); cycles++;
            Check(state.Calls <= 100 && native.Active == 0, "Global budget/no active controlled turn after cycle.");
            if (state.Status != "Completed") { Check(state.Status == "Paused" && state.Calls == 100 && state.Reason == "Call budget", "Exactly100 shared reservations, not100per worker."); store.Resume(clock); }
        }
        var final = store.Read(); timer.Stop();
        Check(final.Completed == 578 && final.ReceivedCharacters == plan.Characters && final.ThroughCharacters == plan.Characters && native.Started.Count == 578,
            "ALL832files/25841units/39.60m characters accepted exactly once across restarts/cycles.");
        Check(native.Started.GroupBy(x => x.Envelope).All(g => g.Count() == 1) && native.Maximum == slots && cycles == 6, "No duplicate controlled call, slots and global cycles enforced.");
        var calls = native.Started.Count; await new Dispatcher(store, plan, native, clock, slots).RunAsync(token); Check(native.Started.Count == calls, "Terminal replay never redispatches.");
        Console.WriteLine($"PASS full private corpus: slots{slots},578 controlled turns,832files/25841units,6cycles100/30; wall{timer.ElapsedMilliseconds}ms (artificial delay, NOT real model speed).");
        return new { slots, dispatcherHosts = slots == 4 ? 2 : 1, competingClaimers = slots == 4 ? 8 : 1,
            state = final, logicalCalls = native.Started.Count, maxConcurrentControlled = native.Maximum, cycles, perCycle, milliseconds = timer.ElapsedMilliseconds };
    }
    private static async Task Until(Func<bool> condition, CancellationToken token) { while (!condition()) await Task.Delay(5, token); }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
