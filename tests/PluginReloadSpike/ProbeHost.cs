using System.Collections.Concurrent;
using PluginReloadProbe;

namespace PluginReloadSpike;

internal sealed class ProbeHost(string coreId, string dataDirectory) : IProbeHost
{
    private readonly ConcurrentDictionary<string, ProbeGate> gates = new();
    private readonly ConcurrentQueue<(string Action, string Version)> events = new();
    public string CoreId => coreId;
    public string DataDirectory => dataDirectory;
    public void Record(string action, string version) => events.Enqueue((action, version));
    public int Count(string action, string version) => events.Count(item => item == (action, version));
    public ProbeGate Block(string key)
    {
        var gate = new ProbeGate();
        gates.AddOrUpdate(key, gate, (_, previous) => previous.Released.Task.IsCompleted
            ? gate : throw new InvalidOperationException("Gate already active: " + key));
        return gate;
    }
    public Task WaitAsync(string key, CancellationToken token)
    {
        if (!gates.TryGetValue(key, out var gate)) return Task.CompletedTask;
        gate.Entered.TrySetResult();
        return gate.Released.Task.WaitAsync(token);
    }
    public void ReleaseAll() { foreach (var gate in gates.Values) gate.Released.TrySetResult(); }
}

internal sealed class ProbeGate
{
    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Released { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}
