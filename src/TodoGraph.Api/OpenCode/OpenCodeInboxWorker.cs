using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace TodoGraph.Api.OpenCode;

public sealed class OpenCodeInboxWorker(
    IOpenCodeSessionClient openCode,
    OpenCodeInboxState state,
    IServiceScopeFactory scopeFactory,
    ILogger<OpenCodeInboxWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var retryDelay = TimeSpan.FromSeconds(1);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await foreach (var eventType in openCode.ListenForInboxEventsAsync(stoppingToken))
                {
                    if (eventType == "server.connected" || IsInboxRequestEvent(eventType))
                    {
                        var pending = await ReconcileAsync(stoppingToken);
                        retryDelay = TimeSpan.FromSeconds(1);
                        logger.LogDebug("Reconciled {RequestCount} pending OpenCode Inbox requests after {EventType}.", pending.Count, eventType);
                    }
                }

                if (!stoppingToken.IsCancellationRequested)
                    throw new IOException("The OpenCode global event stream ended.");
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception) when (!stoppingToken.IsCancellationRequested)
            {
                state.MarkDisconnected();
                logger.LogWarning(exception, "OpenCode Inbox event stream disconnected; reconnecting after {RetryDelay}.", retryDelay);
                try
                {
                    await Task.Delay(retryDelay, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                retryDelay = TimeSpan.FromSeconds(Math.Min(retryDelay.TotalSeconds * 2, 30));
            }
        }
    }

    private static bool IsInboxRequestEvent(string eventType) => eventType is
        "permission.asked" or "permission.replied" or
        "permission.v2.asked" or "permission.v2.replied" or
        "question.asked" or "question.replied" or "question.rejected" or
        "question.v2.asked" or "question.v2.replied" or "question.v2.rejected" or
        "form.created" or "form.replied" or "form.cancelled" or "session.deleted";

    private async Task<IReadOnlyList<OpenCodeInboxItem>> ReconcileAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        return await scope.ServiceProvider
            .GetRequiredService<OpenCodeInboxCoordinator>()
            .RefreshAsync(cancellationToken, fromEventStream: true);
    }
}
