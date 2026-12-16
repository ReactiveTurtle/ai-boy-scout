using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace TodoGraph.TasksPlugin;

internal sealed class SearchAdmission : IDisposable
{
    private readonly SemaphoreSlim slot = new(1, 1);
    private readonly object sync = new();
    private Guid? active;
    private CancellationTokenSource? cancellation;
    // Explicit terminal-task actions are generation-local: a host restart must
    // not silently restore permission to resume an old terminal-task search.
    private readonly Dictionary<Guid, string> manualTerminal = new();
    internal void AllowManualTerminal(Guid id, string status)
    {
        lock (sync)
        {
            if (!manualTerminal.ContainsKey(id) && manualTerminal.Count >= 9) throw new InvalidOperationException("Достигнут предел ручных поисков: один активный и до восьми ожидающих.");
            manualTerminal[id] = status;
        }
    }
    internal bool AllowsTerminal(Guid id, string status) { lock (sync) return manualTerminal.GetValueOrDefault(id) == status; }
    internal void ForgetTerminal(Guid id) { lock (sync) manualTerminal.Remove(id); }
    internal IDisposable? TryEnter(CancellationToken token)
    { token.ThrowIfCancellationRequested(); return slot.Wait(0) ? new Lease(slot) : null; }
    internal void SetActive(Guid id, CancellationTokenSource source) { lock (sync) { active = id; cancellation = source; } }
    internal void Cancel(Guid id) { lock (sync) { if (active == id) cancellation?.Cancel(); } }
    internal void ClearActive() { lock (sync) { if (active is { } id) manualTerminal.Remove(id); active = null; cancellation = null; } }
    public void Dispose() { lock (sync) manualTerminal.Clear(); slot.Dispose(); }
    private sealed class Lease(SemaphoreSlim semaphore) : IDisposable
    { private SemaphoreSlim? current = semaphore; public void Dispose() => Interlocked.Exchange(ref current, null)?.Release(); }
}
internal sealed class WorktreeSearchWorker(IServiceScopeFactory scopes, ILogger<WorktreeSearchWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var store = scope.ServiceProvider.GetRequiredService<TaskStore>();
                if (store.HasBoard) await scope.ServiceProvider.GetRequiredService<WorktreeSearchService>().Tick(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception) { logger.LogWarning("Очередь поиска worktree недоступна; сохранённые запросы не заменены пустым состоянием."); }
            try { await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
}
