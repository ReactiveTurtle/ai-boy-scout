namespace TodoGraph.Api.Applications;

internal sealed class ApplicationLaunchRecoveryWorker(ApplicationLaunchRecovery recovery, ILogger<ApplicationLaunchRecoveryWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        do
        {
            try { await recovery.SynchronizeAsync(stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogWarning(error, "Addressed launch recovery synchronization failed; no automatic native command is issued."); }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
