using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Hosting;

namespace TodoGraph.Plugins.Host;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record PluginMaintenanceReceipt(int Format, PluginMaintenanceRequest Request, string State, string Message,
    DateTimeOffset UpdatedAt, WorkspaceQueueWait? Queue = null, bool RestartRequired = false);

internal sealed class PluginMaintenanceController(PluginCatalog catalog, IsolatedPluginRuntime runtime, IHostApplicationLifetime lifetime, string artifacts)
{
    private readonly object sync = new();
    private readonly Dictionary<(string Id, Guid Operation), Task> active = [];
    private readonly PluginRestartController restarts = new(catalog, runtime, lifetime, artifacts);
    private string ReceiptPath(string id, Guid operation) => Path.Combine(catalog.UpdateStore + ".requests", id, operation.ToString("N") + ".json");

    internal PluginMaintenanceReply Dispatch(PluginMaintenanceRequest request)
    {
        if (request.Action is "RestartPrepare" or "RestartRecoverPrepare" or "RestartStatus" or "RestartCancel") return restarts.Dispatch(request);
        Validate(request);
        if (request.Action == "Info") return new("Available", catalog.PackageDirectory, Environment.ProcessId,
            "Локальный updater готов. Только явно установленный isolated-v1 того же ID/ownership; new-ID/изменение dependencies или UI contract требуют явного штатного updater. Backend startup loader удалён: сначала подготовьте explicit isolated-v1. Доступ: тот же Windows user и elevation.");
        if (request.Action == "Recover") catalog.DemandNoRetirement(request.PluginId!);
        lock (sync)
        {
            if (request.Action == "Status") return Status(request.PluginId!, request.OperationId);
            var file = ReceiptPath(request.PluginId!, request.OperationId);
            if (request.Action == "Recover")
            {
                var prior = Read(request.PluginId!, request.OperationId);
                if (prior.State == "Recovered") return Reply(prior);
                if (active.ContainsKey((request.PluginId!, request.OperationId)))
                    throw new InvalidOperationException("Исходная операция ещё выполняется. Восстановление не начато; наблюдайте Status с тем же ID и не повторяйте Update.");
                var journal = Journal(prior);
                if (journal?.Journal.Phase is PluginUpdatePhase.Restored or PluginUpdatePhase.Abandoned)
                {
                    var restored = prior with { State = "Recovered", Message = "Исходный journal уже подтверждает восстановление/отмену до публикации; файловые действия не повторялись.",
                        UpdatedAt = DateTimeOffset.UtcNow, RestartRequired = runtime.Read(request.PluginId!)?.State != "Running" };
                    PluginMaintenanceProtocol.Save(file, restored); return Reply(restored);
                }
                if (journal?.Journal.Phase is PluginUpdatePhase.ExecutionPossible or PluginUpdatePhase.Completed)
                    throw new InvalidOperationException("Новая DLL могла изменить внешние данные. Автоматический откат запрещён; сохраните исходный journal/backup и согласуйте отдельный data-compatible план.");
                Start(prior with { Request = prior.Request with { SessionId = request.SessionId }, State = "Recovering", Message = "Ожидаем host-owned admission для адресного восстановления; текущие файлы ещё не менялись." }, recover: true);
                return Status(request.PluginId!, request.OperationId);
            }
            if (File.Exists(file))
            {
                var prior = Read(request.PluginId!, request.OperationId);
                // Session IDs are diagnostic, not authority or part of the executable payload identity.
                if ((prior.Request with { SessionId = null }) != (request with { SessionId = null }))
                    throw new InvalidOperationException("Operation ID уже связан с другим запросом. Исходная операция не изменена; сначала прочитайте её Status.");
                return Reply(prior); // Even interrupted/failed acceptance is never resubmitted by a transport replay.
            }
            if (active.Count >= 64) throw new InvalidOperationException("Очередь maintenance заполнена; запрос не принят. Дождитесь завершения текущих операций и явно повторите запрос.");
            var receipt = new PluginMaintenanceReceipt(1, request, "Queued", "Запрос сохранён. Host ожидает очередь выбранного плагина; закрытие клиента не отменяет операцию.", DateTimeOffset.UtcNow);
            Start(receipt, recover: false); return Reply(receipt);
        }
    }

    private void Start(PluginMaintenanceReceipt receipt, bool recover)
    {
        PluginMaintenanceProtocol.Save(ReceiptPath(receipt.Request.PluginId!, receipt.Request.OperationId), receipt);
        var key = (receipt.Request.PluginId!, receipt.Request.OperationId);
        // Every task is retained until completion and drained by the host lifetime. Client tokens never own it.
        active.Add(key, Task.Run(async () =>
        {
            try { await PerformAsync(receipt, recover); }
            finally { lock (sync) active.Remove(key); }
        }));
    }

