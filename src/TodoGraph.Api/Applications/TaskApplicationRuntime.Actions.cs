using ModuleContracts.Applications;
using TodoGraph.Domain.Projects;

namespace TodoGraph.Api.Applications;

public sealed partial class TaskApplicationRuntime
{
    private sealed class ComponentActionRun(Guid id, ApplicationComponentAction action)
    {
        internal readonly Guid Id = id;
        internal readonly ApplicationComponentAction Action = action;
        internal readonly CancellationTokenSource Cancellation = new();
        internal readonly TaskCompletionSource Completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal volatile ApplicationLaunchAttempt? Attempt;
        internal Service? Process;
        internal Task Execution = Task.CompletedTask;
        internal string State = "Reserved";
        internal string? Error;
        internal string[] Output = [];
        internal int? ExitCode;
        internal DateTimeOffset UpdatedAt = DateTimeOffset.UtcNow;
        internal volatile bool Closed;
        internal volatile bool CancelRequested;
    }

    private async Task<TaskApplicationStatus> AttachComponentActionsAsync(Project project, IProcessWorkContext? owner, string directory,
        TaskApplicationStatus status, ApplicationLaunchProviderInfo? provider, CancellationToken token)
    {
        var history = owner is null || attempts is null ? [] : await attempts.ReadActionsAsync(project.Id, owner.Id, directory, token);
        lock (gate)
        {
            var instance = owner is null ? null : instances.GetValueOrDefault(owner.Id);
            var services = status.Services.Select(service =>
            {
                var declarations = (provider?.ComponentActions ?? []).Where(action => action.Component == service.Name).ToArray();
                var saved = history.Where(attempt => attempt.Intent.Action!.Component == service.Name &&
                    (attempt.State is not ("Completed" or "Cancelled") || attempt.Intent.Services[0].ProfileVersion == status.Profile.Version)).ToArray();
                var actions = declarations.Concat(saved.Select(attempt => attempt.Intent.Action!).Where(action => !declarations.Any(current => current.Id == action.Id)))
                    .Select(action =>
                    {
                        var attempt = saved.FirstOrDefault(item => item.Intent.Action!.Id == action.Id);
                        var run = (instance?.ProfileVersion == status.Profile.Version ? instance : null)?.ActionRuns.Values.Where(item => item.Action.Component == service.Name && item.Action.Id == action.Id)
                            .OrderByDescending(item => item.UpdatedAt).FirstOrDefault();
                        var active = run is { Closed: false } || attempt is { State: not ("Completed" or "Cancelled") };
                        var unstable = instance?.ComponentLaunches?.GetValueOrDefault(service.Name) is { Closed: false } launch &&
                            (launch.Pending || launch.Waiting || launch.StopRequested);
                        var reason = status.StartDisabledReason ?? (provider is not { Enabled: true } ? provider?.Reason ?? "Провайдер недоступен; запросите восстановление подключения." : null)
                            ?? (!declarations.Any(item => item.Id == action.Id && item.Contract == action.Contract) ? "Действие больше не объявлено; требуется совместимое обновление провайдера." : null)
                            ?? (unstable ? "Проверьте состояние исходного запуска/остановки компонента. Пока исход не подтверждён, новое действие не выполняется." : null)
                            ?? (active ? "Исходная операция ещё не завершена; перечитайте квитанцию или отмените именно её." : null);
                        var operation = run is not null ? ActionOperation(run) : attempt is null ? null : ActionOperation(attempt);
                        return new ApplicationComponentActionView(action.Id, action.Title, action.Description, action.Contract, reason is null, reason, operation);
                    }).ToArray();
                var fenced = saved.Any(attempt => attempt.State is not ("Completed" or "Cancelled"));
                return service with { Actions = actions, CanStart = service.CanStart && !fenced,
                    StartDisabledReason = fenced ? "Выполняется отдельное действие или сохранена его неопределённая попытка. Сверьте исходную квитанцию." : service.StartDisabledReason };
            }).ToArray();
            return status with { Services = services, CanStart = services.Any(service => service.CanStart) };
        }
    }

