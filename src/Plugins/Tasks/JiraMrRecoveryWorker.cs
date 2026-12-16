using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace TodoGraph.TasksPlugin;

internal sealed class JiraMrRecoveryWorker(IServiceScopeFactory scopes, ILogger<JiraMrRecoveryWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                if (!scope.ServiceProvider.GetRequiredService<TaskStore>().HasBoard) continue;
                await scope.ServiceProvider.GetRequiredService<JiraMrRecoveryService>().Tick(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { log.LogWarning("MR recovery tick not confirmed: {Type}", error.GetType().Name); }
        }
    }
}