    private async Task PerformAsync(PluginMaintenanceReceipt receipt, bool recover)
    {
        var request = receipt.Request; var id = request.PluginId!; var token = lifetime.ApplicationStopping;
        void Save(string state, string message, WorkspaceQueueWait? queue = null, bool restart = false)
        {
            lock (sync)
            {
                receipt = receipt with { State = state, Message = message, Queue = queue, RestartRequired = restart, UpdatedAt = DateTimeOffset.UtcNow };
                PluginMaintenanceProtocol.Save(ReceiptPath(id, request.OperationId), receipt);
            }
        }
        try
        {
            using var local = await WorkspaceQueueLease.AcquireAsync(Path.Combine(artifacts, "plugin-update-locks", id + ".lock"), request.SessionId!,
                "Plugin " + id + " operation " + request.OperationId, false, wait => Save("WaitingPlugin", "Ожидаем FIFO выбранного plugin ID.", wait), token);
            using var admission = await WorkspaceQueueLease.AcquireAsync(Path.Combine(artifacts, "todograph-update.lock"), request.SessionId!,
                "Plugin " + id + " operation " + request.OperationId, true, wait => Save("WaitingDeployment", "Ожидаем Shared-допуск: полная выкладка имеет приоритет своей FIFO-позиции.", wait), token);
            token.ThrowIfCancellationRequested();
            catalog.DemandNoRetirement(id);
            if (recover)
            {
                var transaction = Journal(receipt);
                if (transaction is not null)
                {
                    var before = transaction.Journal.Phase is PluginUpdatePhase.Preparing or PluginUpdatePhase.Prepared;
                    runtime.DemandFileRecovery(id, before, transaction.Journal.PreviousVersion);
                    Save("Recovering", "Проверяем исходный journal и fingerprints; новая DLL не запускается.");
                    if (before) transaction.AbandonBeforePublication(); else transaction.RestoreBeforeExecution();
                }
                var restart = transaction is not null && runtime.Read(id)?.State != "Running";
                Save("Recovered", restart ? "Файлы восстановлены без запуска DLL. Для подключения восстановленного API нужен отдельный штатный restart host; автоматически он не выполнялся." : "Операция завершена до публикации либо исходные файлы восстановлены. Новая DLL не запускалась.", restart: restart);
                return;
            }
            var status = runtime.Read(id);
            if (status?.State != "Running" || status.Version != request.ExpectedVersion)
                throw new InvalidOperationException("Не подтверждены загруженный isolated-v1 и ожидаемая версия. Проверьте Status/каталог и подготовьте совместимый backend. Новый ID/отключённый пакет требуют отдельного явного действия; backend startup fallback удалён.");
            if (PluginUpdateStartupFence.Read(catalog.PackageDirectory).Any(fence => fence.Id == id))
                throw new InvalidOperationException("Есть незавершённая транзакция этого ID. Восстановите исходную операцию; новый UUID не обходит journal fence.");
            Save("Preparing", "Подготавливаем неизменяемые original/new snapshots; работающий плагин пока не остановлен.");
            var prepared = PluginPackageTransaction.Prepare(catalog.PackageDirectory, catalog.UpdateStore, request.OperationId, id,
                request.ExpectedVersion!, request.PreviousPackagePath!, request.PackagePath!);
            if (prepared.Journal.PreviousPackageHash != request.PreviousHash || prepared.Journal.NextPackageHash != request.PackageHash)
                throw new IOException("Выбранный source package изменился после отправки команды. Код не опубликован; выполните адресное Recover этой операции, затем отдельно выберите актуальный пакет.");
            Save("Running", "Host завершает запросы/workers, выгружает старое поколение, сохраняет данные и обновляет только выбранный пакет.");
            var result = await runtime.ReloadTransactionAsync(prepared, TimeSpan.FromSeconds(120), token);
            Save("Succeeded", "Плагин " + id + " обновлён до " + result.Version + "; host и другие пакеты не перезапускались. Если изменился UI пакета, сохраните черновики и обновите открытые вкладки; автоматической перезагрузки браузера нет.");
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        { Save("Interrupted", "Host останавливается. Исходная операция сохранена; после запуска прочитайте Status. Автоматического повтора/отката нет."); }
        catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException)
        { Save(recover ? "RecoveryRejected" : "Failed", error.Message.Length > 3000 ? error.Message[..3000] : error.Message); }
    }

    internal async Task DrainAsync(CancellationToken token)
    {
        Task[] running; lock (sync) running = active.Values.ToArray();
        await Task.WhenAll(running).WaitAsync(token);
        await restarts.DrainAsync(token);
    }

