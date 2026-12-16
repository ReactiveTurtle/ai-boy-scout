using System.Collections.Concurrent;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModuleContracts.Applications;

namespace TodoGraph.Plugins.Host;

// Host implementation, deliberately not part of ModuleContracts or exposed through plugin DI/HTTP.
public sealed partial class IsolatedPluginRuntime(PluginCatalog catalog, IServiceScopeFactory scopes, ILogger<IsolatedPluginRuntime> logger)
{
    private readonly ConcurrentDictionary<string, IsolatedPluginSlot> slots = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim restartPreparation = new(1, 1);
    private Guid preparedRestart;
    private KeyValuePair<string, string>[]? restartTargets;
    private bool retirementRecoveryRestart;
    private IDisposable? restartApplicationAdmission;
    public PluginRuntimeStatus? Read(string id) => slots.TryGetValue(id, out var slot) ? slot.Status : null;
    // Internal seam, NOT installation authority or a public plugin capability.
    // The future updater admission holds Exclusive deployment for the whole operation.
    internal async Task PrepareRestartAsync(Guid operation, IReadOnlyDictionary<string, string> expected, TimeSpan deadline, CancellationToken token)
    {
        if (operation == Guid.Empty || expected.Count is < 1 or > 2 || deadline <= TimeSpan.Zero || deadline > TimeSpan.FromMinutes(2))
            throw new ArgumentException("Подготовка restart требует UUID,1–2точных ID/версии и ограниченный deadline.");
        var targets = expected.OrderBy(item => item.Key, StringComparer.Ordinal).ToArray();
        await restartPreparation.WaitAsync(token);
        var prepared = new List<IsolatedPluginSlot>();
        IDisposable? applicationAdmission = null;
        try
        {
            if (preparedRestart != Guid.Empty)
            {
                if (!retirementRecoveryRestart && preparedRestart == operation && restartTargets!.SequenceEqual(targets) && targets.All(item => slots[item.Key].IsRestartPrepared(operation, item.Value))) return;
                throw new InvalidOperationException("Уже подготовлен другой restart либо изменён payload исходного UUID. Подготовленные пакеты не изменены.");
            }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(deadline);
            await using var scope = scopes.CreateAsyncScope();
            applicationAdmission = await scope.ServiceProvider.GetRequiredService<IPluginRestartApplicationAdmission>().EnterAsync(operation, timeout.Token);
            foreach (var (id, version) in targets)
            {
                if (!slots.TryGetValue(id, out var slot)) throw new InvalidOperationException("Не загружен выбранный isolated пакет: " + id);
                await slot.PrepareRestartAsync(operation, version, deadline, timeout.Token); prepared.Add(slot);
            }
            preparedRestart = operation; restartTargets = targets; restartApplicationAdmission = applicationAdmission; applicationAdmission = null;
        }
        catch
        {
            try { foreach (var slot in prepared.AsEnumerable().Reverse()) slot.CancelRestart(operation); }
            finally { applicationAdmission?.Dispose(); }
            throw;
        }
        finally { restartPreparation.Release(); }
    }
    internal async Task PrepareRetirementRecoveryRestartAsync(Guid operation, IReadOnlyDictionary<string, string> expected, CancellationToken token)
    {
        if (operation == Guid.Empty || expected.Count != 2) throw new ArgumentException("Требуется исходная операция и полная retirement пара.");
        var targets = expected.OrderBy(item => item.Key, StringComparer.Ordinal).ToArray();
        await restartPreparation.WaitAsync(token);
        IDisposable? applicationAdmission = null;
        try
        {
            if (preparedRestart != Guid.Empty) throw new InvalidOperationException("Уже подготовлен restart; сначала сверьте его исходный адрес.");
            var evidence = PluginRetirementEvidence.Read(catalog.PackageDirectory);
            var addressed = evidence.Observations.Where(item => expected.ContainsKey(item.RetiredId) || expected.ContainsKey(item.ReplacementId)).ToArray();
            if (addressed.Length == 0 || addressed.Any(item => item.OperationId != operation || !expected.ContainsKey(item.RetiredId) || !expected.ContainsKey(item.ReplacementId)) ||
                evidence.Diagnostics.Any(item => item.KnownIds.Count == 0 || item.KnownIds.Any(expected.ContainsKey)))
                throw new InvalidOperationException("Исходная pending retirement пара не подтверждена; обхода обычной restart проверки нет.");
            if (targets.Any(item => slots.ContainsKey(item.Key)))
                throw new InvalidOperationException("У retirement участника есть private поколение. Отсутствие API/процесса не разрешает recovery restart.");
            await using var scope = scopes.CreateAsyncScope();
            applicationAdmission = await scope.ServiceProvider.GetRequiredService<IPluginRestartApplicationAdmission>().EnterAsync(operation, token);
            preparedRestart = operation; restartTargets = targets; retirementRecoveryRestart = true;
            restartApplicationAdmission = applicationAdmission; applicationAdmission = null;
        }
        catch { applicationAdmission?.Dispose(); throw; }
        finally { restartPreparation.Release(); }
    }
    internal async Task CancelRestartAsync(Guid operation, IReadOnlyDictionary<string, string> expected, CancellationToken token)
    {
        if (operation == Guid.Empty || expected.Count is < 1 or > 2) throw new ArgumentException("Требуется исходный UUID и1–2пакета.");
        var targets = expected.OrderBy(item => item.Key, StringComparer.Ordinal).ToArray();
        await restartPreparation.WaitAsync(token);
        try
        {
            if (preparedRestart != operation || restartTargets is null || !restartTargets.SequenceEqual(targets))
                throw new InvalidOperationException("Требуется полный исходный набор подготовки restart; subset/другой UUID не изменяют admission.");
            if (retirementRecoveryRestart)
            {
                if (targets.Any(item => slots.ContainsKey(item.Key))) throw new InvalidOperationException("Поколение retirement пары появилось; отмена administrative admission не подтверждена.");
                preparedRestart = Guid.Empty; restartTargets = null; retirementRecoveryRestart = false;
                Interlocked.Exchange(ref restartApplicationAdmission, null)?.Dispose();
                return; // Pending evidence still fences both IDs; no DLL or application is resumed.
            }
            // Validate the entire set before changing even one member.
            foreach (var (id, version) in targets)
                if (!slots.TryGetValue(id, out var slot) || !slot.IsRestartPrepared(operation, version))
                    throw new InvalidOperationException("Подготовка restart не соответствует исходным UUID/ID/версиям; доступ не изменён.");
            foreach (var (id, _) in targets) slots[id].CancelRestart(operation);
            preparedRestart = Guid.Empty; restartTargets = null;
            Interlocked.Exchange(ref restartApplicationAdmission, null)?.Dispose();
        }
        finally { restartPreparation.Release(); }
    }
    internal ModuleContracts.Plugins.PluginManifest? Manifest(string id) => slots.TryGetValue(id, out var slot) ? slot.Manifest : null;
    internal async Task StartAsync(CancellationToken token)
    {
        foreach (var (manifest, directory) in catalog.IsolatedPackages())
        {
            var slot = new IsolatedPluginSlot(catalog, manifest, directory, scopes);
            if (!slots.TryAdd(manifest.Id, slot)) throw new InvalidOperationException("Повторный запуск isolated runtime.");
            try { await slot.StartAsync(token); }
            catch (Exception error) when (!token.IsCancellationRequested)
            {
                // A failed constructor/start must not leave partially started writers in a live failed package.
                using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                try { await slot.StopAsync(cleanup.Token); }
                catch { throw new InvalidOperationException("Не удалось завершить частично запущенный isolated plugin " + manifest.Id + ". Host не продолжает запуск с неизвестным живым worker."); }
                slot.Fail("isolated-v1 не загружен: " + error.Message + " Проверьте поддержанные host capabilities/регистрации; подготовьте совместимый пакет либо согласуйте отдельную доработку SDK. Backend startup fallback удалён.");
                logger.LogWarning("Isolated plugin {Id} failed: {Message}", manifest.Id, error.Message);
            }
        }
    }
    internal async Task StopAsync(CancellationToken token)
    {
        // A private worker can hold a mutation admission while awaiting cancellation.
        // Signal BEFORE sequential slot drain; cancellation never releases its lease early.
        await mutationStopping.CancelAsync();
        foreach (var (manifest, _) in catalog.IsolatedPackages().Reverse())
            if (slots.TryGetValue(manifest.Id, out var slot)) await slot.StopAsync(token);
        Interlocked.Exchange(ref restartApplicationAdmission, null)?.Dispose();
    }
    internal Task InvokeAsync(string id, HttpContext http) => slots[id].InvokeAsync(http);
    internal IsolatedLaunchCapabilities? LaunchEngineCapabilities(string id) => slots.TryGetValue(id, out var slot) ? slot.LaunchEngineCapabilities : null;
    internal async Task<IManagedApplicationProcess> StartApplicationAsync(string id, string? packageId, ApplicationProcessRequest request, CancellationToken token)
    {
        if (!slots.TryGetValue(id, out var slot)) throw new InvalidOperationException("Движок не загружен. Проверьте подключение и каталог плагинов.");
        IsolatedExportLease? lease = null; IManagedApplicationProcess? process = null; IsolatedGuardOutcome? error = null;
        try
        {
            lease = await slot.AcquireExportAsync(request.ProjectId, token);
            var engine = lease.Resolve<IApplicationLaunchEngine>();
            if (!engine.Supported || packageId is not null && !engine.SupportsPackageScripts) throw new InvalidOperationException("Движок не поддерживает выбранный путь запуска. Требуется совместимое обновление пакета.");
            var input = request with { Ports = request.Ports.ToArray(), Environment = request.Environment?.ToDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal) };
            process = packageId is null ? await engine.StartAsync(input, token) : await engine.StartPackageScriptAsync(packageId, input, token);
            if (process is null) throw new InvalidOperationException("Движок не вернул управляемый handle.");
            token.ThrowIfCancellationRequested();
            var result = slot.TrackHandle(process, lease); process = null; lease = null; return result;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException) { error = IsolatedGuardOutcome.Failure(exception); }
        finally
        {
            try { process?.Dispose(); }
            catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException) { error = IsolatedGuardOutcome.Failure(exception); }
            finally
            {
                process = null;
                try { if (lease is not null) await lease.DisposeAsync(); }
                catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException) { error = IsolatedGuardOutcome.Failure(exception); }
                finally { lease = null; }
            }
        }
        error!.DemandSuccess(token); throw new InvalidOperationException("Не подтверждён запуск процесса.");
    }
    internal string AssignmentGuardContract(string id) => slots.TryGetValue(id, out var slot) ? slot.AssignmentGuardContract :
        throw new InvalidOperationException("assignment-guard не загружен. Проверьте manifest exports и общий каталог плагинов.");
    internal bool ProviderSupportsIndependentComponents(string id) => slots.TryGetValue(id, out var slot) && slot.LaunchProviderSupportsIndependentComponents;
    internal IReadOnlyList<ApplicationComponentAction> ProviderComponentActions(string id) => slots.TryGetValue(id, out var slot)
        ? slot.LaunchProviderComponentActions : [];
    internal async Task<ApplicationLaunchRecoveryCheck> CheckProviderRecoveryAsync(string id, ApplicationServiceLaunchRequest request, CancellationToken token)
    {
        if (!slots.TryGetValue(id, out var slot)) throw new InvalidOperationException("Launch provider не загружен. Восстановите исходное подключение.");
        ApplicationLaunchRecoveryCheck? result = null; IsolatedGuardOutcome? error = null;
        try
        {
            await using var lease = await slot.AcquireExportAsync(request.ProjectId, token);
            var provider = lease.Resolve<IApplicationLaunchProvider>();
            if (provider.PluginId != id) throw new InvalidOperationException("PluginId восстановления не совпадает с пакетом.");
            await slot.DemandExportProjectAsync(request.ProjectId, token);
            var input = request with { Ports = Array.AsReadOnly(request.Ports.ToArray()), SelectedComponents = request.SelectedComponents is null ? null : Array.AsReadOnly(request.SelectedComponents.ToArray()) };
            var value = await provider.CheckRecoveryAsync(input, token);
            // Only detached bounded SDK values leave the generation; no plugin-owned exception survives its lease.
            if (value is null || value.Fingerprint is not { Length: > 0 and <= 128 } || value.Summary is not { Length: > 0 and <= 4000 })
                throw new InvalidOperationException("Провайдер вернул некорректную проверку восстановления.");
            result = new(value.CanClose, new string(value.Fingerprint.AsSpan()), new string(value.Summary.AsSpan()));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException) { error = IsolatedGuardOutcome.Failure(exception); }
        error?.DemandSuccess(token); token.ThrowIfCancellationRequested(); return result!;
    }
    internal Task<IManagedApplicationProcess> StartProviderAsync(string id, ApplicationServiceLaunchRequest request, CancellationToken token) =>
        StartProviderCoreAsync(id, request, null, token);
    internal Task<IManagedApplicationProcess> StartProviderActionAsync(string id, ApplicationComponentActionRequest request, CancellationToken token)
    {
        var captured = ApplicationComponentActionContracts.Capture(request);
        return StartProviderCoreAsync(id, captured.Service, captured, token);
    }
    private async Task<IManagedApplicationProcess> StartProviderCoreAsync(string id, ApplicationServiceLaunchRequest request,
        ApplicationComponentActionRequest? action, CancellationToken token)
    {
        if (!slots.TryGetValue(id, out var slot)) throw new InvalidOperationException("Launch provider не загружен. Проверьте подключение пакета.");
        IsolatedExportLease? lease = null; IManagedApplicationProcess? process = null; IsolatedGuardOutcome? error = null;
        try
        {
            lease = await slot.AcquireExportAsync(request.ProjectId, token);
            var provider = lease.Resolve<IApplicationLaunchProvider>();
            if (provider.PluginId != id) throw new InvalidOperationException("PluginId launch provider не совпадает с пакетом.");
            if (request.ComponentName is { } component && (!provider.SupportsIndependentComponents || component != request.ServiceName ||
                request.SelectedComponents is not { Count: 1 } || request.SelectedComponents[0] != component))
                throw new InvalidOperationException("Launch provider не поддерживает адресный запуск этого компонента.");
            await slot.DemandExportProjectAsync(request.ProjectId, token);
            token.ThrowIfCancellationRequested();
            var input = request with { Ports = Array.AsReadOnly(request.Ports.ToArray()), SelectedComponents = request.SelectedComponents is null ? null : Array.AsReadOnly(request.SelectedComponents.ToArray()) };
            if (action is not null) ApplicationComponentActionContracts.Demand(provider, action);
            process = (action is null ? await provider.StartAsync(input, token) : await provider.StartActionAsync(action with { Service = input }, token))
                ?? throw new InvalidOperationException("Launch provider не вернул управляемый handle.");
            token.ThrowIfCancellationRequested();
            var result = slot.TrackHandle(process, lease); process = null; lease = null; return result;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException) { error = IsolatedGuardOutcome.Failure(exception); }
        finally
        {
            try { process?.Dispose(); }
            catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException) { error = IsolatedGuardOutcome.Failure(exception); }
            finally
            {
                process = null;
                try { if (lease is not null) await lease.DisposeAsync(); }
                catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException) { error = IsolatedGuardOutcome.Failure(exception); }
                finally { lease = null; }
            }
        }
        error!.DemandSuccess(token); throw new InvalidOperationException("Не подтверждён запуск provider.");
    }
    internal Task ValidateAssignmentAsync(string id, string contract, Guid projectId, ModuleContracts.Plugins.ApprovedPluginAssignment request,
        bool beforeSubmission, CancellationToken token) => slots.TryGetValue(id, out var slot)
        ? slot.ValidateAssignmentAsync(contract, projectId, request, beforeSubmission, token)
        : throw new InvalidOperationException("assignment-guard не загружен. Проверьте каталог плагинов и восстановите пакет.");
    internal void DemandFileRecovery(string id, bool beforePublication, string previousVersion)
    { if (slots.TryGetValue(id, out var slot)) slot.DemandFileRecovery(beforePublication, previousVersion); }

    // Still host-internal: the future admission/IPC layer must hold per-ID + shared deployment locks.
    // No delegate or executable path from a plugin/model/client is accepted by this transactional seam.
    internal Task<PluginRuntimeStatus> ReloadTransactionAsync(PluginPackageTransaction transaction, TimeSpan deadline, CancellationToken token)
    {
        catalog.DemandTransactionTarget(transaction);
        transaction.DemandPrepared(); // Reject stale/corrupt code/journal before stopping the still-running generation.
        if (transaction.Journal.Phase != PluginUpdatePhase.Prepared || !slots.TryGetValue(transaction.Journal.Id, out var slot))
            throw new InvalidOperationException("Транзакция не Prepared или плагин не загружен. Читайте исходную операцию; автоматического повтора нет.");
        return slot.ReloadAsync(transaction.Journal.PreviousVersion, ct =>
        {
            ct.ThrowIfCancellationRequested(); transaction.CaptureQuiescedData();
            ct.ThrowIfCancellationRequested(); transaction.MovePrevious();
            ct.ThrowIfCancellationRequested(); transaction.Publish();
            return Task.CompletedTask;
        }, deadline, token, transaction.MarkExecutionPossible, transaction.Complete, transaction.Journal.OperationId);
    }

    /// <summary>Trusted host-only seam. Not a package installer, durable workflow, or permission to publish arbitrary code.</summary>
    public Task<PluginRuntimeStatus> ReloadAsync(string id, string expectedVersion, Func<CancellationToken, Task> publish,
        TimeSpan deadline, CancellationToken token) => slots.TryGetValue(id, out var slot)
            ? slot.ReloadAsync(expectedVersion, publish, deadline, token)
            : throw new InvalidOperationException("Не подтверждён загруженный isolated-v1 backend. Проверьте каталог/Status; подготовьте совместимый пакет. Новый ID/UI-only/изменение host-контракта требуют явного штатного updater, не fallback к backend startup.");
}

internal sealed class IsolatedPluginLifetime(IsolatedPluginRuntime runtime) : IHostedService
{
    public Task StartAsync(CancellationToken token) => runtime.StartAsync(token);
    public Task StopAsync(CancellationToken token) => runtime.StopAsync(token);
}
