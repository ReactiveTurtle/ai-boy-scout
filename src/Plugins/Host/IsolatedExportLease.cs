using Microsoft.Extensions.DependencyInjection;

namespace TodoGraph.Plugins.Host;

// A tracked slot admission, not a root registry of plugin instances. Only host-owned wrappers
// may retain private services, and only while this lease keeps the generation alive.
internal sealed class IsolatedExportLease : IAsyncDisposable
{
    private IsolatedPluginGeneration? generation;
    private AsyncServiceScope? scope;
    private Action? release;
    internal IsolatedExportLease(IsolatedPluginGeneration generation, Action release)
    { this.generation = generation; this.release = release; }
    internal T Resolve<T>() where T : notnull
    {
        ObjectDisposedException.ThrowIf(generation is null, this);
        scope ??= generation.Services.CreateAsyncScope();
        return scope.Value.ServiceProvider.GetRequiredService<T>();
    }
    public async ValueTask DisposeAsync()
    {
        var finish = Interlocked.Exchange(ref release, null);
        if (finish is null) return;
        try { if (scope is { } owned) await owned.DisposeAsync(); }
        finally { scope = null; generation = null; finish(); }
    }
}
