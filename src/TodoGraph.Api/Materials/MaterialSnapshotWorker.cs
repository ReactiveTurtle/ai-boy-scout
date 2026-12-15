namespace TodoGraph.Api.Materials;

public sealed class MaterialSnapshotWorker(IServiceScopeFactory scopes, MaterialSnapshotStore store,
    ILogger<MaterialSnapshotWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await ProcessPendingAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogWarning(error, "Material snapshot worker will retry; original sessions remain untouched."); }
            try { await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
    public async Task ProcessPendingAsync(CancellationToken ct)
    {
        foreach (var job in await store.PendingAsync(ct))
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<MaterialSnapshotCollector>().CollectAsync(job, ct);
        }
    }
}
