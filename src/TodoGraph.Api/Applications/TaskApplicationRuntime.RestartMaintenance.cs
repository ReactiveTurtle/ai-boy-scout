namespace TodoGraph.Api.Applications;

public sealed partial class TaskApplicationRuntime
{
    private Guid restartMaintenance;
    // Same root gate as every existing launch/profile/binding/mutation admission. New projects
    // are blocked too; snapshot project membership is not relied on as the future start fence.
    public IDisposable BeginRestartMaintenance(Guid operationId, IReadOnlyCollection<Guid> projectIds)
    {
        if (operationId == Guid.Empty || projectIds.Count > 4096) throw new ArgumentException("Требуется исходный UUID restart и ограниченный полный каталог проектов.");
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (restartMaintenance != Guid.Empty) throw new InvalidOperationException("Уже подготовлено обслуживание запусков. Сверьте его исходный адрес.");
            foreach (var id in projectIds.Concat(instances.Values.Select(instance => instance.ProjectId)).Concat(commandDispatches.Keys).Distinct())
                EnsureProjectStopped(id);
            restartMaintenance = operationId;
            return new RestartMaintenanceLease(this, operationId);
        }
    }
    private sealed class RestartMaintenanceLease(TaskApplicationRuntime runtime, Guid operationId) : IDisposable
    {
        private TaskApplicationRuntime? owner = runtime;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref owner, null) is not { } current) return;
            lock (current.gate) if (current.restartMaintenance == operationId) current.restartMaintenance = Guid.Empty;
        }
    }
}
