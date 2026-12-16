using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Plugins;
using ModuleContracts.Applications;

namespace TodoGraph.Plugins.Host;

internal sealed class IsolatedPluginSlot(PluginCatalog catalog, PluginManifest manifest, string directory, IServiceScopeFactory hostScopes)
{
    private readonly object sync = new();
    private readonly SemaphoreSlim maintenance = new(1, 1);
    private IsolatedPluginGeneration? generation;
    private PluginRuntimeStatus status = new(manifest.Id, manifest.Version, "Starting", null, 0);
    private int requests;
    private TaskCompletionSource drained = Complete();
    internal PluginManifest Manifest { get; private set; } = manifest;
    internal PluginRuntimeStatus Status
    {
        get
        {
            lock (sync)
            {
                if (status.State == "Running" && generation?.IsStopping == true)
                    status = status with { State = "Failed", Message = "Приватный host плагина остановлен, в том числе при ошибке worker. Проверьте пакет и используйте штатное восстановление/restart." };
                return status;
            }
        }
    }
    private void State(string state, string? message = null)
    {
        lock (sync) status = status with { State = state, Message = message, Version = Manifest.Version };
    }

    internal async Task StartAsync(CancellationToken token)
    {
        var next = IsolatedPluginGeneration.Load(catalog, Manifest, directory, hostScopes);
        generation = next; // Retain a partially started generation for controlled shutdown, not a second writer.
        await next.StartAsync(Manifest, token);
        State("Running");
    }

    private IsolatedPluginGeneration? Acquire(Guid? expectedGeneration = null)
    {
        lock (sync)
        {
            if (Status.State != "Running" || generation is null || expectedGeneration is { } id && generation.Id != id) return null;
            if (requests++ == 0) drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
            return generation;
        }
    }
    private void Release() { lock (sync) { if (--requests == 0) drained.TrySetResult(); } }
    private readonly HashSet<IsolatedManagedProcess> exportedHandles = [];
    private Guid restartAdmission;
    internal IsolatedManagedProcess TrackHandle(IManagedApplicationProcess process, IsolatedExportLease lease)
    {
        lock (sync)
        {
            if (Status.State is not ("Running" or "Draining")) throw new InvalidOperationException("Host завершает работу; новый handle не принимается.");
            var handle = new IsolatedManagedProcess(process, lease, ReleaseHandle);
            exportedHandles.Add(handle); return handle;
        }
    }
    private void ReleaseHandle(IsolatedManagedProcess handle) { lock (sync) exportedHandles.Remove(handle); }
    internal IsolatedLaunchCapabilities? LaunchEngineCapabilities { get { lock (sync) return Status.State == "Running" ? generation?.LaunchEngineCapabilities : null; } }
    internal bool LaunchProviderSupportsIndependentComponents { get { lock (sync) return Status.State == "Running" && generation?.LaunchProviderSupportsIndependentComponents == true; } }
    internal IReadOnlyList<ApplicationComponentAction> LaunchProviderComponentActions
    { get { lock (sync) return Status.State == "Running" ? generation?.LaunchProviderComponentActions ?? [] : []; } }
    internal async Task<IsolatedExportLease> AcquireExportAsync(Guid projectId, CancellationToken token, Guid? expectedGeneration = null)
    {
        var current = Acquire(expectedGeneration) ?? throw new InvalidOperationException(expectedGeneration.HasValue
            ? "Плагин обслуживается, не загружен или поколение вызывающего import устарело; новые действия не принимаются. Перечитайте состояние без автоматического повтора mutation."
            : "Плагин обслуживается или не загружен; новые действия не принимаются. Повторите после восстановления.");
        try
        {
            await DemandExportProjectAsync(projectId, token);
            return new IsolatedExportLease(current, Release);
        }
        catch { Release(); throw; }
    }
    internal async Task DemandExportProjectAsync(Guid projectId, CancellationToken token)
    {
        await using var scope = hostScopes.CreateAsyncScope();
        var state = await catalog.ProjectCatalog(projectId, scope.ServiceProvider.GetRequiredService<IPluginProjectSettings>(), token);
        if (!catalog.Allows(Manifest.Id, projectId) || !state.Plugins.Any(item => item.Id == Manifest.Id && item.Enabled))
            throw new UnauthorizedAccessException("Плагин недоступен проекту или выключен; исполнение не запущено.");
    }

