using TodoGraph.Domain.Projects;

namespace TodoGraph.Api.Applications;

public sealed partial class TaskApplicationRuntime
{
    internal sealed record ReadinessScope(Guid ProjectId, Guid TaskId, Guid InstanceId, string ProfileVersion, string Directory);
    internal sealed record ReadinessTarget(ReadinessScope Scope, Guid ServiceId, ApplicationHttpCheck Check);

    internal ReadinessScope CaptureReadiness(Project project, ProjectTask task, string? directory, CheckApplicationReadiness request)
    {
        lock (gate)
        {
            if (!instances.TryGetValue(task.Id, out var instance) || instance.ProjectId != project.Id || instance.Id != request.ExpectedInstanceId || !IsAlive(instance) ||
                directory is null || !instance.WorktreePath.Equals(Path.GetFullPath(directory), StringComparison.OrdinalIgnoreCase) ||
                instance.ProfileVersion != request.ExpectedProfileVersion || profiles.Read(project).Version != request.ExpectedProfileVersion)
                throw new InvalidOperationException("Управляемый экземпляр, worktree или профиль изменились. Обновите статус перед HTTP-проверкой.");
            return new(project.Id, task.Id, instance.Id, instance.ProfileVersion, instance.WorktreePath);
        }
    }
    internal ReadinessTarget? ReadinessTargetFor(ReadinessScope scope, ApplicationHttpCheck check)
    {
        lock (gate)
        {
            if (!Current(scope)) throw new InvalidOperationException("Экземпляр изменился.");
            var instance = instances[scope.TaskId];
            if (check.Component is not null && !(instance.SelectedComponents ?? []).Contains(check.Component, StringComparer.OrdinalIgnoreCase)) return null;
            var service = instance.Services.SingleOrDefault(item => item.Profile.Name.Equals(check.Service, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException("Сервис не принадлежит этому экземпляру.");
            return new(scope, service.Id, check);
        }
    }
    internal bool ReadinessCurrent(Project project, ReadinessScope scope)
    {
        lock (gate) return Current(scope) && profiles.Read(project).Version == scope.ProfileVersion;
    }
    private bool Current(ReadinessScope scope) => instances.TryGetValue(scope.TaskId, out var instance) && instance.Id == scope.InstanceId &&
        instance.ProjectId == scope.ProjectId && instance.ProfileVersion == scope.ProfileVersion && instance.WorktreePath == scope.Directory && IsAlive(instance);

    internal bool ReadinessOwnsPort(ReadinessTarget target)
    {
        lock (gate)
        {
            if (!Current(target.Scope)) return false;
            var service = instances[target.Scope.TaskId].Services.SingleOrDefault(item => item.Id == target.ServiceId);
            if (service is null || service.Read() is { Stopped: true } or { Error: not null }) return false;
            var ids = service.ProcessIds();
            var owners = WindowsTcpListeners.Read([target.Check.Port]).GetValueOrDefault(target.Check.Port) ?? [];
            return owners.Length > 0 && owners.All(owner => ids.Contains(owner.Pid));
        }
    }
}
