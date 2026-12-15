using TodoGraph.Application.Processes;

namespace TodoGraph.Api.OpenCode;

public sealed class ProcessRefreshWorker(IServiceScopeFactory scopes, ProcessRunCancellation cancellation,
    ILogger<ProcessRefreshWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await using (var scope = scopes.CreateAsyncScope())
            await scope.ServiceProvider.GetRequiredService<IProcessRefreshRepository>().RecoverInterruptedAsync(stoppingToken);
        var active = new Dictionary<long, Task>();
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    foreach (var id in active.Where(item => item.Value.IsCompleted).Select(item => item.Key).ToArray())
                    {
                        var job = active[id];
                        active.Remove(id);
                        await job;
                    }
                    await using var scope = scopes.CreateAsyncScope();
                    var queued = await scope.ServiceProvider.GetRequiredService<IProcessRefreshRepository>().ListQueuedAsync(stoppingToken);
                    foreach (var item in queued.Where(item => !active.ContainsKey(item.Id)).Take(Math.Max(0, 4 - active.Count)))
                        active[item.Id] = RunAsync(item, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
                catch (Exception error) { logger.LogWarning(error, "Could not observe process refresh queue; polling will resume."); }
                await Task.Delay(500, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally { await Task.WhenAll(active.Values); }
    }

    private async Task RunAsync(ProcessRefreshOperationDto operation, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        var repository = scope.ServiceProvider.GetRequiredService<IProcessRefreshRepository>();
        var began = false;
        try
        {
            await cancellation.ChangeAsync(operation.ProjectTaskId, async () =>
            {
                if (!await repository.TryBeginAsync(operation.Id, token)) return false;
                began = true;
                var result = await scope.ServiceProvider.GetRequiredService<ProcessRunRefresher>().RefreshAsync(operation, token);
                if (result is null) throw new InvalidOperationException("Задача или актуальный процесс больше не доступны.");
                await repository.FinishAsync(operation.Id, null, CancellationToken.None);
                return true;
            }, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested && !began) { /* Keep unstarted work queued for the next host. */ }
        catch (Exception error)
        {
            logger.LogWarning(error, "Process refresh {OperationId} failed; its task and chat are preserved.", operation.Id);
            var resumable = error is OperationCanceledException or ProcessRefreshInterruptedException ||
                error is HttpRequestException network && (network.StatusCode is null || (int)network.StatusCode >= 500 ||
                    network.StatusCode is System.Net.HttpStatusCode.RequestTimeout or System.Net.HttpStatusCode.TooManyRequests);
            var message = error is OperationCanceledException
                ? "Наблюдение за оценкой переноса прервано или превысило время ожидания. Чат и контекст сохранены; продолжите обновление в той же сессии."
                : error is HttpRequestException && resumable ? "Нет связи с OpenCode. Прежняя работа, чат и контекст оценки сохранены. Продолжите обновление после восстановления связи."
                : error.Message;
            if (resumable) await repository.InterruptAsync(operation.Id, message, CancellationToken.None);
            else await repository.FinishAsync(operation.Id, message, CancellationToken.None);
        }
    }
}