    internal string AssignmentGuardContract
    {
        get
        {
            lock (sync) return Status.State == "Running" && generation?.AssignmentGuardContract is { } contract ? contract :
                throw new InvalidOperationException("assignment-guard недоступен: проверьте каталог/состояние обслуживания плагина и повторите действие после восстановления.");
        }
    }

    internal async Task ValidateAssignmentAsync(string contract, Guid projectId, ApprovedPluginAssignment request, bool beforeSubmission, CancellationToken token)
    {
        if (request.PluginId != Manifest.Id) throw new InvalidOperationException("Согласованное действие адресовано другому плагину.");
        var current = Acquire() ?? throw new InvalidOperationException("Плагин обслуживается или не загружен. Дождитесь завершения обслуживания и повторите исходное действие.");
        IsolatedGuardOutcome outcome;
        try
        {
            // No generic provider fallback. Ownership and effective dependencies/settings are host checks,
            // repeated after admission; an export declaration is neither authorization nor enablement.
            await using (var scope = hostScopes.CreateAsyncScope())
            {
                var state = await catalog.ProjectCatalog(projectId, scope.ServiceProvider.GetRequiredService<IPluginProjectSettings>(), token);
                if (!catalog.Allows(Manifest.Id, projectId) || !state.Plugins.Any(item => item.Id == Manifest.Id && item.Enabled))
                    throw new UnauthorizedAccessException("Плагин выключен или недоступен проекту. Проверьте принадлежность/настройки плагина; исполнение не запущено.");
            }
            if (current.AssignmentGuardContract != contract) throw new InvalidOperationException("Контракт плагина изменился; согласуйте актуальное предложение.");
            outcome = await current.ValidateAssignmentAsync(Manifest.Id, contract, projectId, request, beforeSubmission, token);
        }
        finally { current = null; Release(); }
        outcome.DemandSuccess(token);
    }

    internal async Task InvokeAsync(HttpContext http)
    {
        var current = Acquire();
        if (current is null)
        {
            await Results.Json(new { code = "PluginRuntimeUnavailable", pluginId = Manifest.Id, state = Status.State,
                error = Status.Message ?? "Плагин ожидает завершения обслуживания; другие возможности доступны." }, statusCode: 503).ExecuteAsync(http);
            return;
        }
        IDisposable? commandAdmission = null;
        try
        {
            http.Features.Set<PluginPublicCommandContext>(null);
            http.Features.Set<PluginPublicReadContext>(null);
            if (http.Request.Headers.ContainsKey(PluginCatalog.PublicReadHeader) || http.Request.Headers.ContainsKey(PluginCatalog.PublicCommandHeader) ||
                PluginPublicApiDeclaration.RequiresCommandAdmission(Manifest, http.Request))
            {
                await using var admissionScope = hostScopes.CreateAsyncScope();
                commandAdmission = await catalog.DemandPublicCallAsync(Manifest.Id, Manifest, http, admissionScope.ServiceProvider);
            }
        }
        catch (Exception error) when (error is UnauthorizedAccessException or ArgumentException or InvalidOperationException or KeyNotFoundException)
        {
            try { commandAdmission?.Dispose(); } finally { current = null; Release(); }
            await Results.Json(new { code = "PluginPublicApiUnavailable", pluginId = Manifest.Id, error = error.Message },
                statusCode: error is UnauthorizedAccessException ? 403 : error is ArgumentException ? 400 : error is KeyNotFoundException ? 404 : 409).ExecuteAsync(http);
            return;
        }
        catch { try { commandAdmission?.Dispose(); } finally { current = null; Release(); } throw; }
        AsyncServiceScope scope;
        try { scope = current.Services.CreateAsyncScope(); }
        catch { try { commandAdmission?.Dispose(); } finally { current = null; Release(); } throw; }
        // Register before plugin callbacks: ASP.NET invokes OnCompleted in reverse order. Keep the
        // generation and scopes alive until plugin response callbacks finish, not just the handler.
        try { http.Response.OnCompleted(async () => { try { await scope.DisposeAsync(); } finally { try { commandAdmission?.Dispose(); } finally { Release(); } } }); }
        catch { try { await scope.DisposeAsync(); } finally { try { commandAdmission?.Dispose(); } finally { Release(); } } throw; }
        var services = http.RequestServices; var endpoint = http.GetEndpoint();
        var values = http.Request.RouteValues; var path = http.Request.Path; var pathBase = http.Request.PathBase;
        var prefix = new PathString("/api/plugins/" + Manifest.Id);
        try
        {
            if (!http.Request.Path.StartsWithSegments(prefix, out var remaining)) throw new InvalidOperationException("Неверный адрес isolated plugin.");
            http.RequestServices = scope.ServiceProvider; http.SetEndpoint(null); http.Request.RouteValues = new();
            http.Request.Path = remaining.HasValue ? remaining : "/"; http.Request.PathBase = pathBase.Add(prefix);
            await current.InvokeAsync(http);
        }
        finally
        {
            http.RequestServices = services; http.SetEndpoint(endpoint); http.Request.RouteValues = values;
            http.Request.Path = path; http.Request.PathBase = pathBase;
        }
    }

