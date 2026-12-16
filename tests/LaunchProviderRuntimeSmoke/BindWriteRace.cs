using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

/// <summary>Адресная пауза реального SQLite UPDATE fixture, без production test hooks.</summary>
internal sealed class BindWriteRace : DbCommandInterceptor, IDisposable
{
    internal bool Armed { get; set; }
    internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ManualResetEventSlim release = new();
    private int claimed;
    public override InterceptionResult<int> NonQueryExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<int> result)
    {
        var write = command.CommandText.Split("WHERE", StringSplitOptions.None)[0];
        if (Armed && write.StartsWith("UPDATE", StringComparison.Ordinal) && write.Contains("\"PluginId\"", StringComparison.Ordinal) && Interlocked.CompareExchange(ref claimed, 1, 0) == 0)
        {
            Entered.TrySetResult();
            if (!release.Wait(TimeSpan.FromSeconds(25))) throw new TimeoutException("Own rebind UPDATE was not released.");
        }
        return result;
    }
    internal void Release() => release.Set();
    public void Dispose() => release.Dispose();
}
