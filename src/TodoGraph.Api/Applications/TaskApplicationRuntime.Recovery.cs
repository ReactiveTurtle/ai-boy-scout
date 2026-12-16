namespace TodoGraph.Api.Applications;

public sealed partial class TaskApplicationRuntime
{
    internal IDisposable BeginRecovery(ApplicationLaunchAttempt attempt)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            DemandNoCommandDispatch(attempt.Key.ProjectId);
            DemandAbandoned(attempt);
            if (commandDispatches.Count >= 32) throw new InvalidOperationException("Лимит адресных операций достигнут; сверка не началась.");
            commandDispatches.Add(attempt.Key.ProjectId, attempt.Key.Id);
            return new CommandDispatchLease(this, attempt.Key.ProjectId, attempt.Key.Id);
        }
    }

    private void DemandAbandoned(ApplicationLaunchAttempt attempt)
    {
        if (attempt.OwnedByCurrentRuntime || attempt.State is "Completed" or "Cancelled")
            throw new InvalidOperationException("Сверка предназначена только для незавершённой попытки прежнего runtime, не для остановки текущего запуска.");
        if (!instances.TryGetValue(attempt.Key.TaskId, out var instance)) return;
        if (instance.ProjectId != attempt.Key.ProjectId || !WorktreeApplicationAddress.Same(instance.WorktreePath, attempt.Intent.Services[0].WorktreePath))
            throw new InvalidOperationException("Локальный контекст не соответствует исходной попытке.");
        var launch = attempt.Intent.Services[0].ComponentName is { } component ? instance.ComponentLaunches?.GetValueOrDefault(component) : instance.Launch;
        if (launch?.Pending == true || launch?.Attempt?.OwnedByCurrentRuntime == true || instance.Services.Any(service => service.Id == attempt.Key.Id && service.HasHandle) ||
            attempt.Intent.Services[0].ComponentName is null && instance.Services.Any(service => service.HasHandle))
            throw new InvalidOperationException("Host ещё владеет исполнением или handle исходного запуска. Recovery ничего не останавливает.");
    }

    internal void ObserveRecoveryCompletion(ApplicationLaunchAttempt attempt)
    {
        lock (gate)
        {
            if (!instances.TryGetValue(attempt.Key.TaskId, out var instance) || instance.ProjectId != attempt.Key.ProjectId) return;
            var component = attempt.Intent.Services[0].ComponentName;
            var launch = component is null ? instance.Launch : instance.ComponentLaunches?.GetValueOrDefault(component);
            if (launch?.Attempt?.Key.Id != attempt.Key.Id) return;
            var services = instance.Services.Where(service => component is null || service.Id == attempt.Key.Id).ToArray();
            if (services.Any(service => service.HasHandle) || launch.Pending || launch.Attempt.OwnedByCurrentRuntime)
                throw new InvalidOperationException("Изменился владелец локального handle; история закрыта, но локальная проекция требует проверки.");
            launch.Attempt = attempt; launch.Closed = true; launch.Waiting = false; launch.Error = null;
            for (var index = 0; index < instance.Services.Length; index++)
                if (component is null || instance.Services[index].Id == attempt.Key.Id) instance.Services[index] = instance.Services[index] with { Error = null };
            // No Stop/Dispose, handle adoption, process inspection or new callback.
        }
    }
}
