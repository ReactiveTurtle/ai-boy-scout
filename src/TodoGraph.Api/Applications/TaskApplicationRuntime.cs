using System.Text.Json;
using Common.Processes;
using ModuleContracts.Applications;
using TodoGraph.Domain.Projects;

namespace TodoGraph.Api.Applications;

public sealed partial class TaskApplicationRuntime(ApplicationProfileStore profiles, ApplicationLaunchBindings? launchBindings = null,
    IApplicationLaunchProviders? providers = null, ApplicationLaunchAttempts? attempts = null) : IHostedService, IDisposable
{
    private sealed record Instance(Guid Id, Guid ProjectId, string WorktreePath, string ProfileVersion, bool UsesProjectLaunchLock,
        Service[] Services, string[]? SelectedComponents, ApplicationPresetOrigin? LaunchPreset)
    {
        public ProviderLaunch? Launch { get; init; }
        public Dictionary<string, ProviderLaunch>? ComponentLaunches { get; init; }
        public ApplicationLaunchComponent[]? ComponentGraph { get; init; }
        public bool StoppingComponents { get; set; }
        public Dictionary<Guid, ComponentActionRun> ActionRuns { get; } = [];
    }
    private readonly Dictionary<Guid, Instance> instances = [];
    private readonly object gate = new();
    private bool disposed;

    public ApplicationProfile GetProfile(Project project) { lock (gate) return profiles.Read(project); }

    // Internal host primitive. Public selector writes additionally validate actual enabled capability.
    // No unbind/fallback operation: disabling or losing a package cannot restore legacy launch.
    public ApplicationLaunchBinding BindLaunchProvider(Project project, string pluginId, long expectedRevision)
    {
        lock (gate)
        {
            EnsureProjectStopped(project.Id);
            return (launchBindings ?? throw new InvalidOperationException("Хранилище привязок запуска недоступно."))
                .Bind(project.Id, pluginId, expectedRevision);
        }
    }

    public ApplicationProfile SaveProfile(Project project, ApplicationProfile profile)
    {
        lock (gate)
        {
            EnsureProjectStopped(project.Id);
            return profiles.Write(project, profile);
        }
    }

    public void CheckGeneration(Project project, string expectedVersion)
    {
        lock (gate)
        {
            EnsureProjectStopped(project.Id);
            if (profiles.Read(project).Version != expectedVersion)
                throw new InvalidOperationException("Скрипты запуска проекта изменились. Обновите статус и повторите подготовку.");
        }
    }

    public ApplicationProfile SaveGeneratedProfile(Project project, string expectedVersion, ApplicationProfile profile)
    {
        lock (gate)
        {
            CheckGeneration(project, expectedVersion);
            return SaveProfile(project, profile);
        }
    }

    private void EnsureProjectStopped(Guid projectId)
    {
        DemandNoCommandDispatch(projectId);
        if (instances.Values.Any(instance => instance.ProjectId == projectId && HoldsAdmission(instance)))
            throw new ApplicationInstancesRunningException(projectId);
        if (attempts?.HasActive(projectId) == true)
            throw new InvalidOperationException("У проекта есть незавершённая сохранённая попытка запуска. Проверьте состояние исходного экземпляра; binding/профиль не изменены.");
    }

    public ApplicationRunningInstance[] RunningInstances(Guid projectId)
    {
        lock (gate)
            return instances.Where(item => item.Value.ProjectId == projectId && HoldsAdmission(item.Value))
                .Select(item => new ApplicationRunningInstance(item.Key, item.Value.WorktreePath,
                     item.Value.Services.Where(service => service.ProcessIds().Length > 0 || item.Value.Launch?.Pending == true ||
                         item.Value.ComponentLaunches?.GetValueOrDefault(service.Profile.Name)?.Pending == true).Select(service => service.Profile.Name).ToArray())).ToArray();
    }

    public TaskApplicationStatus Get(Project project, IProcessWorkContext task, string? worktreePath)
    {
        lock (gate) return Snapshot(project, task, worktreePath);
    }

    public TaskApplicationStatus Start(Project project, IProcessWorkContext task, string? worktreePath, string[]? components = null,
        string? expectedProfileVersion = null, ApplicationPresetOrigin? preset = null)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            // Before idempotency, profile migration or native process creation; protects every legacy caller.
            if (ApplicationLaunchBindings.LegacyDisabledReason(launchBindings?.Read(project.Id)) is { } disabled)
                throw new InvalidOperationException(disabled);
            if (task is RepositoryWorkspace) throw new InvalidOperationException("Для запуска из worktree выберите провайдера проекта. Legacy-запуск не является обходом.");
            EnsureWorktreeAvailable(project.Id, task.Id, worktreePath);
            var profile = profiles.Read(project);
            if (expectedProfileVersion is not null && profile.Version != expectedProfileVersion)
                throw new InvalidOperationException("Профиль запуска изменился. Обновите статус перед запуском сценария.");
            ApplicationProfileStore.Validate(profile);
            var selected = ApplicationStartComposition.Resolve(profile, components);
            // Idempotency is based on the entire job, including detached descendants.
            if (instances.TryGetValue(task.Id, out var current) && IsAlive(current))
            {
                if (preset is not null && current.LaunchPreset != preset)
                    throw new InvalidOperationException("У задачи уже запущен другой сценарий или другая его версия. Работающий экземпляр не изменён.");
                if (selected is not null && (current.ProfileVersion != profile.Version || current.SelectedComponents is null ||
                    !selected.SequenceEqual(current.SelectedComponents, StringComparer.Ordinal)))
                    throw new InvalidOperationException("У задачи уже запущен другой состав. Этот запрос не изменяет запущенные компоненты.");
                return Snapshot(project, task, worktreePath, profile);
            }
            var before = Snapshot(project, task, worktreePath, profile);
            if (!before.CanStart) throw new InvalidOperationException(before.StartDisabledReason);
            var root = Path.GetFullPath(worktreePath!);
            var directories = profile.Services.Select(service => ResolveDirectory(root, service.Directory)).ToArray();
            if (profile.Services.Any(service => service.ScriptPath is null)) profile = profiles.Write(project, profile);
            var scripts = profile.Services.Select(service => ApplicationProfileStore.GetScriptPath(project, service)).ToArray();
            var environment = new Dictionary<string, string>
            {
                ["TODOGRAPH_PROJECT_ID"] = project.Id.ToString(), ["TODOGRAPH_TASK_ID"] = task.Id.ToString(),
                ["TODOGRAPH_TASK_TITLE"] = TaskLabel(task), ["TODOGRAPH_TASK_WORKTREE"] = root,
            };
            if (selected is not null) environment["TODOGRAPH_APPLICATION_COMPONENTS"] = JsonSerializer.Serialize(selected);
            var started = new List<Service>();
            if (current is not null) foreach (var service in current.Services) service.Dispose();
            instances.Remove(task.Id);
            try
            {
                for (var index = 0; index < profile.Services.Length; index++)
                {
                    var service = profile.Services[index];
                    var command = "& '" + scripts[index].Replace("'", "''") + "'";
                    started.Add(new Service(Guid.NewGuid(), service, directories[index], new WindowsApplicationProcess(directories[index], command, environment), null));
                }
                instances[task.Id] = new Instance(Guid.NewGuid(), project.Id, root, profile.Version, profile.UsesProjectLaunchLock, started.ToArray(), selected, preset);
            }
            catch (Exception exception)
            {
                foreach (var service in started) service.Stop();
                var failedIndex = started.Count;
                for (var index = failedIndex; index < profile.Services.Length; index++)
                    started.Add(new Service(Guid.NewGuid(), profile.Services[index], directories[index], null,
                        index == failedIndex ? exception.Message : "Запуск отменён после ошибки другого сервиса."));
                instances[task.Id] = new Instance(Guid.NewGuid(), project.Id, root, profile.Version, profile.UsesProjectLaunchLock, started.ToArray(), selected, preset);
            }
            return Snapshot(project, task, worktreePath, profile);
        }
    }

    public TaskApplicationStatus Stop(Project project, IProcessWorkContext task, string? worktreePath)
    {
        lock (gate)
        {
            if (instances.TryGetValue(task.Id, out var instance) && instance.ProjectId == project.Id)
            {
                if (instance.Launch is not null) throw new InvalidOperationException("Для плагинного экземпляра используйте асинхронный Stop приложения.");
                foreach (var service in instance.Services) service.Stop();
            }
            return Snapshot(project, task, worktreePath);
        }
    }

    private TaskApplicationStatus Snapshot(Project project, IProcessWorkContext? task, string? worktreePath, ApplicationProfile? profile = null)
    {
        var binding = launchBindings?.Read(project.Id);
        var launchDisabledReason = binding?.PluginId is not null && providers is not null && attempts is not null
            ? null : ApplicationLaunchBindings.LegacyDisabledReason(binding);
        profile ??= profiles.Read(project);
        var supported = OperatingSystem.IsWindows();
        instances.TryGetValue(task?.Id ?? Guid.Empty, out var instance);
        var listeners = supported ? WindowsTcpListeners.Read(profile.Services.SelectMany(service => service.Ports)
            .Concat(instance?.Services.SelectMany(service => service.Profile.Ports) ?? [])) : [];
        // When no job is alive, a freshly edited profile is used instead of obsolete service rows.
        var alive = instance is not null && IsAlive(instance);
        var sameProfile = instance is not null && instance.ProfileVersion == profile.Version;
        var showInstance = instance is not null && (HoldsAdmission(instance) || sameProfile);
        // This is a port-preflight exception for script-owned locking, NOT a host lock or queue.
        var scriptLockOwners = profile.UsesProjectLaunchLock
            ? instances.Values.Where(owner => owner.ProjectId == project.Id && owner.UsesProjectLaunchLock)
                .SelectMany(owner => owner.Services).SelectMany(service => service.ProcessIds()).ToHashSet()
            : [];
        var services = (showInstance ? instance!.Services : profile.Services.Select(service =>
            new Service(Guid.Empty, service, service.Directory, null, null))).Select(service =>
        {
            var process = service.Read();
            var ids = process.ProcessIds;
            var ports = service.Profile.Ports.Select(port =>
            {
                var owners = listeners.GetValueOrDefault(port) ?? [];
                return new ApplicationPortStatus(port, owners.Length == 0 ? "Free" : owners.All(owner => ids.Contains(owner.Pid)) ? "Owned" : "Occupied", owners);
            }).ToArray();
            var occupied = ports.Where(port => port.State == "Occupied").ToArray();
            var waitingForScriptLock = occupied.Length > 0 && occupied.All(port => port.Owners.All(owner => scriptLockOwners.Contains(owner.Pid)));
            var state = service.Error is not null || process.Error is not null ? "Failed" : ids.Length > 0
                 ? process.Stopped ? "Stopping" : occupied.Length > 0 ? waitingForScriptLock ? "WaitingForLaunch" : "Conflict" : ports.All(port => port.State == "Owned") ? "Running" : "Starting"
                : !process.Present ? instance?.Launch?.Pending == true ? "Starting" : "NotStarted" : process.Stopped ? "Stopped" : process.ExitCode is not (null or 0) ? "Failed" : "Exited";
            return new ApplicationServiceStatus(service.Profile.Name, service.Directory, service.Profile.Command, state,
                process.Pid, ids, process.ExitCode, service.Error ?? process.Error, ports, process.Output)
                { ScriptPath = service.Profile.ScriptPath, StartedAt = showInstance ? instance?.Launch?.Attempt?.CreatedAt : null };
        }).ToArray();
        var occupiedPorts = services.SelectMany(service => service.Ports).Where(port => port.State == "Occupied").ToArray();
        var canWaitForProjectLaunch = occupiedPorts.Length > 0 && occupiedPorts.All(port => port.Owners.All(owner => scriptLockOwners.Contains(owner.Pid)));
        var reason = instance?.Launch is { Closed: false } launch ? launch.Error ?? (launch.StopRequested ? "Останавливаем попытку запуска; повтор не разрешён до завершения очистки."
            : launch.Pending ? "Плагин выполняет попытку запуска. Наблюдайте статус, не повторяйте запуск." : null) : null;
        if (instance?.ComponentLaunches is null)
            reason ??= instance?.Services.Where(service => service.HasHandle).Select(service => service.Read().Error).FirstOrDefault(error => error is not null);
        reason ??= launchDisabledReason ?? (!supported ? "Локальный запуск поддерживается только в Windows."
            : profile.Services.Length == 0 ? "Подготовьте скрипты запуска на странице проекта."
            : string.IsNullOrWhiteSpace(worktreePath) ? "У задачи ещё нет worktree. Запуск будет доступен после его создания."
            : !Directory.Exists(worktreePath) ? "Папка worktree задачи не найдена."
             : task?.IsArchived == true ? task is ProjectTask ? "Для запуска восстановите задачу из архива." : "Для запуска восстановите исходный контекст из архива."
             : OtherWorktreeOwner(project.Id, task?.Id ?? Guid.Empty, worktreePath) is not null ? "В этом worktree уже есть экземпляр или незавершённая попытка другого владельца. Откройте запуск worktree; второй экземпляр не создаётся."
             : !profile.IndependentComponents && occupiedPorts.Length > 0 && !alive && !canWaitForProjectLaunch ? "Ожидаемые порты заняты другим процессом."
            : null);
        var canStop = alive || instance?.Launch?.Pending == true || instance?.Launch is not null && instance.Services.Any(service => service.HasHandle) ||
            instance?.Launch is { Closed: false, Attempt: { State: "Reserved", OwnedByCurrentRuntime: true } };
        return new TaskApplicationStatus(profile, showInstance ? instance!.WorktreePath : worktreePath, supported,
            !alive && instance?.Launch is not { Closed: false } && reason is null, canStop, reason, services, DateTimeOffset.UtcNow)
             { ProjectId = project.Id, TaskId = task?.Id ?? Guid.Empty, TaskLabel = task is null ? Path.GetFileName(worktreePath) ?? "Worktree" : TaskLabel(task), CanWaitForProjectLaunch = canWaitForProjectLaunch,
                  SelectedComponents = showInstance ? instance!.SelectedComponents : null,
                   LaunchPreset = showInstance ? instance!.LaunchPreset : null,
                   InstanceId = alive || instance?.Launch?.Pending == true ? instance!.Id : null };
    }

    internal static string TaskLabel(IProcessWorkContext task) => task.Title ?? task.TaskNumber ?? (task is ProjectTask
        ? "Задача " + task.Id.ToString()[..8] : task.WorktreeBranch ?? "Worktree " + task.Id.ToString()[..8]);

    internal static string ResolveDirectory(string root, string relative)
    {
        var directory = Path.GetFullPath(Path.Combine(root, relative));
        if (!directory.Equals(root, StringComparison.OrdinalIgnoreCase) &&
            !directory.StartsWith(Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Рабочая папка должна находиться внутри worktree.");
        if (!Directory.Exists(directory)) throw new ArgumentException($"Рабочая папка не найдена: {directory}");
        return directory;
    }

    private static bool IsAlive(Instance instance) => instance.Services.Any(service => service.ProcessIds().Length > 0);
    private static bool HoldsAdmission(Instance instance) => instance.Launch is { Closed: false } ||
        instance.ActionRuns.Values.Any(action => !action.Closed) ||
        instance.StoppingComponents || instance.ComponentLaunches?.Values.Any(launch => !launch.Closed) == true || instance.Services.Any(service => service.HasHandle && service.Read().Error is not null) || IsAlive(instance);
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        Dispose();
        Task[] pending;
        lock (gate) pending = instances.Values.SelectMany(item => (item.Launch is null ? Enumerable.Empty<ProviderLaunch>() : [item.Launch])
            .Concat(item.ComponentLaunches?.Values ?? Enumerable.Empty<ProviderLaunch>())).Select(launch => launch.Completion.Task).ToArray();
        lock (gate) pending = pending.Concat(instances.Values.SelectMany(item => item.ActionRuns.Values).Select(action => action.Completion.Task)).ToArray();
        await Task.WhenAll(pending).WaitAsync(cancellationToken);
        Instance[] captured;
        lock (gate) captured = instances.Values.Where(item => item.Launch is { Waiting: false, Closed: false }).ToArray();
        foreach (var instance in captured) await CleanupProvider(instance).WaitAsync(cancellationToken);
        Instance[] componentInstances;
        lock (gate) componentInstances = instances.Values.Where(item => item.ComponentLaunches is not null).ToArray();
        foreach (var instance in componentInstances)
            foreach (var name in instance.ComponentLaunches!.Keys.ToArray()) await CleanupComponent(instance, name).WaitAsync(cancellationToken);
    }
    public void Dispose()
    {
        Instance[] captured;
        lock (gate)
        {
            if (disposed) return; disposed = true; captured = instances.Values.ToArray();
            foreach (var item in captured)
            {
                if (item.Launch is { } launch) launch.StopRequested = true;
                foreach (var component in item.ComponentLaunches?.Values ?? Enumerable.Empty<ProviderLaunch>()) component.StopRequested = true;
                foreach (var action in item.ActionRuns.Values) action.CancelRequested = true;
            }
        }
        foreach (var item in captured)
        {
            try { item.Launch?.Cancellation.Cancel(); }
            catch (AggregateException error) { if (item.Launch is { } launch) launch.Error = (launch.Error ?? "") + " Ошибка обработчика отмены: " + error.Message; }
            foreach (var component in item.ComponentLaunches?.Values ?? Enumerable.Empty<ProviderLaunch>())
            {
                try { component.Cancellation.Cancel(); }
                catch (AggregateException error) { component.Error = "Ошибка обработчика отмены компонента: " + error.Message; }
            }
            foreach (var service in item.Services) { try { service.Dispose(); } catch { /* Keep processing every other owned handle; journal remains held. */ } }
            foreach (var action in item.ActionRuns.Values) { try { action.Cancellation.Cancel(); } catch (AggregateException) { /* Tracked execution retains the receipt. */ } }
        }
    }
}