    private PluginMaintenanceReply Status(string id, Guid operation) => Reply(Read(id, operation));
    private PluginMaintenanceReply Reply(PluginMaintenanceReceipt receipt)
    {
        var request = receipt.Request; var transaction = Journal(receipt); var state = receipt.State; var message = receipt.Message;
        if (!active.ContainsKey((request.PluginId!, request.OperationId)) && state is "Queued" or "WaitingPlugin" or "WaitingDeployment" or "Preparing" or "Running" or "Recovering")
        {
            state = transaction?.Journal.Phase == PluginUpdatePhase.Completed ? "Succeeded" : "Interrupted";
            message = state == "Succeeded" ? "Journal подтверждает завершённое обновление; повторный запуск не выполнялся." : "Прошлый host не подтвердил завершение. Исходная операция сохранена; выполните адресную сверку/Recover, а не Update под новым ID.";
        }
        var runtimeState = runtime.Read(request.PluginId!);
        return new(state, catalog.PackageDirectory, Environment.ProcessId, message, request.PluginId, request.OperationId,
            transaction?.Journal.Phase.ToString(), transaction?.JournalPath, runtimeState?.State, runtimeState?.Version, receipt.Queue, receipt.RestartRequired);
    }
    private PluginPackageTransaction? Journal(PluginMaintenanceReceipt receipt)
    {
        var directory = Path.Combine(catalog.UpdateStore, receipt.Request.PluginId!, receipt.Request.OperationId.ToString("N"));
        PluginCatalog.DemandPlain(directory);
        if (receipt.State == "Preparing" && active.ContainsKey((receipt.Request.PluginId!, receipt.Request.OperationId)) && !File.Exists(Path.Combine(directory, "update-state.json"))) return null;
        return Directory.Exists(directory) ? PluginPackageTransaction.Open(catalog.PackageDirectory, catalog.UpdateStore, receipt.Request.PluginId!, receipt.Request.OperationId) : null;
    }
    private PluginMaintenanceReceipt Read(string id, Guid operation)
    {
        var file = ReceiptPath(id, operation); PluginCatalog.DemandPlain(file);
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (stream.Length > 65536) throw new InvalidDataException("Исходный maintenance receipt повреждён; неизвестная операция не запускается повторно автоматически.");
        var receipt = JsonSerializer.Deserialize<PluginMaintenanceReceipt>(stream, PluginMaintenanceProtocol.Json) ?? throw new InvalidDataException("Empty receipt.");
        Validate(receipt.Request);
        if (receipt.Format != 1 || receipt.Request.PluginId != id || receipt.Request.OperationId != operation || receipt.Request.Action != "Update" ||
            receipt.State is not ("Queued" or "WaitingPlugin" or "WaitingDeployment" or "Preparing" or "Running" or "Succeeded" or "Failed" or "Interrupted" or "Recovering" or "Recovered" or "RecoveryRejected"))
            throw new InvalidDataException("Receipt identity does not match this installation/operation.");
        return receipt;
    }
    private void Validate(PluginMaintenanceRequest request)
    {
        if (!OperatingSystem.IsWindows() || !string.Equals(Path.GetFullPath(request.Catalog), catalog.PackageDirectory, StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException("Maintenance request belongs to a different host/catalog.");
        if (request.Action is not ("Info" or "Status" or "Update" or "Recover")) throw new ArgumentException("Unsupported maintenance action.");
        if (request.SecondPluginId is not null || request.SecondExpectedVersion is not null) throw new ArgumentException("A second ID applies only to explicit restart preparation.");
        if (request.Action == "Info") return;
        if (request.PluginId is null || !Regex.IsMatch(request.PluginId, "^[a-z][a-z0-9-]{1,63}$") || request.OperationId == Guid.Empty)
            throw new ArgumentException("PluginId and stable nonempty OperationId are required.");
        if (request.Action == "Recover" && (request.SessionId is null || !Regex.IsMatch(request.SessionId, "^[a-zA-Z0-9_.:-]{1,160}$")))
            throw new ArgumentException("Recovery requires the current diagnostic SessionId; it is not an authentication token.");
        if (request.Action != "Update") return;
        if (request.SessionId is null || !Regex.IsMatch(request.SessionId, "^[a-zA-Z0-9_.:-]{1,160}$") || !Version.TryParse(request.ExpectedVersion, out _) ||
            request.PackageHash is null || !Regex.IsMatch(request.PackageHash, "^[A-F0-9]{64}$") || request.PreviousHash is null || !Regex.IsMatch(request.PreviousHash, "^[A-F0-9]{64}$"))
            throw new ArgumentException("Exact expected version, immutable package hashes and diagnostic SessionId are required.");
        foreach (var path in new[] { request.PreviousPackagePath, request.PackagePath })
            if (path is null || path.Length > 4096 || !Path.IsPathFullyQualified(path)) throw new ArgumentException("Original package paths must be explicit absolute directories.");
    }
}
