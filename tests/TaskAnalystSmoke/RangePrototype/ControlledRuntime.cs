using System.Collections.Concurrent;

namespace RangePrototype;

/// <summary>Fake external service surviving dispatcher restart. Not OpenCode; no HTTP/model tools exist.</summary>
sealed class ControlledNative(RangeStore store, PinnedPlan plan)
{
    private sealed record Turn(CancellationTokenSource Stop, Lazy<Task<Reply>> Work);
    private readonly ConcurrentDictionary<string, Turn> turns = new();
    public readonly ConcurrentQueue<(int Job, string Envelope)> Started = new();
    public Func<Packet, CancellationToken, Task<string>>? Handler;
    public Action? AfterSave;
    private int active, maximum, recovered, attached;
    public int Active => Volatile.Read(ref active);
    public int Maximum => Volatile.Read(ref maximum);
    public int Recovered => Volatile.Read(ref recovered);
    public int Attached => Volatile.Read(ref attached);
    public async Task<Reply> AnswerAsync(Packet input, bool newCall, CancellationToken host)
    {
        host.ThrowIfCancellationRequested();
        if (store.Answer(input.Envelope) is { } saved) { Interlocked.Increment(ref recovered); return saved; }
        if (turns.ContainsKey(input.Envelope)) Interlocked.Increment(ref attached);
        else if (!newCall) throw new InvalidOperationException("Unknown pending external turn; do not issue a duplicate call.");
        var turn = turns.GetOrAdd(input.Envelope, _ =>
        {
            var stop = new CancellationTokenSource();
            return new(stop, new(() => ExecuteAsync(input, stop.Token), LazyThreadSafetyMode.ExecutionAndPublication));
        });
        return await turn.Work.Value.WaitAsync(host); // Host shutdown does NOT interrupt the independent service.
    }
    private async Task<Reply> ExecuteAsync(Packet input, CancellationToken stop)
    {
        Started.Enqueue((input.JobId, input.Envelope)); var current = Interlocked.Increment(ref active);
        int prior; do { prior = maximum; if (current <= prior) break; } while (Interlocked.CompareExchange(ref maximum, current, prior) != prior);
        try
        {
            PinnedPlan.Check(input.Mode == "CONTROLLED_RANGE_PROTOTYPE_DATA_NOT_AUTHORITY", "No evidence instructions treated as authority.");
            var conclusion = Handler == null ? await Default(input, stop) : await Handler(input, stop);
            var reply = new Reply(input.BindingHash, conclusion); store.SaveAnswer(input.Envelope, reply); AfterSave?.Invoke(); return reply;
        }
        finally { Interlocked.Decrement(ref active); }
    }
    private async Task<string> Default(Packet input, CancellationToken stop)
    {
        await Task.Delay(25 + input.JobId % 4 * 3, stop);
        return Conclusion(input.JobId, plan.Definition.SyntheticConclusionCharacters);
    }
    public static string Conclusion(int id, int length)
    {
        var prefix = $"CONTROLLED fake receipt #{id}; source data retained, NOT model findings. ";
        return prefix + new string('д', Math.Max(0, length - prefix.Length));
    }
    public async Task DrainAsync()
    {
        foreach (var turn in turns.Values.Where(t => t.Work.IsValueCreated))
            try { await turn.Work.Value; } catch (OperationCanceledException) { }
    }
    public async Task InterruptAllAsync()
    {
        foreach (var turn in turns.Values) turn.Stop.Cancel();
        await DrainAsync();
    }
}

sealed class Dispatcher(RangeStore store, PinnedPlan plan, ControlledNative native, Clock clock, int slots = 4)
{
    public async Task RunAsync(CancellationToken host)
    {
        using var local = CancellationTokenSource.CreateLinkedTokenSource(host);
        var workers = Enumerable.Range(0, slots).Select(_ => Task.Run(async () =>
        {
            try
            {
                while (!local.IsCancellationRequested)
                {
                    var claim = store.Claim(clock);
                    if (claim == null) { await Task.Delay(5, local.Token); continue; }
                    try
                    {
                        var packet = plan.Input(claim, store.Contexts(claim));
                        var reply = await native.AnswerAsync(packet, claim.NewCall, local.Token);
                        local.Token.ThrowIfCancellationRequested();
                        store.Complete(claim, reply, clock);
                    }
                    catch (OperationCanceledException) when (local.IsCancellationRequested) { return; }
                    catch (Exception error) when (error is InvalidDataException or InvalidOperationException)
                    { store.Pause("Controlled dispatch failed: " + error.Message); }
                }
            }
            catch (OperationCanceledException) when (local.IsCancellationRequested) { }
        }, local.Token)).ToArray();
        try
        {
            while (!host.IsCancellationRequested)
            {
                store.CheckDeadline(clock);
                var state = store.Read();
                if (state.Status == "Pausing")
                {
                    local.Cancel();
                    try { await Task.WhenAll(workers); } catch (OperationCanceledException) when (local.IsCancellationRequested) { }
                    await native.InterruptAllAsync(); store.FinishPause(); break;
                }
                if (state.Status is "Paused" or "Completed") { local.Cancel(); break; }
                await Task.Delay(15, host);
            }
        }
        finally
        {
            local.Cancel();
            try { await Task.WhenAll(workers); } catch (OperationCanceledException) when (local.IsCancellationRequested) { }
        }
        host.ThrowIfCancellationRequested();
    }
}
