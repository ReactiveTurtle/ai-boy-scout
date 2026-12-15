using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using ModuleContracts.Plugins;

internal sealed class ResearchConcurrencyProbe
{
    private int active;
    public int MaxActive;
    public int Conflicts;
    public void Enter()
    {
        var count = Interlocked.Increment(ref active);
        int previous;
        do { previous = MaxActive; if (count <= previous) break; } while (Interlocked.CompareExchange(ref MaxActive, count, previous) != previous);
    }
    public void Exit() => Interlocked.Decrement(ref active);
}

/// <summary>Real scoped EF/SQLite plus delayed command: catches sharing a context
/// between polling and MCP callbacks, which a singleton synchronous stub cannot.</summary>
internal sealed class ScopedResearchSettings(ProjectSettings state, ResearchConcurrencyProbe probe) : IPluginProjectSettings, IDisposable
{
    private static readonly DbCommandInterceptor Delay = new DelayCommand();
    private readonly DbContext db = new(new DbContextOptionsBuilder().UseSqlite("Data Source=:memory:").AddInterceptors(Delay).Options);
    private int active;
    public async Task<IReadOnlySet<string>> DisabledAsync(Guid id, CancellationToken token)
    {
        probe.Enter();
        if (Interlocked.Increment(ref active) != 1)
        {
            Interlocked.Increment(ref probe.Conflicts); Interlocked.Decrement(ref active); probe.Exit();
            throw new InvalidOperationException("Concurrent EF unit-of-work use by native polling and MCP callback.");
        }
        try { await db.Database.ExecuteSqlRawAsync("SELECT 1", token); return await state.DisabledAsync(id, token); }
        finally { Interlocked.Decrement(ref active); probe.Exit(); }
    }
    public Task SetEnabledAsync(Guid id, string pluginId, bool enabled, CancellationToken token) => state.SetEnabledAsync(id, pluginId, enabled, token);
    public void Dispose() => db.Dispose();
    private sealed class DelayCommand : DbCommandInterceptor
    {
        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(DbCommand command, CommandEventData data, InterceptionResult<int> result, CancellationToken token = default)
        { await Task.Delay(150, token); return result; }
    }
}
