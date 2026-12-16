using ModuleContracts.Applications;
using TodoGraph.Domain.Projects;

namespace TodoGraph.Api.Applications;

public sealed partial class TaskApplicationRuntime
{
    public async Task<TaskApplicationStatus> GetComponentApplicationAsync(Project project, IProcessWorkContext? owner, string directory, CancellationToken token)
    {
        var profile = GetProfile(project);
        var binding = launchBindings?.Read(project.Id);
        var capability = binding?.PluginId is not null && providers is not null
            ? (await providers.ReadAsync(project.Id, token)).SingleOrDefault(item => item.PluginId == binding.PluginId) : null;
        Instance? instance;
        lock (gate) instance = owner is null ? null : instances.GetValueOrDefault(owner.Id);
        if (instance is { ComponentLaunches: null } && HoldsAdmission(instance))
            return Get(project, owner!, directory) with { CanStart = false, StartDisabledReason = "В worktree ещё работает единый экземпляр. Остановите именно его штатной кнопкой; автоматической миграции нет." };
        var rows = owner is null || attempts is null ? [] : await attempts.ReadComponentsAsync(project.Id, owner.Id, directory, token);
        lock (gate)
        {
            instance = owner is null ? null : instances.GetValueOrDefault(owner.Id);
            if (owner is not null && rows.Length > 0)
            {
                if (instance?.ComponentLaunches is null)
                {
                    instance = NewComponentInstance(project, directory, profile);
                    instances[owner.Id] = instance;
                }
                foreach (var row in rows)
                {
                    var name = row.Intent.Services[0].ComponentName!;
                    // A GET can finish its DB read just before a local cleanup/replacement commits.
                    // Never resurrect that older snapshot over a generation already observed locally.
                    if (instance.ComponentLaunches!.TryGetValue(name, out var present) &&
                        (!present.Closed || present.Attempt is { } known && known.CreatedAt >= row.CreatedAt)) continue;
                    var index = Array.FindIndex(instance.Services, service => service.Profile.Name == name);
                    if (index < 0) throw new InvalidOperationException("Сохранённый компонент отсутствует в текущем профиле. Восстановите исходный профиль, не создавая новый экземпляр.");
                    var restored = new ProviderLaunch { Attempt = row, Pending = false, Waiting = true, Error = "Сохранённая попытка не передала этому runtime владение процессом. Автоматический повтор не разрешён." };
                    restored.Completion.TrySetResult(); instance.ComponentLaunches[name] = restored;
                    instance.Services[index] = new(row.Key.Id, instance.Services[index].Profile, instance.Services[index].Directory, null, restored.Error);
                }
            }
        }
        if (instance?.ComponentLaunches is not null)
        {
            KeyValuePair<string, ProviderLaunch>[] captured;
            lock (gate) captured = instance.ComponentLaunches.ToArray();
            foreach (var (name, launch) in captured)
            {
                Service service;
                lock (gate)
                {
                    if (!ReferenceEquals(instance.ComponentLaunches.GetValueOrDefault(name), launch)) continue;
                    service = ComponentService(instance, name);
                }
                if (!launch.Pending && !launch.StopRequested && !launch.Closed && !launch.Waiting && service.Read() is { ProcessIds.Length: 0, Error: null })
                {
                    var failed = service.Read().ExitCode is not (null or 0);
                    await CleanupComponent(instance, name, launch);
                    if (failed)
                    {
                        lock (gate)
                        {
                            var index = Array.FindIndex(instance.Services, item => item.Profile.Name == name);
                            if (instance.Services[index].Id == service.Id && ReferenceEquals(instance.ComponentLaunches.GetValueOrDefault(name), launch))
                                instance.Services[index] = instance.Services[index] with { Error = "Компонент завершился с ненулевым кодом. Смотрите последний шаг и вывод скрипта." };
                        }
                    }
                }
            }
        }
        TaskApplicationStatus result;
        lock (gate)
        {
            var status = Snapshot(project, owner, directory, profile);
            var reason = status.StartDisabledReason;
            reason ??= instance?.StoppingComponents == true ? "Останавливаем выбранный экземпляр worktree. Новый компонент не добавляется до завершения очистки." : null;
            reason ??= binding?.PluginId is null ? "Выберите провайдера запуска проекта. Установка и выбор не выполняются автоматически."
                : capability is not { Enabled: true } ? capability?.Reason ?? "Провайдер недоступен для проекта. Запросите настройку и проверьте подключение."
                : capability.Commands is not null ? "Выбран независимый командный запуск; используйте объявленные команды владельца. Managed callback не поддерживается."
                : !capability.SupportsIndependentComponents ? "Провайдер не поддерживает независимые компоненты. Требуется отдельное штатное обновление проверенного пакета."
                : !profile.IndependentComponents || instance is not null && HoldsAdmission(instance) && instance.ProfileVersion != profile.Version ? "Профиль компонентов изменился. Сначала завершите исходные экземпляры и перечитайте статус." : null;
            var services = status.Services.Select(view =>
            {
                var launch = instance?.ComponentLaunches?.GetValueOrDefault(view.Name);
                var service = instance?.Services.SingleOrDefault(item => item.Profile.Name == view.Name);
                var active = launch is { Closed: false };
                var missing = MissingComponentDependencies(instance, profile.StartComponents, view.Name);
                var startReason = reason ?? (active ? launch!.Error ?? "Компонент уже запускается, работает или ожидает разбора исходной попытки." : null)
                    ?? (instance?.ActionRuns.Values.Any(action => !action.Closed && action.Action.Component == view.Name) == true ? "Выполняется отдельное действие компонента. Дождитесь результата или отмените именно его." : null)
                    ?? (missing.Length > 0 ? "Сначала запустите: " + string.Join(", ", missing) + ". Зависимости не запускаются неявно." : null)
                    ?? (view.Ports.Any(port => port.State == "Occupied") ? "Порт компонента занят другим процессом. Чужой экземпляр не остановлен." : null);
                var dependents = instance is null ? [] : ComponentDependents(instance, view.Name);
                var stopReason = dependents.Length > 0 ? "Сначала остановите зависимые компоненты: " + string.Join(", ", dependents) : null;
                var canStop = active && (!launch!.StopRequested || launch.StopTask?.IsCompleted == true) &&
                    (launch.Pending || service?.HasHandle == true || launch.Attempt is { State: "Reserved", OwnedByCurrentRuntime: true });
                return view with { StartedAt = active || instance?.ProfileVersion == profile.Version ? launch?.Attempt?.CreatedAt : null,
                    InstanceId = active ? service?.Id : null, LastOperationId = service?.Id is { } id && id != Guid.Empty ? id : null,
                    CanStart = startReason is null, CanStop = canStop && stopReason is null, StartDisabledReason = startReason, StopDisabledReason = stopReason,
                    State = launch is { Waiting: true, Attempt: { State: not "Reserved" } } ? "Unknown"
                        : launch is { StopRequested: true, Closed: false, Waiting: false } ? "Stopping" : launch?.Pending == true ? "Starting" : view.State };
            }).ToArray();
            result = status with { IndependentComponents = true, Services = services, CanStart = services.Any(service => service.CanStart),
                LaunchPresentation = capability is { Enabled: true } ? capability.LaunchPresentation : [],
                CanStop = services.Any(service => service.CanStop), StartDisabledReason = reason, InstanceId = instance is not null && HoldsAdmission(instance) ? instance.Id : null,
                SelectedComponents = services.Where(service => service.InstanceId is not null).Select(service => service.Name).ToArray() };
        }
        return await AttachComponentActionsAsync(project, owner, directory, result, capability, token);
    }