    public async Task<ApplicationComponentActionOperation> RunComponentActionAsync(Project project, IProcessWorkContext owner, string directory,
        RunWorktreeComponentAction request, CancellationToken token)
    {
        if (providers is null || attempts is null || launchBindings is null) throw new InvalidOperationException("Host не предоставляет учёт действий; обновите приложение штатно.");
        if (request.OperationId == Guid.Empty) throw new ArgumentException("Передайте UUID исходной операции.");
        var profile = GetProfile(project);
        var input = ApplicationLaunchProviderRequests.CaptureComponent(project, owner, directory, profile, request.Component, request.ExpectedProfileVersion);
        var binding = launchBindings.Read(project.Id);
        if (binding?.PluginId is null || binding.Revision != request.ExpectedBindingRevision) throw new InvalidOperationException("Binding изменился; перечитайте статус.");
        var prior = await attempts.ReadByIdAsync(project.Id, request.OperationId, token);
        if (prior is not null)
        {
            if (prior.PluginId != binding.PluginId || prior.BindingRevision != binding.Revision || prior.Intent.Action?.Id != request.ActionId ||
                prior.Intent.Action.Contract != request.ExpectedContract || System.Text.Json.JsonSerializer.Serialize(prior.Intent.Services[0]) != System.Text.Json.JsonSerializer.Serialize(input))
                throw new InvalidOperationException("UUID уже относится к другому намерению. Повтор не выполнен.");
            return ReadComponentActionOperation(prior);
        }
        var available = (await providers.ReadAsync(project.Id, token)).SingleOrDefault(item => item.PluginId == binding.PluginId);
        if (available?.Commands is not null)
            throw new InvalidOperationException("Выбран независимый командный запуск; действие вызывается только по объявленному command API. Managed попытка не создавалась.");
        var action = available is { Enabled: true } ? available.ComponentActions.SingleOrDefault(item => item.Component == input.ComponentName &&
            item.Id == request.ActionId && item.Contract == request.ExpectedContract) : null;
        if (action is null) throw new InvalidOperationException("Действие/contract недоступны. Запросите настройку или совместимое обновление провайдера; Start не выполняется.");
        await GetComponentApplicationAsync(project, owner, directory, token);
        Instance instance; ComponentActionRun run;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this); token.ThrowIfCancellationRequested();
            if (profiles.Read(project).Version != profile.Version || launchBindings.Read(project.Id) != binding || owner.IsArchived)
                throw new InvalidOperationException("Предусловия действия изменились; перечитайте статус.");
            EnsureWorktreeAvailable(project.Id, owner.Id, directory);
            instances.TryGetValue(owner.Id, out var current);
            if (current is not null && HoldsAdmission(current) && (current.ComponentLaunches is null || current.ProfileVersion != profile.Version || !WorktreeApplicationAddress.Same(current.WorktreePath, directory)))
                throw new InvalidOperationException("Исходный экземпляр не допускает отдельного действия; восстановите его штатно.");
            instance = current?.ComponentLaunches is not null && current.ProfileVersion == profile.Version ? current : NewComponentInstance(project, directory, profile);
            if (instance.StoppingComponents || instance.ActionRuns.Values.Any(item => !item.Closed && item.Action.Component == action.Component))
                throw new InvalidOperationException("Действие компонента или общая остановка ещё не завершены.");
            if (instance.ComponentLaunches!.GetValueOrDefault(action.Component) is { Closed: false } launch && (launch.Pending || launch.Waiting || launch.StopRequested))
                throw new InvalidOperationException("Исходный запуск/остановка компонента ещё не подтверждены.");
            foreach (var previous in instance.ActionRuns.Values.Where(item => item.Closed && item.Completion.Task.IsCompleted && item.Action.Component == action.Component).ToArray())
                instance.ActionRuns.Remove(previous.Id); // Durable terminal receipts remain addressable by UUID.
            run = new(request.OperationId, action); instance.ActionRuns.Add(run.Id, run); instances[owner.Id] = instance;
        }
        try
        {
            run.Attempt = await attempts.ReserveActionAsync(binding.PluginId, binding.Revision, new([input], null) { Action = action }, run.Id, token);
            // The tracked execution belongs to host lifecycle, never the HTTP connection or current page.
            run.Execution = Task.Run(() => ExecuteComponentAction(project, owner, instance, run, input, binding), CancellationToken.None);
            return ReadComponentActionOperation(run.Attempt);
        }
        catch
        {
            // A commit may have succeeded despite a lost reservation acknowledgement.
            // Keep the durable UUID, not a phantom local result shadowing its journal row.
            lock (gate) { run.Closed = true; instance.ActionRuns.Remove(run.Id); }
            run.Completion.TrySetResult(); // A lost reserve acknowledgement is restored from the journal, never dispatched again.
            throw;
        }
    }

    private async Task ExecuteComponentAction(Project project, IProcessWorkContext owner, Instance instance, ComponentActionRun run,
        ApplicationServiceLaunchRequest input, ApplicationLaunchBinding binding)
    {
        var token = run.Cancellation.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            lock (gate)
            {
                if (disposed || owner.IsArchived || profiles.Read(project).Version != input.ProfileVersion || launchBindings!.Read(project.Id) != binding)
                    throw new InvalidOperationException("Scope/profile/binding изменились до callback действия.");
            }
            run.Attempt = await attempts!.BeginDispatchAsync(run.Attempt!.Key, token);
            var handle = await providers!.StartActionAsync(binding.PluginId!, new(run.Id, run.Action.Id, run.Action.Contract, input), token);
            run.Process = new(run.Id, instance.Services.Single(item => item.Profile.Name == input.ComponentName).Profile, input.WorktreePath, null, null, handle);
            var captured = handle.Read();
            if (captured.ProjectId != project.Id || captured.OwnerId != owner.Id || !WorktreeApplicationAddress.Same(captured.WorktreePath, input.WorktreePath))
                throw new InvalidOperationException("Действие вернуло handle другого контекста; он принят только для очистки.");
            run.Attempt = await attempts.RecordHandleAsync(run.Attempt.Key, CancellationToken.None);
            SetActionState(run, "Running");
            ProcessView snapshot;
            while (true)
            {
                token.ThrowIfCancellationRequested(); snapshot = run.Process.Read();
                if (snapshot.Error is not null) throw new IOException(snapshot.Error);
                SetActionOutput(run, snapshot);
                if (snapshot.ProcessIds.Length == 0) break;
                await Task.Delay(200, token);
            }
            if (snapshot.ExitCode is null) throw new IOException("Код завершения действия не подтверждён; повтор запрещён.");
            await FinishComponentAction(run, new(snapshot.ExitCode == 0 ? "Succeeded" : "Failed", snapshot.ExitCode, run.Output,
                snapshot.ExitCode == 0 ? null : "Сборка завершилась с ошибкой. Исправьте причину и запустите новую операцию явно."));
        }
        catch (OperationCanceledException) when (run.CancelRequested)
        {
            try
            {
                run.Process?.Stop();
                if (run.Process is not null)
                {
                    var stop = System.Diagnostics.Stopwatch.StartNew();
                    while (run.Process.Read().ProcessIds.Length > 0 && stop.Elapsed < TimeSpan.FromSeconds(5)) await Task.Delay(50);
                    var snapshot = run.Process.Read(); SetActionOutput(run, snapshot);
                    if (snapshot.Error is not null || snapshot.ProcessIds.Length > 0) throw new IOException("Очистка процесса действия не подтверждена.");
                }
                await FinishComponentAction(run, new("Cancelled", run.ExitCode, run.Output, "Отменена только эта операция; процессы компонентов не перезапускались."));
            }
            catch (Exception error) { await FailComponentAction(run, error); }
        }
        catch (Exception error) { await FailComponentAction(run, error); }
        finally
        {
            try { run.Process?.Dispose(); }
            catch (Exception error) { await FailComponentAction(run, error); }
            run.Completion.TrySetResult();
        }
    }

    private async Task FinishComponentAction(ComponentActionRun run, ApplicationComponentActionResult result)
    {
        if (run.Attempt!.State is "Managed" or "Starting") run.Attempt = await attempts!.BeginCleanupAsync(run.Attempt.Key, CancellationToken.None);
        if (run.Attempt.State is not ("Closing" or "Reserved")) throw new IOException("Исход операции не подтверждён; завершение учёта запрещено.");
        run.Process?.Dispose();
        run.Attempt = await attempts!.CompleteActionAsync(run.Attempt.Key, result, CancellationToken.None);
        lock (gate) { run.Closed = true; run.State = result.State; run.Error = result.Error; run.ExitCode = result.ExitCode; run.UpdatedAt = run.Attempt.UpdatedAt; }
    }

    private async Task FailComponentAction(ComponentActionRun run, Exception error)
    {
        lock (gate) { run.Error = ("Действие не подтверждено: " + error.Message)[..Math.Min(4000, ("Действие не подтверждено: " + error.Message).Length)]; run.State = "Unknown"; run.UpdatedAt = DateTimeOffset.UtcNow; }
        try
        {
            var actual = await attempts!.ReadByIdAsync(run.Attempt!.Key.ProjectId, run.Id, CancellationToken.None);
            if (actual is not null) run.Attempt = actual;
            if (actual is { State: "Reserved", OwnedByCurrentRuntime: true } && run.Process is null)
            {
                await FinishComponentAction(run, new("Cancelled", null, [], "Действие не передано провайдеру: " + error.Message));
                return; // Confirmed pre-dispatch refusal has no uncertain native callback to replay or reconcile.
            }
            if (actual is { State: "Completed" or "Cancelled" } && ApplicationComponentActionResult.Read(actual) is { } completed)
            {
                lock (gate) { run.Closed = true; run.State = completed.State; run.Error = completed.Error; run.ExitCode = completed.ExitCode; run.Output = completed.Output; run.UpdatedAt = actual.UpdatedAt; }
                return; // A lost completion acknowledgement cannot turn a durable result back into Unknown.
            }
            if (run.Attempt!.State is "Dispatching" or "Managed" or "Starting" or "Closing")
                run.Attempt = await attempts.MarkUnknownAsync(run.Attempt.Key, run.Error!, CancellationToken.None);
            if (run.Process is not null) { run.Process.Stop(); run.Process.Dispose(); }
        }
        catch (Exception cleanup) { lock (gate) run.Error += " Не удалось подтвердить очистку. Проверьте журнал исходной операции: " + cleanup.Message; }
    }

    private void SetActionState(ComponentActionRun run, string state) { lock (gate) { run.State = state; run.UpdatedAt = DateTimeOffset.UtcNow; } }
    private void SetActionOutput(ComponentActionRun run, ProcessView snapshot)
    {
        lock (gate)
        {
            var lines = snapshot.Output.TakeLast(40).Select(line => line[..Math.Min(2000, line.Length)]).ToArray();
            if (!lines.SequenceEqual(run.Output)) run.UpdatedAt = DateTimeOffset.UtcNow;
            run.Output = lines; run.ExitCode = snapshot.ExitCode;
        }
    }
    private static ApplicationComponentActionOperation ActionOperation(ComponentActionRun run) => new(run.Id, run.Action.Component, run.Action.Id,
        run.Action.Contract, run.State, run.UpdatedAt, run.ExitCode, run.Output, run.Error, !run.Closed && !run.CancelRequested && !run.Completion.Task.IsCompleted)
        { StartedAt = run.Attempt?.CreatedAt, CompletedAt = run.Closed && run.State is "Succeeded" or "Failed" or "Cancelled" ? run.Attempt?.UpdatedAt : null };
    private static ApplicationComponentActionOperation ActionOperation(ApplicationLaunchAttempt attempt)
    {
        var action = attempt.Intent.Action ?? throw new InvalidOperationException("Попытка не является отдельным действием.");
        var result = ApplicationComponentActionResult.Read(attempt);
        return new(attempt.Key.Id, action.Component, action.Id, action.Contract, result?.State ?? "Unknown", attempt.UpdatedAt,
            result?.ExitCode, result?.Output ?? [], result is not null ? result.Error : attempt.Error ?? "Предыдущий runtime не передал исход операции. Автоматический повтор запрещён; требуется адресный разбор.",
            false)
            { StartedAt = attempt.CreatedAt, CompletedAt = result is null ? null : attempt.UpdatedAt };
    }
    public ApplicationComponentActionOperation ReadComponentActionOperation(ApplicationLaunchAttempt attempt)
    {
        lock (gate)
        {
            var run = instances.GetValueOrDefault(attempt.Key.TaskId)?.ActionRuns.GetValueOrDefault(attempt.Key.Id);
            return run is null ? ActionOperation(attempt) : ActionOperation(run);
        }
    }
    public async Task<ApplicationComponentActionOperation> CancelComponentActionAsync(ApplicationLaunchAttempt attempt, CancellationToken token)
    {
        ComponentActionRun? run;
        lock (gate)
        {
            run = instances.GetValueOrDefault(attempt.Key.TaskId)?.ActionRuns.GetValueOrDefault(attempt.Key.Id);
            if (run is null || !attempt.OwnedByCurrentRuntime) throw new InvalidOperationException("Нет исходного handle этого runtime; отмена не подтверждена. Сверьте квитанцию, без повторного действия.");
            if (run.Closed || run.Completion.Task.IsCompleted) return ActionOperation(run);
            run.CancelRequested = true; run.State = "Cancelling";
        }
        run.Cancellation.Cancel();
        await run.Completion.Task.WaitAsync(token);
        lock (gate) return ActionOperation(run);
    }
}
