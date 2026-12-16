using TodoGraph.Domain.Projects;

namespace TodoGraph.Api.Applications;

public sealed partial class TaskApplicationRuntime
{
    // Same instances dictionary and handles as the task routes. No worktree runtime registry.
    public (Guid OwnerId, Guid InstanceId)? ActiveAtWorktree(Guid projectId, string directory)
    {
        lock (gate)
        {
            var item = instances.SingleOrDefault(item => item.Value.ProjectId == projectId &&
                WorktreeApplicationAddress.Same(item.Value.WorktreePath, directory) && HoldsAdmission(item.Value));
            return item.Value is null ? null : (item.Key, item.Value.Id);
        }
    }
    public TaskApplicationStatus PreviewWorktree(Project project, string directory)
    {
        lock (gate) return Snapshot(project, null, directory);
    }
    public async Task<TaskApplicationStatus> StopAtWorktreeAsync(Project project, IProcessWorkContext owner, string directory,
        Guid expectedInstanceId, CancellationToken token)
    {
        Instance instance;
        lock (gate)
        {
            if (!instances.TryGetValue(owner.Id, out instance!) || instance.ProjectId != project.Id ||
                instance.Id != expectedInstanceId || !WorktreeApplicationAddress.Same(instance.WorktreePath, directory))
                throw new InvalidOperationException("Экземпляр worktree изменился. Перечитайте статус; другой запуск не остановлен.");
            if (instance.Launch is null && instance.ComponentLaunches is null) foreach (var service in instance.Services) service.Stop();
        }
        if (instance.Launch is not null) await StopProvider(instance, token);
        if (instance.ComponentLaunches is not null) await StopAllComponents(instance, token);
        return await GetApplicationAsync(project, owner, directory, token);
    }
    private Guid? OtherWorktreeOwner(Guid projectId, Guid ownerId, string? directory) => string.IsNullOrWhiteSpace(directory) ? null
        : instances.Where(item => item.Key != ownerId && item.Value.ProjectId == projectId &&
            WorktreeApplicationAddress.Same(item.Value.WorktreePath, directory) && HoldsAdmission(item.Value)).Select(item => (Guid?)item.Key).FirstOrDefault();
    private void EnsureWorktreeAvailable(Guid projectId, Guid ownerId, string? directory)
    {
        DemandNoCommandDispatch(projectId);
        if (OtherWorktreeOwner(projectId, ownerId, directory) is not null)
            throw new InvalidOperationException("Worktree занят другим управляемым экземпляром/попыткой. Откройте его статус; task/worktree пути не создают два запуска.");
    }
}