    public async Task<TaskApplicationStatus> StartComponentAsync(Project project, IProcessWorkContext owner, string directory,
        string component, Guid operationId, string expectedProfileVersion, long expectedBindingRevision, CancellationToken token)
    {
        if (operationId == Guid.Empty) throw new ArgumentException("Передайте UUID исходной команды компонента.");
        if (attempts is null || providers is null || launchBindings is null) throw new InvalidOperationException("Host не предоставляет журнал/провайдеры независимого запуска. Обновите host штатно, без shell fallback.");
        var profile = GetProfile(project);
        var input = ApplicationLaunchProviderRequests.CaptureComponent(project, owner, directory, profile, component, expectedProfileVersion);
        var binding = launchBindings.Read(project.Id);
        if (binding?.PluginId is null || binding.Revision != expectedBindingRevision) throw new InvalidOperationException("Выбор провайдера изменился. Перечитайте статус компонента.");
        var prior = await attempts.ReadByIdAsync(project.Id, operationId, token);
        if (prior is not null)
        {
            if (prior.Intent.Action is not null || prior.Key.TaskId != owner.Id || prior.PluginId != binding.PluginId || prior.BindingRevision != binding.Revision ||
                prior.Intent.Services.Count != 1 || prior.Intent.Services[0] != input &&
                System.Text.Json.JsonSerializer.Serialize(prior.Intent.Services[0]) != System.Text.Json.JsonSerializer.Serialize(input))
                throw new InvalidOperationException("UUID команды уже относится к другому намерению. Новая операция не выполнена.");
            return await GetComponentApplicationAsync(project, owner, directory, token);
        }
        await DemandManagedProviderAsync(project.Id, binding.PluginId, token);
        await GetComponentApplicationAsync(project, owner, directory, token);
        Instance instance; ProviderLaunch launch;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this); token.ThrowIfCancellationRequested();
            if (profiles.Read(project).Version != profile.Version || launchBindings.Read(project.Id) != binding || owner.IsArchived)
                throw new InvalidOperationException("Профиль, binding либо исходный контекст изменились до запуска.");
            EnsureWorktreeAvailable(project.Id, owner.Id, directory);
            instances.TryGetValue(owner.Id, out var current);
            if (current is not null && HoldsAdmission(current) && (current.ComponentLaunches is null || current.ProfileVersion != profile.Version || !WorktreeApplicationAddress.Same(current.WorktreePath, directory)))
                throw new InvalidOperationException("Исходный экземпляр или профиль worktree не допускает независимого запуска.");
            instance = current?.ComponentLaunches is not null && current.ProfileVersion == profile.Version ? current : NewComponentInstance(project, directory, profile);
            if (instance.StoppingComponents) throw new InvalidOperationException("Выполняется общая остановка worktree. Дождитесь её квитанции.");
            if (instance.ActionRuns.Values.Any(action => !action.Closed && action.Action.Component == input.ComponentName))
                throw new InvalidOperationException("Выполняется отдельное действие компонента. Дождитесь результата или отмените именно его; Start не выполнен.");
            if (instance.ComponentLaunches!.TryGetValue(input.ComponentName!, out var existing) && !existing.Closed)
            {
                if (ComponentService(instance, input.ComponentName!).Id == operationId) return Snapshot(project, owner, directory, profile);
                throw new InvalidOperationException("У компонента уже есть активная или неизвестная попытка. Повторный экземпляр не создан.");
            }
            var missing = MissingComponentDependencies(instance, profile.StartComponents, input.ComponentName!);
            if (missing.Length > 0) throw new InvalidOperationException("Сначала явно запустите: " + string.Join(", ", missing));
            var index = Array.FindIndex(instance.Services, service => service.Profile.Name == input.ComponentName);
            launch = new(); instance.ComponentLaunches[input.ComponentName!] = launch;
            instance.Services[index] = new(operationId, instance.Services[index].Profile, instance.Services[index].Directory, null, null);
            instances[owner.Id] = instance;
        }
        await RunComponentProvider(project, owner, instance, input, operationId, launch, binding, token);
        return await GetComponentApplicationAsync(project, owner, directory, token);
    }

    private async Task RunComponentProvider(Project project, IProcessWorkContext owner, Instance instance, ApplicationServiceLaunchRequest input,
        Guid operationId, ProviderLaunch launch, ApplicationLaunchBinding binding, CancellationToken requestToken)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(requestToken, launch.Cancellation.Token); var token = cancellation.Token;
        try
        {
            launch.Attempt = await attempts!.ReserveComponentAsync(binding.PluginId!, binding.Revision, new([input], null), operationId, token);
            var available = (await providers!.ReadAsync(project.Id, token)).SingleOrDefault(item => item.PluginId == binding.PluginId);
            if (available is not { Enabled: true, SupportsIndependentComponents: true })
            {
                launch.Waiting = true; launch.Error = available?.Reason ?? "Провайдер не подтверждает поддержку независимых компонентов. Запросите отдельную настройку/обновление."; return;
            }
            lock (gate)
            {
                token.ThrowIfCancellationRequested();
                if (disposed || launch.StopRequested || owner.IsArchived || launchBindings!.Read(project.Id) != binding || profiles.Read(project).Version != input.ProfileVersion ||
                    MissingComponentDependencies(instance, instance.ComponentGraph, input.ComponentName!).Length > 0)
                    throw new InvalidOperationException("Предусловия компонента изменились до callback. Новый процесс не разрешён.");
            }
            launch.Attempt = await attempts.BeginDispatchAsync(launch.Attempt.Key, token);
            var handle = await providers.StartAsync(binding.PluginId!, input, token);
            lock (gate)
            {
                var index = Array.FindIndex(instance.Services, service => service.Profile.Name == input.ComponentName);
                var previous = instance.Services[index]; instance.Services[index] = new(previous.Id, previous.Profile, previous.Directory, null, null, handle);
            }
            var snapshot = handle.Read();
            if (snapshot.ProjectId != project.Id || snapshot.OwnerId != owner.Id || !WorktreeApplicationAddress.Same(snapshot.WorktreePath, input.WorktreePath))
                throw new InvalidOperationException("Компонент вернул handle другого владельца/worktree. Он принят только для очистки.");
            launch.Attempt = await attempts.RecordHandleAsync(launch.Attempt.Key, CancellationToken.None);
            if (launch.StopRequested || token.IsCancellationRequested || disposed) await CleanupComponent(instance, input.ComponentName!, launch);
        }
        catch (Exception error)
        {
            launch.Error = "Запуск компонента не завершён: " + error.Message;
            try { launch.Attempt = await attempts!.ReadByIdAsync(project.Id, operationId, CancellationToken.None) ?? launch.Attempt; }
            catch (Exception storage) { launch.Error += " " + storage.Message; }
            if (launch.Attempt is null) { launch.Closed = true; throw; }
            if (launch.Attempt.State == "Dispatching")
            {
                try { launch.Attempt = await attempts!.MarkUnknownAsync(launch.Attempt.Key, launch.Error, CancellationToken.None); }
                catch (Exception storage) { launch.Error += " " + storage.Message; }
            }
            await CleanupComponent(instance, input.ComponentName!, launch);
            launch.Waiting = !launch.Closed;
        }
        finally
        {
            launch.Pending = false;
            launch.Completion.TrySetResult();
        }
    }

    public async Task<TaskApplicationStatus> StopComponentAsync(Project project, IProcessWorkContext owner, string directory,
        string component, Guid expectedInstanceId, CancellationToken token)
    {
        await GetComponentApplicationAsync(project, owner, directory, token);
        Instance instance;
        lock (gate)
        {
            if (!instances.TryGetValue(owner.Id, out instance!) || instance.ProjectId != project.Id || instance.ComponentLaunches is null ||
                !WorktreeApplicationAddress.Same(instance.WorktreePath, directory) || expectedInstanceId == Guid.Empty ||
                !instance.Services.Any(service => service.Profile.Name == component && service.Id == expectedInstanceId))
                throw new InvalidOperationException("Точный экземпляр компонента изменился или недоступен. Другой процесс не остановлен.");
            var dependents = ComponentDependents(instance, component);
            if (dependents.Length > 0) throw new InvalidOperationException("Сначала остановите зависимые компоненты: " + string.Join(", ", dependents));
        }
        await StopKnownComponent(instance, component, expectedInstanceId, token);
        return await GetComponentApplicationAsync(project, owner, directory, token);
    }

    private async Task StopKnownComponent(Instance instance, string component, Guid expectedInstanceId, CancellationToken token, bool stopAll = false)
    {
        ProviderLaunch launch; Task cleanup;
        lock (gate)
        {
            if (ComponentService(instance, component).Id != expectedInstanceId) throw new InvalidOperationException("Экземпляр компонента уже заменён. Новый процесс не остановлен.");
            if (!instance.ComponentLaunches!.TryGetValue(component, out launch!)) throw new InvalidOperationException("У компонента нет управляемой попытки.");
            if (launch.Closed) return;
            // Recheck atomically with StopRequested: a dependent may have been added since HTTP preflight.
            var dependents = stopAll ? [] : ComponentDependents(instance, component);
            if (dependents.Length > 0) throw new InvalidOperationException("Сначала остановите зависимые компоненты: " + string.Join(", ", dependents));
            launch.StopRequested = true;
            if (launch.StopTask?.IsCompleted == true && !launch.Closed) launch.StopTask = null;
            cleanup = launch.StopTask ??= Task.Run(async () => { await launch.Completion.Task; await CleanupComponent(instance, component, launch); });
        }
        try { launch.Cancellation.Cancel(); }
        catch (AggregateException error) { launch.Error = "Не подтверждена отмена компонента: " + error.Message; }
        await cleanup.WaitAsync(token);
    }

    private async Task StopAllComponents(Instance instance, CancellationToken token)
    {
        (string Name, Guid Id)[] components;
        lock (gate)
        {
            instance.StoppingComponents = true;
            components = instance.ComponentLaunches!.Keys.Select(name => (name, ComponentService(instance, name).Id)).ToArray();
        }
        try { foreach (var component in components.Reverse()) await StopKnownComponent(instance, component.Name, component.Id, token, stopAll: true); }
        finally { lock (gate) instance.StoppingComponents = false; }
    }

    private async Task CleanupComponent(Instance instance, string component, ProviderLaunch? expected = null)
    {
        ProviderLaunch launch;
        lock (gate)
        {
            launch = instance.ComponentLaunches![component];
            if (expected is not null && !ReferenceEquals(launch, expected)) return;
        }
        await launch.CleanupGate.WaitAsync();
        try
        {
            if (launch.Closed) return;
            var service = ComponentService(instance, component);
            var persisted = launch.Attempt is null ? null : await attempts!.ReadByIdAsync(instance.ProjectId, launch.Attempt.Key.Id, CancellationToken.None);
            if (persisted is not null) launch.Attempt = persisted;
            if (launch.Attempt is { State: "Completed" or "Cancelled" }) { launch.Closed = true; launch.Waiting = false; return; }
            if (launch.Attempt is { OwnedByCurrentRuntime: true, State: "Managed" or "Starting" } managed)
                launch.Attempt = await attempts!.BeginCleanupAsync(managed.Key, CancellationToken.None);
            var failures = new List<string>();
            try { service.Stop(); } catch (Exception error) { failures.Add(error.Message); }
            try { service.Dispose(); } catch (Exception error) { failures.Add(error.Message); }
            if (launch.Attempt is not { } attempt) { launch.Waiting = true; return; }
            if (failures.Count > 0)
            {
                if (attempt.OwnedByCurrentRuntime && attempt.State != "Unknown")
                    launch.Attempt = await attempts!.MarkUnknownAsync(attempt.Key, "Не подтверждена очистка компонента: " + string.Join("; ", failures), CancellationToken.None);
                launch.Waiting = true; return;
            }
            if (attempt.OwnedByCurrentRuntime && attempt.State is "Reserved" or "Closing")
            {
                launch.Attempt = await attempts!.CompleteCleanupAsync(attempt.Key, CancellationToken.None);
                launch.Closed = true; launch.Waiting = false;
            }
            else launch.Waiting = true;
        }
        catch (Exception error) { launch.Error = (launch.Error ?? "") + " Очистка компонента не подтверждена: " + error.Message; launch.Waiting = true; }
        finally { launch.CleanupGate.Release(); }
    }

    private static Instance NewComponentInstance(Project project, string directory, ApplicationProfile profile) => new(Guid.NewGuid(), project.Id,
        WorktreeApplicationAddress.Full(directory), profile.Version, profile.UsesProjectLaunchLock,
        profile.Services.Select(service => new Service(Guid.Empty, service, Path.GetFullPath(Path.Combine(directory, service.Directory)), null, null)).ToArray(), null, null)
        { ComponentLaunches = new(StringComparer.Ordinal), ComponentGraph = profile.StartComponents?.Select(component => new ApplicationLaunchComponent(component.Name, component.Requires.ToArray())).ToArray() };
    private static Service ComponentService(Instance instance, string name) => instance.Services.Single(service => service.Profile.Name == name);
    private static string[] MissingComponentDependencies(Instance? instance, ApplicationLaunchComponent[]? graph, string name) =>
        (graph?.SingleOrDefault(component => component.Name == name)?.Requires ?? []).Where(required =>
            instance?.ComponentLaunches?.GetValueOrDefault(required) is not { Closed: false, Waiting: false, StopRequested: false } ||
            !instance.Services.Any(service => service.Profile.Name == required && service.HasHandle && service.Read().ProcessIds.Length > 0)).ToArray();
    private static string[] ComponentDependents(Instance instance, string name) => (instance.ComponentGraph ?? [])
        .Where(component => component.Requires.Contains(name, StringComparer.OrdinalIgnoreCase) && instance.ComponentLaunches!.GetValueOrDefault(component.Name) is { Closed: false })
        .Select(component => component.Name).ToArray();
}
