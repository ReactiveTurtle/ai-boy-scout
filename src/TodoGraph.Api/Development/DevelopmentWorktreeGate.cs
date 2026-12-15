using System.Collections.Concurrent;

namespace TodoGraph.Api.Development;

/// <summary>Serializes this host's Stage/assignment work at a directory address. Not a filesystem sandbox.</summary>
public sealed class DevelopmentWorktreeGate
{
    private readonly ConcurrentDictionary<string, SemaphoreSlim> gates = new(
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    public static string Address(string directory) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
    public static bool Same(string left, string right) => string.Equals(Address(left), Address(right),
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    public IDisposable? TryEnter(string directory)
    {
        var gate = gates.GetOrAdd(Address(directory), _ => new SemaphoreSlim(1, 1));
        return gate.Wait(0) ? new Lease(gate) : null;
    }

    private sealed class Lease(SemaphoreSlim gate) : IDisposable
    {
        private SemaphoreSlim? held = gate;
        public void Dispose() => Interlocked.Exchange(ref held, null)?.Release();
    }
}
