using TodoGraph.Application.Processes;
using TodoGraph.Domain.Processes;

namespace TodoGraph.Api.OpenCode;

public sealed class ProcessRunStopper(
    ProcessRunHandler runs,
    ProcessRunCancellation cancellation,
    IOpenCodeSessionClient openCode,
    OpenCodeInboxState inbox,
    ILogger<ProcessRunStopper> logger)
{
    public async Task<ProcessRunDto?> StopAsync(Guid projectId, Guid taskId, CancellationToken requestToken)
    {
        var current = await runs.GetAsync(projectId, taskId, requestToken);
        if (current is null || current.Status == ProcessRunStatus.Stopped) return current;
        if (current.Status is ProcessRunStatus.Completed or ProcessRunStatus.Superseded)
            throw new InvalidOperationException("A finished ProcessRun cannot be stopped.");

        // Quiesce local writers before capturing the stop state/log sequence. The registry also rejects new operations.
        // A result already being committed must finish or roll back before the stop intent is saved.
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var operations = cancellation.Cancel(taskId);
        var locallyFinished = true;
        try { await Task.WhenAll(operations.Select(operation => operation.Finished)).WaitAsync(timeout.Token); }
        catch (OperationCanceledException) { locallyFinished = false; }

        // After accepting the action, finish its durable intent even if the browser disconnects.
        var target = await runs.RequestStopAsync(projectId, taskId, CancellationToken.None);
        if (target is null || target.Run.Status == ProcessRunStatus.Stopped) return target?.Run;

        inbox.TryGetConnectedSnapshot(out var pending);
        foreach (var item in pending.Where(item => item.WorkOwnerId == taskId)) inbox.Resolve(item.Id);

        try
        {
            if (!locallyFinished) throw new OperationCanceledException("The task's local operation has not finished stopping.");
            var sessions = operations.SelectMany(operation => operation.Sessions).ToHashSet();
            if (target.SessionId is not null) sessions.Add((target.SessionId, target.ProjectDirectory));
            foreach (var session in sessions)
                await openCode.AbortSessionAsync(session.SessionId, session.Directory, timeout.Token);
            await openCode.AbortReviewSessionsAsync(taskId, target.ProjectDirectory, timeout.Token);

            return await runs.RecordStopResultAsync(projectId, taskId, null, CancellationToken.None);
        }
        catch (ProcessRunStoppedException)
        {
            return await runs.GetAsync(projectId, taskId, CancellationToken.None);
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or InvalidOperationException)
        {
            logger.LogWarning(exception, "Could not finish stopping ProjectTask {ProjectTaskId}.", taskId);
            return await runs.RecordStopResultAsync(projectId, taskId,
                "Не удалось подтвердить прерывание текущей работы OpenCode. Новые этапы отключены. Повторите остановку.",
                CancellationToken.None);
        }
    }
}
