using TodoGraph.Domain.Projects;

namespace TodoGraph.Api.Applications;

public sealed partial class TaskApplicationRuntime
{
    // Short host-owned dispatch scopes only: no process, Job, native state or launch registry.
    private readonly Dictionary<Guid, Guid> commandDispatches = [];

    /// <summary>Host-internal preparation seam. The host dispatcher, not a plugin, owns this
    /// scope until its bounded call completes. Releasing it never sends Stop or closes a launch.</summary>
    public IDisposable BeginCommandDispatch(Project project, Guid requestId, string pluginId,
        string expectedProfileVersion, long expectedBindingRevision, CancellationToken token)
        => BeginCommandDispatch(project, requestId, pluginId, expectedProfileVersion, expectedBindingRevision, null, token);

    public IDisposable BeginCommandDispatch(Project project, Guid requestId, string pluginId,
        string expectedProfileVersion, long expectedBindingRevision, string? worktreeGuardContract, CancellationToken token)
    {
        if (requestId == Guid.Empty || !ApplicationLaunchBindings.ValidId(pluginId) ||
            string.IsNullOrWhiteSpace(expectedProfileVersion) || expectedBindingRevision < 1)
            throw new ArgumentException("Передайте исходный UUID, выбранный плагин и ожидаемые версии профиля/привязки.");
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this); token.ThrowIfCancellationRequested();
            EnsureProjectStopped(project.Id);
            if (commandDispatches.Count >= 32)
                throw new InvalidOperationException("Достигнут лимит 32 передач команд. Уже запущенные приложения не затронуты; команда не передана.");
            if (profiles.Read(project).Version != expectedProfileVersion ||
                launchBindings?.Read(project.Id) is not { } binding || binding.PluginId != pluginId || binding.Revision != expectedBindingRevision)
                throw new InvalidOperationException("Профиль или привязка запуска изменились. Команда не передана; перечитайте актуальный контекст.");
            if (binding.WorktreeGuardContract is not null && binding.WorktreeGuardContract != worktreeGuardContract)
                throw new InvalidOperationException("Выбранный владелец больше не объявляет обязательный guard. Восстановите совместимый пакет; требование защиты и исходный UUID сохранены.");
            if (worktreeGuardContract is not null)
                launchBindings.RequireWorktreeGuard(project.Id, pluginId, expectedBindingRevision, project.FullPath, worktreeGuardContract);
            commandDispatches.Add(project.Id, requestId);
            return new CommandDispatchLease(this, project.Id, requestId);
        }
    }

    private void DemandNoCommandDispatch(Guid projectId)
    {
        if (restartMaintenance != Guid.Empty)
            throw new InvalidOperationException("Подготовлено обслуживание TodoGraph. Новые запуски и изменения профиля временно запрещены; дождитесь завершения либо адресной отмены обслуживания.");
        if (commandDispatches.ContainsKey(projectId))
            throw new InvalidOperationException("У проекта выполняется защищённая операция с worktree или команда запуска. Дождитесь её исхода; профиль, привязка и прежний запуск не изменены.");
    }

    // Same project gate as command/legacy/profile/binding admission, not a second registry.
    public (ApplicationLaunchBinding Binding, IDisposable Scope) BeginWorktreeMutation(Project project, Guid requestId, CancellationToken token)
    {
        if (requestId == Guid.Empty) throw new ArgumentException("Требуется исходный UUID mutation.");
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this); token.ThrowIfCancellationRequested();
            EnsureProjectStopped(project.Id);
            if (commandDispatches.Count >= 32) throw new InvalidOperationException("Достигнут лимит32 защищённых операций проектов; изменение worktree не началось.");
            var binding = (launchBindings ?? throw new InvalidOperationException("Хранилище обязательной защиты недоступно.")).Read(project.Id);
            commandDispatches.Add(project.Id, requestId);
            return (binding, new CommandDispatchLease(this, project.Id, requestId));
        }
    }

    private sealed class CommandDispatchLease(TaskApplicationRuntime runtime, Guid projectId, Guid requestId) : IDisposable
    {
        private TaskApplicationRuntime? owner = runtime;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref owner, null) is not { } current) return;
            lock (current.gate)
            {
                if (current.commandDispatches.GetValueOrDefault(projectId) == requestId)
                    current.commandDispatches.Remove(projectId);
            }
        }
    }
}
