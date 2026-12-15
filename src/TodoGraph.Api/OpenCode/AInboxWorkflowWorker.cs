using ModuleContracts.Inbox;

namespace TodoGraph.Api.OpenCode;

public sealed class AInboxWorkflowWorker(IServiceScopeFactory scopes, ILogger<AInboxWorkflowWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var failed = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                if (scope.ServiceProvider.GetService<IInboxChoiceRequests>() is { } choices)
                    await ActivatorUtilities.CreateInstance<AInboxRouteBridge>(scope.ServiceProvider, choices).SynchronizeAsync(stoppingToken);
                if (scope.ServiceProvider.GetService<IInboxTextRequests>() is { } client)
                {
                    var bridge = ActivatorUtilities.CreateInstance<AInboxWorkflowBridge>(scope.ServiceProvider, client);
                    await bridge.SynchronizeAsync(stoppingToken);
                }
                failed = false;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                // Do not log HttpRequestException URL, source question, key or user answer.
                if (!failed) logger.LogWarning("AInbox workflow synchronization paused ({ErrorType}); requests and receipts will be retried.", error.GetType().Name);
                failed = true;
            }
            try { await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
}
