using TodoGraph.Application.Processes;

namespace TodoGraph.Api.OpenCode;

// All parallel evidence jobs share one scoped repository/DbContext: serialize checkpoint writes.
internal sealed class ProcessRefreshProgressTracker(ProcessRefreshProgressDto? saved,
    Func<ProcessRefreshProgressDto, Task> persist) : IDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private ProcessRefreshProgressDto current = saved is null
        ? new("Preparing", 0, false, false, [])
        : saved with { Parts = saved.Parts.Select(part => part with { Active = false }).ToArray() };

    public Task PlanAsync(string phase, int round, IReadOnlyList<string> keys) => ChangeAsync(progress =>
    {
        var existing = progress.Parts.Select(part => part.Key).ToHashSet();
        return progress with { Phase = phase, Round = round,
            Parts = progress.Parts.Concat(keys.Where(key => !existing.Contains(key))
                .Select(key => new ProcessRefreshPartProgressDto(key, phase, round, null, false, false))).ToArray() };
    });

    public Task MainSessionAsync() => ChangeAsync(progress => progress with { MainSessionCreated = true });
    public Task DecisionAsync() => ChangeAsync(progress => progress with { Phase = "Decision", Round = 0, TotalsFinal = true });
    public Task StartAsync(string key, string session) => PartAsync(key, part => part with { SessionId = session, Active = !part.Completed });
    public Task CompleteAsync(string key) => PartAsync(key, part => part with { Completed = true, Active = false });

    private Task PartAsync(string key, Func<ProcessRefreshPartProgressDto, ProcessRefreshPartProgressDto> change) =>
        ChangeAsync(progress => progress with { Parts = progress.Parts.Select(part => part.Key == key ? change(part) : part).ToArray() });

    private async Task ChangeAsync(Func<ProcessRefreshProgressDto, ProcessRefreshProgressDto> change)
    {
        await gate.WaitAsync();
        try
        {
            var next = change(current);
            await persist(next);
            current = next;
        }
        finally { gate.Release(); }
    }

    public void Dispose() => gate.Dispose();
}
