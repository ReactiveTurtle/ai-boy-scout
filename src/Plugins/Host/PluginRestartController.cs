using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Hosting;

namespace TodoGraph.Plugins.Host;

internal sealed record PluginRestartReceipt(int Format, PluginMaintenanceRequest Request, string State, string Message, bool RetirementRecovery = false);

internal sealed class PluginRestartController(PluginCatalog catalog, IsolatedPluginRuntime runtime, IHostApplicationLifetime lifetime, string artifacts)
{
    private readonly object sync = new();
    private Task? active;
    private Guid prepared;
    private string PathFor(Guid id) => Path.Combine(catalog.UpdateStore + ".restarts", id.ToString("N") + ".json");
    private static Dictionary<string, string> Targets(PluginMaintenanceRequest request) => new(StringComparer.Ordinal)
    { [request.PluginId!] = request.ExpectedVersion!, [request.SecondPluginId!] = request.SecondExpectedVersion! };

    internal PluginMaintenanceReply Dispatch(PluginMaintenanceRequest request)
    {
        if (!OperatingSystem.IsWindows() || !string.Equals(request.Catalog, catalog.PackageDirectory, StringComparison.OrdinalIgnoreCase) ||
            request.Action is not ("RestartPrepare" or "RestartRecoverPrepare" or "RestartStatus" or "RestartCancel") || request.OperationId == Guid.Empty)
            throw new ArgumentException("Требуется исходная restart операция этого локального catalog.");
        lock (sync)
        {
            if (request.Action == "RestartStatus") return Reply(Read(request.OperationId));
            DemandLocks(request.SessionId);
            if (request.Action == "RestartCancel")
            {
                var previous = Read(request.OperationId);
                if (previous.State == "RestartCancelled") return Reply(previous);
                if (active is { IsCompleted: false }) throw new InvalidOperationException("Подготовка ещё выполняется; сверьте исходный RestartStatus после bounded drain.");
                if (prepared != request.OperationId || previous.State != "RestartPrepared") throw new InvalidOperationException("Этот host не подтверждает подготовленный restart; файлы/доступ не менялись.");
                Begin(previous with { Request = previous.Request with { SessionId = request.SessionId }, State = "RestartCancelling", Message = "Отменяем только исходный набор restart admission." }, cancel: true);
                return Reply(Read(request.OperationId));
            }
            if (request.SecondPluginId == request.PluginId || request.PluginId is null || request.SecondPluginId is null ||
                !Regex.IsMatch(request.PluginId, "^[a-z][a-z0-9-]{1,63}$") || !Regex.IsMatch(request.SecondPluginId, "^[a-z][a-z0-9-]{1,63}$") ||
                !Version.TryParse(request.ExpectedVersion, out _) || !Version.TryParse(request.SecondExpectedVersion, out _) ||
                request.PackagePath is not null || request.PreviousPackagePath is not null || request.PackageHash is not null || request.PreviousHash is not null)
                throw new ArgumentException("RestartPrepare требует ровно два разных ID/точные версии; путей executable payload здесь нет.");
            if (File.Exists(PathFor(request.OperationId)))
            {
                var previous = Read(request.OperationId);
                if ((previous.Request with { SessionId = null }) != (request with { SessionId = null, Action = "RestartPrepare" })) throw new InvalidOperationException("UUID уже связан с другим restart payload.");
                if (request.Action == "RestartRecoverPrepare")
                {
                    if (!lifetime.ApplicationStarted.IsCancellationRequested) throw new InvalidOperationException("Host ещё не завершил startup; отсутствие поколений не подтверждено.");
                    if (prepared == request.OperationId && previous.RetirementRecovery) return Reply(previous);
                    if (prepared != Guid.Empty || active is { IsCompleted: false } ||
                        previous.State != "RestartPrepared" && !(previous.RetirementRecovery && previous.State == "RestartFailed"))
                        throw new InvalidOperationException("Исходная операция не подтверждает прерванный prepared restart для retirement recovery.");
                    Begin(previous with { Request = previous.Request with { SessionId = request.SessionId }, State = "RestartPreparing",
                        Message = "Проверяем отсутствие поколений исходной pending retirement пары. Ничего не останавливаем.", RetirementRecovery = true }, cancel: false);
                    return Reply(Read(request.OperationId));
                }
                return Reply(previous);
            }
            if (request.Action == "RestartRecoverPrepare") throw new InvalidOperationException("Исходная RestartPrepared receipt отсутствует; новая операция не является recovery.");
            if (prepared != Guid.Empty || active is { IsCompleted: false }) throw new InvalidOperationException("Уже выполняется или ожидает решения другая подготовка restart; используйте её UUID.");
            Begin(new(1, request, "RestartPreparing", "Закрываем новые запросы выбранной пары; живые process handles не завершаются."), cancel: false);
            return Reply(Read(request.OperationId));
        }
    }
    private void Begin(PluginRestartReceipt receipt, bool cancel)
    {
        PluginMaintenanceProtocol.Save(PathFor(receipt.Request.OperationId), receipt);
        active = Task.Run(async () =>
        {
            var admitted = false;
            try
            {
                DemandLocks(receipt.Request.SessionId);
                if (cancel)
                {
                    await runtime.CancelRestartAsync(receipt.Request.OperationId, Targets(receipt.Request), lifetime.ApplicationStopping);
                    lock (sync) prepared = Guid.Empty;
                    Save("RestartCancelled", "Исходная подготовка отменена; запросы пары снова принимаются. Код/данные не публиковались.");
                }
                else
                {
                    if (receipt.RetirementRecovery) await runtime.PrepareRetirementRecoveryRestartAsync(receipt.Request.OperationId, Targets(receipt.Request), lifetime.ApplicationStopping);
                    else await runtime.PrepareRestartAsync(receipt.Request.OperationId, Targets(receipt.Request), TimeSpan.FromSeconds(30), lifetime.ApplicationStopping);
                    admitted = true; DemandLocks(receipt.Request.SessionId);
                    lock (sync) prepared = receipt.Request.OperationId;
                    Save("RestartPrepared", receipt.RetirementRecovery
                        ? "У исходной pending retirement пары нет загруженных поколений; startup fence сохранён. Разрешена только дальнейшая штатная проверка восстановления либо адресная отмена."
                        : "Оба пакета закрыты для новых запросов, запросы/handles завершены. Разрешена только дальнейшая штатная проверка/выкладка либо адресная отмена.");
                }
            }
            catch (Exception error) when (error is not OutOfMemoryException and not StackOverflowException)
            {
                if (admitted)
                {
                    try { await runtime.CancelRestartAsync(receipt.Request.OperationId, Targets(receipt.Request), CancellationToken.None); }
                    catch (Exception cleanup) { Save("RestartBlocked", "Не подтверждена отмена admission: " + cleanup.Message); return; }
                    lock (sync) if (prepared == receipt.Request.OperationId) prepared = Guid.Empty;
                }
                Save("RestartFailed", error.Message);
            }
            void Save(string state, string message)
            {
                lock (sync) PluginMaintenanceProtocol.Save(PathFor(receipt.Request.OperationId), receipt with { State = state, Message = message.Length > 3000 ? message[..3000] : message });
            }
        });
    }
    private PluginRestartReceipt Read(Guid operation)
    {
        var path = PathFor(operation); PluginCatalog.DemandPlain(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (stream.Length > 65536) throw new InvalidDataException("Oversized restart receipt.");
        var receipt = JsonSerializer.Deserialize<PluginRestartReceipt>(stream, PluginMaintenanceProtocol.Json) ?? throw new InvalidDataException("Empty restart receipt.");
        if (receipt.Format != 1 || receipt.Request.OperationId != operation || receipt.Request.Action != "RestartPrepare" ||
            !string.Equals(receipt.Request.Catalog, catalog.PackageDirectory, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Restart receipt identity mismatch.");
        return receipt;
    }
    private PluginMaintenanceReply Reply(PluginRestartReceipt receipt)
    {
        var state = receipt.State;
        if ((state is "RestartPreparing" or "RestartCancelling") && active is not { IsCompleted: false } || state == "RestartPrepared" && prepared != receipt.Request.OperationId)
            return new("RestartInterrupted", catalog.PackageDirectory, Environment.ProcessId, "Предыдущий host не подтверждает admission. Автоматический повтор/публикация запрещены; сохраните исходный receipt и восстановите адресную операцию.", OperationId: receipt.Request.OperationId);
        return new(state, catalog.PackageDirectory, Environment.ProcessId, receipt.Message, receipt.Request.PluginId, receipt.Request.OperationId,
            JournalPath: PathFor(receipt.Request.OperationId));
    }
    internal async Task DrainAsync(CancellationToken token)
    { Task? task; lock (sync) task = active; if (task is not null) await task.WaitAsync(token); }

    private void DemandLocks(string? session)
    {
        if (session is null || !Regex.IsMatch(session, "^[a-zA-Z0-9_.:-]{1,160}$")) throw new ArgumentException("Требуется текущий SessionId штатного updater.");
        foreach (var name in new[] { "todograph-update.lock", "build-test.lock" })
        {
            var path = Path.Combine(artifacts, name); PluginCatalog.DemandPlain(path);
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
            {
                if (stream.Length > 8192) throw new InvalidDataException("Invalid workspace lock metadata.");
                using var document = JsonDocument.Parse(stream); var root = document.RootElement;
                if (root.GetProperty("sessionId").GetString() != session || root.GetProperty("mode").GetString() != "Exclusive")
                    throw new UnauthorizedAccessException("Restart admission требует обе Exclusive-блокировки текущей сессии, не metadata другой операции.");
            }
            try
            {
                using var probe = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
                throw new UnauthorizedAccessException("Workspace lease не удерживается; оставшаяся metadata не разрешает restart admission.");
            }
            catch (IOException error) when ((error.HResult & 0xFFFF) is 32 or 33) { }
        }
    }
}
