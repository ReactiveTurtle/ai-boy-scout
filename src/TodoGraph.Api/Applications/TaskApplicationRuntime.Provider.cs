using ModuleContracts.Applications;
using TodoGraph.Domain.Projects;

namespace TodoGraph.Api.Applications;

public sealed partial class TaskApplicationRuntime
{
    private sealed class ProviderLaunch
    {
        public volatile ApplicationLaunchAttempt? Attempt;
        public volatile bool Pending = true;
        public volatile bool StopRequested;
        public volatile bool Closed;
        public volatile bool Waiting;
        public volatile string? Error;
        public readonly CancellationTokenSource Cancellation = new();
        public readonly TaskCompletionSource Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly SemaphoreSlim CleanupGate = new(1, 1);
        public Task? StopTask;
    }

    public async Task<TaskApplicationStatus> StartApplicationAsync(Project project, IProcessWorkContext task, string? worktreePath,
        string[]? components = null, string? expectedProfileVersion = null, ApplicationPresetOrigin? preset = null, CancellationToken token = default,
        long? expectedBindingRevision = null)
    {
        var binding = launchBindings?.Read(project.Id);
        if (expectedBindingRevision is { } expected && binding?.Revision != expected)
            throw new InvalidOperationException("Привязка запуска изменилась. Перечитайте статус worktree перед Start.");
        if (binding?.PluginId is null) return Start(project, task, worktreePath, components, expectedProfileVersion, preset);
        if (providers is null || attempts is null) throw new InvalidOperationException(ApplicationLaunchBindings.LegacyDisabledReason(binding));
        // Reading restores a durable abandoned attempt before idempotency; it never resumes its callback.
        await GetApplicationAsync(project, task, worktreePath, token);
        await DemandManagedProviderAsync(project.Id, binding.PluginId, token);
        Instance instance;
        ApplicationProfile profile;
        IReadOnlyList<ApplicationServiceLaunchRequest> requests;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            token.ThrowIfCancellationRequested();
            if (launchBindings!.Read(project.Id) != binding) throw new InvalidOperationException("Привязка запуска изменилась. Перечитайте статус.");
            EnsureWorktreeAvailable(project.Id, task.Id, worktreePath);
            profile = profiles.Read(project);
            requests = ApplicationLaunchProviderRequests.Capture(project, task, worktreePath!, profile, components, expectedProfileVersion);
            if (instances.TryGetValue(task.Id, out var existing) && HoldsAdmission(existing))
            {
                EnsureSameLaunch(existing, project, profile, requests[0].WorktreePath, requests[0].SelectedComponents, preset);
                // A repeated request observes an existing/pending/uncertain attempt; never dispatches it again.
                return Snapshot(project, task, worktreePath, profile);
            }
            var before = Snapshot(project, task, worktreePath, profile);
            if (!before.CanStart) throw new InvalidOperationException(before.StartDisabledReason);
            if (existing is not null) foreach (var service in existing.Services) service.Dispose();
            var root = requests[0].WorktreePath;
            instance = new(Guid.NewGuid(), project.Id, root, profile.Version, profile.UsesProjectLaunchLock,
                profile.Services.Select(service => new Service(Guid.NewGuid(), service, ResolveDirectory(root, service.Directory), null, null)).ToArray(),
                requests[0].SelectedComponents?.ToArray(), preset) { Launch = new() };
            instances[task.Id] = instance; // Reserve in the ONE registry before the first await/callback.
        }
        await RunProvider(project, task, instance, profile, requests, binding, token);
        return await GetApplicationAsync(project, task, worktreePath, token);
    }

    private async Task DemandManagedProviderAsync(Guid projectId, string pluginId, CancellationToken token)
    {
        var selected = providers is null ? null : (await providers.ReadAsync(projectId, token)).SingleOrDefault(item => item.PluginId == pluginId);
        if (selected?.Commands is not null)
            throw new InvalidOperationException("Выбран независимый командный запуск. Используйте объявленные команды владельца; managed callback/новая попытка не создавались.");
    }

    private static void EnsureSameLaunch(Instance current, Project project, ApplicationProfile profile, string root,
        IReadOnlyList<string>? selected, ApplicationPresetOrigin? preset)
    {
        if (current.ProjectId != project.Id || current.ProfileVersion != profile.Version ||
            !current.WorktreePath.Equals(root, StringComparison.OrdinalIgnoreCase) || current.LaunchPreset != preset ||
            (current.SelectedComponents is null) != (selected is null) || !(current.SelectedComponents ?? []).SequenceEqual(selected ?? [], StringComparer.Ordinal))
            throw new InvalidOperationException("У задачи уже есть другой экземпляр или незавершённая попытка. Профиль, worktree, состав и сценарий не изменены.");
    }

    private async Task RunProvider(Project project, IProcessWorkContext task, Instance instance, ApplicationProfile profile,
        IReadOnlyList<ApplicationServiceLaunchRequest> requests, ApplicationLaunchBinding binding, CancellationToken requestToken)
    {
        var launch = instance.Launch!;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(requestToken, launch.Cancellation.Token);
        var token = cancellation.Token;
        try
        {
            launch.Attempt = await attempts!.ReserveAsync(binding.PluginId!, binding.Revision, new(requests, instance.LaunchPreset), token);
            var available = (await providers!.ReadAsync(project.Id, token)).SingleOrDefault(item => item.PluginId == binding.PluginId);
            if (available is not { Enabled: true })
            {
                launch.Waiting = true;
                launch.Error = available?.Reason ?? $"Выбранный провайдер «{binding.PluginId}» не загружен. Установите или включите проверенный пакет отдельным явным действием.";
                return;
            }
            for (var index = 0; index < requests.Count; index++)
            {
                lock (gate)
                {
                    token.ThrowIfCancellationRequested();
                    if (disposed || launch.StopRequested || launchBindings!.Read(project.Id) != binding || profiles.Read(project).Version != profile.Version || task.IsArchived)
                        throw new InvalidOperationException("Попытка отменена либо binding/профиль/задача изменились до вызова провайдера.");
                }
                launch.Attempt = await attempts.BeginDispatchAsync(launch.Attempt.Key, token);
                var handle = await providers.StartAsync(binding.PluginId!, requests[index], token);
                // Adopt even a late handle before any validation/receipt that can fail, so cleanup cannot lose it.
                lock (gate)
                {
                    var previous = instance.Services[index];
                    instance.Services[index] = new(previous.Id, previous.Profile, previous.Directory, null, null, handle);
                }
                var snapshot = handle.Read();
                if (snapshot.ProjectId != project.Id || snapshot.OwnerId != task.Id ||
                    !Path.TrimEndingDirectorySeparator(Path.GetFullPath(snapshot.WorktreePath)).Equals(instance.WorktreePath, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Провайдер вернул процесс другого owner/worktree. Handle принят только для очистки, не для повторного запуска.");
                launch.Attempt = await attempts.RecordHandleAsync(launch.Attempt.Key, CancellationToken.None);
            }
            if (launch.StopRequested || token.IsCancellationRequested || disposed) await CleanupProvider(instance);
        }
        catch (Exception error)
        {
            launch.Error = "Попытка запуска не завершена: " + error.Message;
            // A commit may have succeeded while its acknowledgement was lost. Re-read, do not replay it.
            try
            {
                var persisted = await attempts!.ReadActiveAsync(project.Id, task.Id, CancellationToken.None);
                if (persisted is not null) launch.Attempt = persisted;
            }
            catch (Exception storage) { launch.Error += " " + storage.Message; }
            // Reserve never returned, so this worker could not have reached a provider callback.
            // Release only the local placeholder and report the storage error. If its commit actually
            // succeeded, the durable reservation is restored by the next async read, never replayed.
            if (launch.Attempt is null)
            {
                launch.Closed = true;
                launch.Waiting = false;
                throw;
            }
            if (launch.Attempt is { State: "Dispatching" } attempt)
            {
                try { launch.Attempt = await attempts!.MarkUnknownAsync(attempt.Key, launch.Error, CancellationToken.None); }
                catch (Exception storage) { launch.Error += " " + storage.Message; }
            }
            await CleanupProvider(instance);
            launch.Waiting = !launch.Closed;
        }
        finally
        {
            lock (gate) launch.Pending = false;
            launch.Completion.TrySetResult();
        }
    }

    public async Task<TaskApplicationStatus> GetApplicationAsync(Project project, IProcessWorkContext task, string? worktreePath, CancellationToken token = default)
    {
        bool components;
        lock (gate) components = profiles.Read(project).IndependentComponents || instances.GetValueOrDefault(task.Id)?.ComponentLaunches is not null;
        if (components && worktreePath is not null) return await GetComponentApplicationAsync(project, task, worktreePath, token);
        var binding = launchBindings?.Read(project.Id);
        if (binding?.PluginId is null || attempts is null || providers is null) return Get(project, task, worktreePath);
        var persisted = await attempts.ReadActiveAsync(project.Id, task.Id, token);
        Instance? instance;
        lock (gate)
        {
            instances.TryGetValue(task.Id, out instance);
            if ((instance is null || instance.Launch?.Closed == true) && persisted is not null &&
                !(instance?.Launch is { Closed: true, Attempt: { } closed } && closed.Key.Id == persisted.Key.Id && closed.Key.Revision >= persisted.Key.Revision))
            {
                var first = persisted.Intent.Services[0];
                var launch = new ProviderLaunch { Attempt = persisted, Pending = false, Waiting = true,
                    Error = "Сохранена незавершённая попытка прежнего runtime. Автоматическое продолжение или повтор не разрешены." };
                launch.Completion.SetResult();
                instance = new(Guid.NewGuid(), project.Id, first.WorktreePath, first.ProfileVersion, false,
                    persisted.Intent.Services.Select(service => new Service(Guid.NewGuid(), new(service.ServiceName, service.Directory, "", service.Ports.ToArray())
                        { ScriptPath = service.ScriptPath }, service.Directory, null, persisted.Error)).ToArray(), first.SelectedComponents?.ToArray(), persisted.Intent.Preset) { Launch = launch };
                instances[task.Id] = instance;
            }
        }
        if (instance?.Launch is { Pending: false, Closed: false } current)
        {
            if (!current.Waiting && instance.Services.All(service => service.Read() is { ProcessIds.Length: 0, Error: null }))
                await StopProvider(instance, token); // Retire naturally exited known handles through the same cleanup path.
        }
        var atDirectory = string.IsNullOrWhiteSpace(worktreePath) ? null : await attempts.ReadAtWorktreeAsync(project.Id, worktreePath, token);
        lock (gate)
        {
            var result = Snapshot(project, task, worktreePath);
            return atDirectory is not null && atDirectory.Key.TaskId != task.Id
                ? result with { CanStart = false, StartDisabledReason = "В worktree есть сохранённая попытка другого владельца. Откройте запуск worktree и сверьте исходное действие; повтор не разрешён." } : result;
        }
    }

    public async Task<TaskApplicationStatus> StopApplicationAsync(Project project, IProcessWorkContext task, string? worktreePath, CancellationToken token = default)
    {
        Instance? instance;
        lock (gate) instances.TryGetValue(task.Id, out instance);
        if (instance?.ComponentLaunches is not null)
        {
            await StopAllComponents(instance, token);
            return await GetComponentApplicationAsync(project, task, worktreePath!, token);
        }
        if (instance?.Launch is null) return Stop(project, task, worktreePath);
        if (instance.ProjectId != project.Id) throw new InvalidOperationException("Экземпляр принадлежит другому проекту.");
        await StopProvider(instance, token);
        return await GetApplicationAsync(project, task, worktreePath, token);
    }

    private async Task StopProvider(Instance instance, CancellationToken token)
    {
        var launch = instance.Launch!;
        Task cleanup;
        lock (gate)
        {
            launch.StopRequested = true;
            if (launch.StopTask?.IsCompleted == true && !launch.Closed) launch.StopTask = null;
            // One cleanup owner even when several Stop requests race. No async callback runs under gate.
            cleanup = launch.StopTask ??= Task.Run(async () =>
            {
                await launch.Completion.Task;
                await CleanupProvider(instance);
            });
        }
        try { launch.Cancellation.Cancel(); }
        catch (AggregateException error) { launch.Error = (launch.Error ?? "") + " Ошибка обработчика отмены: " + error.Message; }
        await cleanup.WaitAsync(token);
    }

    private async Task CleanupProvider(Instance instance)
    {
        var launch = instance.Launch!;
        await launch.CleanupGate.WaitAsync();
        try { await CleanupProviderCore(instance); }
        finally { launch.CleanupGate.Release(); }
    }

    private async Task CleanupProviderCore(Instance instance)
    {
        var launch = instance.Launch!;
        if (launch.Closed) return;
        var errors = new List<string>();
        foreach (var service in instance.Services)
        {
            try { service.Stop(); } catch (Exception error) { errors.Add(error.Message); }
            try { service.Dispose(); } catch (Exception error) { errors.Add(error.Message); }
        }
        try
        {
            if (launch.Attempt is not { } attempt) { launch.Waiting = true; return; }
            var persisted = await attempts!.ReadActiveAsync(attempt.Key.ProjectId, attempt.Key.TaskId, CancellationToken.None);
            if (persisted is not null) { attempt = persisted; launch.Attempt = persisted; }
            else if (attempt.State is "Reserved" or "Closing" && errors.Count == 0)
            { launch.Closed = true; launch.Waiting = false; return; } // A prior completion commit lost its acknowledgement.
            if (errors.Count > 0)
            {
                if (attempt.State != "Unknown") launch.Attempt = await attempts!.MarkUnknownAsync(attempt.Key, "Не подтверждена очистка: " + string.Join("; ", errors), CancellationToken.None);
                launch.Waiting = true; return;
            }
            if (attempt.State is "Starting" or "Managed") attempt = await attempts!.BeginCleanupAsync(attempt.Key, CancellationToken.None);
            if (attempt.State is "Reserved" or "Closing")
            {
                launch.Attempt = await attempts!.CompleteCleanupAsync(attempt.Key, CancellationToken.None);
                launch.Closed = true; launch.Waiting = false;
            }
            else launch.Waiting = true;
        }
        catch (Exception error) { launch.Error = (launch.Error ?? "") + " Очистка не подтверждена в журнале: " + error.Message; launch.Waiting = true; }
    }
}