    // Host-internal maintenance seam only; no HTTP/model/plugin caller gets file replacement authority.
    internal async Task<PluginRuntimeStatus> ReloadAsync(string expectedVersion, Func<CancellationToken, Task> publish,
        TimeSpan deadline, CancellationToken token, Action? beforeExecute = null, Action? afterStart = null, Guid? operationId = null)
    {
        await maintenance.WaitAsync(token);
        try
        {
            if (Status.State != "Running" || expectedVersion != Manifest.Version)
                throw new InvalidOperationException("Версия/состояние плагина изменились. Сначала перечитайте состояние обслуживания.");
            catalog.DemandIsolatedMaintenance(Manifest, directory, operationId);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(deadline);
            State("Draining", "Ожидаем завершения запросов плагина.");
            Task wait; lock (sync) wait = drained.Task;
            try { await wait.WaitAsync(timeout.Token); }
            catch (OperationCanceledException)
            {
                State("Running"); // Workers and files have not been touched.
                throw;
            }
            State("Stopping", "Ожидаем фактического завершения фоновой работы.");
            try
            {
                await generation!.StopAsync(timeout.Token);
                var weak = await RetireAsync();
                // Allow producer completion frames to unwind before measuring cooperative collection.
                await Task.Delay(50, timeout.Token);
                for (var attempt = 0; attempt < 20 && weak.IsAlive; attempt++) Collect();
                if (weak.IsAlive) throw new InvalidOperationException("Старая сборка удерживается в памяти. Новая не загружена; требуется штатный restart и проверка reload-совместимости пакета.");
                State("Publishing", "Плагин остановлен; выполняется host-owned maintenance.");
                await publish(timeout.Token);
                var next = catalog.ReadIsolatedReplacement(Manifest, directory);
                timeout.Token.ThrowIfCancellationRequested();
                beforeExecute?.Invoke(); // Durable intent MUST precede Load/constructor/ConfigureServices.
                Manifest = next;
                State("Starting");
                await StartAsync(timeout.Token);
                if (Status.State != "Running") throw new InvalidOperationException("Новый private host не подтвердил готовность. Автоматического rollback нет.");
                afterStart?.Invoke();
                lock (sync) status = status with { RetiredGenerations = status.RetiredGenerations + 1 };
                return Status;
            }
            catch (Exception error)
            {
                State("Blocked", "Обслуживание не подтверждено: " + error.Message + " Новое исполнение не возобновляется автоматически; нужен штатный publisher/recovery или restart.");
                throw;
            }
        }
        finally { maintenance.Release(); }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private async Task<WeakReference> RetireAsync()
    {
        var old = generation!; var weak = old.Context;
        await old.DisposeAsync(); generation = null;
        return weak;
    }

    internal async Task StopAsync(CancellationToken token)
    {
        await maintenance.WaitAsync(token);
        try
        {
            State("Stopping");
            // Full host shutdown only. Scoped ReloadAsync never stops active process handles.
            IsolatedManagedProcess[] handles; lock (sync) handles = exportedHandles.ToArray();
            foreach (var handle in handles) handle.Dispose();
            Task wait; lock (sync) wait = drained.Task;
            await wait.WaitAsync(token);
            if (generation is not null) { await generation.StopAsync(token); await RetireAsync(); }
            State("Stopped");
        }
        finally { maintenance.Release(); }
    }
    internal void Fail(string message) => State("Failed", message);
    internal void DemandFileRecovery(bool beforePublication, string previousVersion)
    {
        lock (sync)
        {
            if (beforePublication && Status.State == "Running" && Manifest.Version == previousVersion) return;
            if (generation is not null || requests != 0)
                throw new InvalidOperationException("Поколение ещё существует или его остановка не подтверждена. Файлы не восстановлены: сначала явно выполните штатную остановку/restart, затем восстановление исходной операции.");
        }
    }
    private static TaskCompletionSource Complete() { var result = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); result.SetResult(); return result; }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Collect() { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); }

    // Platform-only precondition for a later coordinated updater. No file publication,
    // worker stop, DLL unload or implicit termination of live process handles here.
    internal async Task PrepareRestartAsync(Guid operation, string expectedVersion, TimeSpan deadline, CancellationToken token)
    {
        if (operation == Guid.Empty) throw new ArgumentException("Требуется исходный UUID подготовки restart.");
        await maintenance.WaitAsync(token);
        try
        {
            lock (sync)
            {
                if (restartAdmission == operation && status.State == "RestartPrepared") return;
                if (restartAdmission != Guid.Empty || Status.State != "Running" || Manifest.Version != expectedVersion)
                    throw new InvalidOperationException("Версия/состояние плагина изменились или уже подготовлен другой restart.");
                catalog.DemandIsolatedMaintenance(Manifest, directory);
                if (exportedHandles.Count != 0)
                    throw new InvalidOperationException("Есть живые process handles. Restart не подготовлен; процессы не завершались. Завершите только нужный запуск штатным exact Stop либо отложите обновление.");
                restartAdmission = operation;
                status = status with { State = "Draining", Message = "Подготовка согласованного restart; новые запросы выбранного пакета не принимаются." };
            }
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(deadline);
                Task wait; lock (sync) wait = drained.Task;
                await wait.WaitAsync(timeout.Token);
                lock (sync)
                {
                    // A request admitted before Draining could have returned a handle.
                    // Its lease must really end; zero handles alone is not sufficient.
                    if (requests != 0 || exportedHandles.Count != 0) throw new InvalidOperationException("Запросы/handles ещё не завершены; restart не подготовлен.");
                    catalog.DemandIsolatedMaintenance(Manifest, directory);
                    status = status with { State = "RestartPrepared", Message = "Новые запросы закрыты; запросы и process handles завершены. Ожидается штатный updater или адресная отмена." };
                }
            }
            catch
            {
                lock (sync) { restartAdmission = Guid.Empty; status = status with { State = "Running", Message = null }; }
                throw;
            }
        }
        finally { maintenance.Release(); }
    }
    internal void CancelRestart(Guid operation)
    {
        lock (sync)
        {
            if (restartAdmission != operation || status.State != "RestartPrepared")
                throw new InvalidOperationException("Не подтверждена подготовка restart с этим UUID. Другой admission не изменён.");
            restartAdmission = Guid.Empty;
            status = status with { State = "Running", Message = null };
        }
    }
    internal bool IsRestartPrepared(Guid operation, string version)
    {
        lock (sync) return operation != Guid.Empty && restartAdmission == operation && status.State == "RestartPrepared" && Manifest.Version == version;
    }
}

public sealed record PluginRuntimeStatus(string Id, string Version, string State, string? Message, int RetiredGenerations);
