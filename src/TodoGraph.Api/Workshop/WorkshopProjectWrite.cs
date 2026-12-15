using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.VisualStudio.SolutionPersistence.Serializer;
using ModuleContracts.Inbox;
using TodoGraph.PluginSupport;

namespace TodoGraph.Api.Workshop;

// Projection contains only the human decision context, not internal file bytes or host command envelopes.
public sealed record WorkshopBuildWriteReport(Guid RequestId, string Key, string Plugin, string Status, string Message,
    string Fingerprint, IReadOnlyList<string> Files, string RequestMessage, long? InboxRequestId)
{
    public long? RepairRequestId { get; init; }
    public string? RepairMessage { get; init; }
}
internal sealed record WorkshopBuildWriteIntent(Guid RequestId, string Key, string Relative, string ExpectedRevision, string ContentHash);
internal sealed record WorkshopBuildWriteState(WorkshopBuildWriteIntent Intent, WorkshopBuildWriteReport Report, bool Dispatched = false,
    string? SessionId = null, bool RepairDispatched = false);
internal sealed record WorkshopBuildWriteFence(Guid RequestId, string Journal, string Key);

/// <summary>Host source-write admission. No installer, plugin execution or new model capability.</summary>
internal sealed partial class WorkshopProjectWrite(string platform, string fenceRoot, IInboxTextRequests? inbox, string? nativeSession,
    WorkshopBuildIntegrationProcess? process = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal async Task<PluginReceipt?> WriteAsync(Guid id, WorkshopSourcePlugin plugin, string relative, string expectedRevision,
        string content, string receipts, Func<CancellationToken, Task> demandCurrent, CancellationToken token)
    {
        if (plugin.OwnerId != "todograph") return null;
        if (id == Guid.Empty || !PluginGit.Same(platform, plugin.Repository)) throw new UnauthorizedAccessException("Неверный исходный запрос/корень TodoGraph.");
        var path = WorkshopFileTools.PathFor(plugin, relative);
        var journalPath = Path.Combine(receipts, "integrations");
        var intent = new WorkshopBuildWriteIntent(id, plugin.Key, relative, expectedRevision, Digest(Encoding.UTF8.GetBytes(content)));
        WorkshopBuildWriteState state;
        using (var admission = FenceLease(plugin))
        {
            var prior = await Read<WorkshopBuildWriteState>(Flow(journalPath, id), token);
            if (prior is not null && prior.Intent != intent) throw new InvalidOperationException("RequestId интеграции уже использован с другими аргументами; исходный intent сохранён.");
            await DemandFence(plugin, journalPath, id, token);
            // Exact legacy ordinary receipts keep their original payload/replay semantics.
            if (prior is null && File.Exists(Path.Combine(receipts, id.ToString("N") + ".json"))) return null;
            if (prior is null)
            {
                if (!Path.GetExtension(path).Equals(".csproj", StringComparison.OrdinalIgnoreCase)) return null;
                if (File.Exists(path) && await Registered(plugin, path, token)) return null;
                await demandCurrent(token);
                var plan = await WorkshopBuildIntegrationPlanner.PrepareAsync(platform, plugin, relative, expectedRevision, content, token);
                await new WorkshopBuildIntegrationJournal(journalPath).ProposeAsync(id, plan, token);
                var message = $"Мастерская: включение source-проекта плагина «{plugin.Name}» ({plugin.Id}) проекта «{plugin.OwnerName}» ({plugin.ProjectId}).\n" +
                    "Host после согласия повторно проверит источник и запишет ровно три файла под общей блокировкой сборок:\n" +
                    string.Join("\n", plan.Files.Select(file => "• " + file.Path)) +
                    "\nЭто включает project в обычную сборку; сам запрос не выполняет сборку/код плагина, установку, включение, rebase или запуск приложения. " +
                    "До согласия новый .csproj не записывается. При частичной записи — сверка и отдельное согласие на repair, без слепого rollback.\n" +
                    "Для согласия ответьте точно: Включить в сборку " + plan.Fingerprint +
                    "\nДругие варианты: Отказаться / Отложить / Отмена. Исходники и исходный запрос сохранятся.";
                state = new(intent, new(id, plugin.Key, plugin.Name, "Publishing", "Запрос подготовлен; сохранение обращения в AInbox ещё не подтверждено.",
                    plan.Fingerprint, plan.Files.Select(file => file.Path).ToArray(), message, null), SessionId: nativeSession);
                // A durable global fence precedes exposure of an awaitable plan; a crash cannot
                // turn partial enrollment into a normal write in another chat/turn.
                await Write(FencePath(plugin), new WorkshopBuildWriteFence(id, journalPath, plugin.Key), token);
                await Save(journalPath, state, token);
            }
            else state = prior;
        }
        FileStream? active;
        var activePath = Path.Combine(journalPath, id.ToString("N") + "-active.lock"); PluginGit.DemandPlain(activePath);
        try { active = new FileStream(activePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read); }
        catch (IOException error) when ((error.HResult & 0xFFFF) is 32 or 33)
        { return Receipt(await Read<WorkshopBuildWriteState>(Flow(journalPath, id), token) ?? state); }
        using var operation = active;
        state = await Read<WorkshopBuildWriteState>(Flow(journalPath, id), token) ?? throw new IOException("Исходный intent интеграции исчез.");
        if (state.Report.Status == "Completed") return await Completed();
        if (state.Dispatched || state.Report.Status is "Unknown" or "Rejected" or "Deferred" or "Cancelled") return Receipt(state);
        var kernel = new WorkshopBuildIntegrationJournal(journalPath);
        try
        {
            await demandCurrent(token);
            if (inbox is null)
            {
                state = state with { Report = state.Report with { Status = "Blocked", Message = "AInbox не подключён: запрос не сохранён и не доставлен. Подключите HTTP-адаптер и восстановите тот же запрос; source не записан." } };
                await Save(journalPath, state, token); return Receipt(state);
            }
            InboxTextRequest request;
            if (state.Report.InboxRequestId is { } saved) request = await Original(saved);
            else
            {
                request = await inbox.PublishAsync(new("workshop-build-" + id.ToString("N"), "Мастерская: включить проект в сборку", state.Report.RequestMessage, state.SessionId), token);
                await kernel.BindRequestAsync(id, request, repair: false, token);
            }
            state = state with { Report = state.Report with { InboxRequestId = request.Id, Status = "Waiting", Message = "Обращение сохранено в AInbox. Ожидается ваш адресный ответ; это не подтверждение доставки в Telegram." } };
            await Save(journalPath, state, token);
            while (request.Status == "pending")
            {
                await Task.Delay(500, token); await demandCurrent(token);
                request = await Original(request.Id);
            }
            if (request.Status is not ("answered" or "applied") || request.Reply?.Text != "Включить в сборку " + state.Report.Fingerprint)
            {
                var status = request.Reply?.Text switch { "Отказаться" => "Rejected", "Отложить" => "Deferred", "Отмена" => "Cancelled", _ => request.Status == "cancelled" ? "Cancelled" : "Rejected" };
                state = state with { Report = state.Report with { Status = status, Message = "Интеграция не разрешена/отложена. Три файла не записаны; новое обращение в обход этого решения не создаётся." } };
                await Save(journalPath, state, token);
                if (request.Status == "answered")
                {
                    try
                    {
                        if (status is "Deferred" or "Cancelled") await inbox.CancelAsync(request.Id, token);
                        else await inbox.ResolveAsync(request.Id, "rejected", "Точного согласия на source-интеграцию нет. Файлы не записаны, повторное согласие не запрашивается.", token);
                    }
                    catch (Exception error) when (error is HttpRequestException or IOException or NotSupportedException or OperationCanceledException)
                    {
                        state = state with { Report = state.Report with { Message = state.Report.Message + " Подтверждение закрытия в AInbox не получено: " + error.Message + ". Решение сохранено; нужна сверка того же обращения, не новый запрос." } };
                        await Save(journalPath, state, CancellationToken.None);
                    }
                }
                return Receipt(state);
            }
            await demandCurrent(token);
            // Durable dispatch before starting a process: loss of ack can only lead
            // to addressed reconciliation, never a second apply on exact tool replay.
            state = state with { Dispatched = true, Report = state.Report with { Status = "Queued", Message = "Согласие получено. Ожидаем очередь сборок, затем повторно проверим условия перед записью." } };
            await Save(journalPath, state, token);
            var result = await (process ?? new WorkshopBuildIntegrationProcess(platform)).RunAsync(id, "apply", journalPath, plugin, request, async ct =>
            {
                await demandCurrent(ct);
                var current = await Original(request.Id);
                if (current.Status is not ("answered" or "applied") || current.Reply?.Text != "Включить в сборку " + state.Report.Fingerprint)
                    throw new UnauthorizedAccessException("Адресное согласие больше не действует; запись остановлена.");
            }, token);
            state = state with { Report = state.Report with { Status = result.Confirmed && result.State == "Completed" ? "Completed" : "Unknown",
                Message = result.Confirmed && result.State == "Completed" ? "Source-проект включён в registry/solution. Плагин не установлен, не включён и не запущен; проверки поведения ещё нужны."
                    : "Исход интеграции требует адресной сверки; автоматического повтора нет. " + result.Error } };
            await Save(journalPath, state, token);
            // Resolve is an acknowledgement, not permission or another source mutation.
            // Failure cannot turn committed files into an apply replay.
            if (state.Report.Status == "Completed")
            {
                try { await inbox.ResolveAsync(request.Id, "applied", "Подтверждена только source-интеграция трёх файлов; без установки и запуска.", token); }
                catch (Exception error) when (error is HttpRequestException or IOException or NotSupportedException or OperationCanceledException)
                {
                    state = state with { Report = state.Report with { Message = state.Report.Message + " Подтверждение применения в AInbox не сохранено: " + error.Message + ". Сверьте то же обращение, не повторяйте запись." } };
                    await Save(journalPath, state, CancellationToken.None);
                }
                return await Completed();
            }
            return Receipt(state);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            state = state with { Report = state.Report with { Status = state.Dispatched ? "Unknown" : "Interrupted", Message = "Операция остановлена. Исходный запрос/план сохранён. После запуска процесса — только адресная сверка без повторного apply." } };
            await Save(journalPath, state, CancellationToken.None); throw;
        }
        catch (Exception error) when (error is IOException or HttpRequestException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
        {
            state = state with { Report = state.Report with { Status = "Unknown", Message = "Результат/публикация не подтверждены: " + error.Message + ". Сверьте исходный запрос; новый UUID не разрешает повтор." } };
            await Save(journalPath, state, CancellationToken.None); return Receipt(state);
        }

        async Task<InboxTextRequest> Original(long requestId)
        {
            var request = await inbox!.GetAsync(requestId, token) ?? throw new IOException("Исходное обращение AInbox отсутствует.");
            if (request.Id != requestId || request.ExternalId != "workshop-build-" + id.ToString("N")) throw new IOException("AInbox ID относится к другому запросу.");
            return request;
        }
        async Task<PluginReceipt> Completed() => await MutationJournal.Execute(receipts, id, new { kind = "write", key = plugin.Key, relative, expectedRevision, content },
            _ => Task.FromResult<object>(new { plugin.Key, plugin.OwnerId, plugin.Id, path = relative, revision = intent.ContentHash }), token);
    }

    private async Task DemandFence(WorkshopSourcePlugin plugin, string journal, Guid id, CancellationToken token)
    {
        var fence = await Read<WorkshopBuildWriteFence>(FencePath(plugin), token);
        if (fence is null) return;
        if (fence.Key != plugin.Key) throw new IOException("Fence относится к другому source-пакету; запись не разрешена.");
        if (fence.RequestId == id && PluginGit.Same(fence.Journal, journal)) return;
        var previous = await Read<WorkshopBuildWriteState>(Flow(fence.Journal, fence.RequestId), token);
        if (previous?.Report.Status != "Completed") throw new UnauthorizedAccessException("У этого source-пакета есть незавершённая/отклонённая интеграция " + fence.RequestId + ". Нужна адресная сверка исходного плана, не новый UUID/turn/обычная запись.");
    }
    private async Task<bool> Registered(WorkshopSourcePlugin plugin, string project, CancellationToken token)
    {
        var modules = await Read<JsonElement>(Path.Combine(platform, "src/Modules/modules.json"), token);
        var relative = Path.GetRelativePath(platform, project).Replace('\\', '/');
        var all = modules.GetProperty("shared").EnumerateArray().Concat(modules.GetProperty("hosts").EnumerateArray())
            .Concat(modules.GetProperty("modules").EnumerateObject().SelectMany(group => group.Value.EnumerateArray())).ToArray();
        var matches = all.Count(value => PluginGit.Same(Path.Combine(platform, value.GetString()!), project));
        if (matches == 0) return false;
        if (matches != 1) throw new InvalidOperationException("Project имеет неоднозначную классификацию. Нужна отдельная адресная интеграция.");
        using var stream = new MemoryStream(await File.ReadAllBytesAsync(Path.Combine(platform, "BoyScout.sln"), token));
        var solution = await SolutionSerializers.SlnFileV12.OpenAsync(stream, token);
        if (solution.FindProject(relative) is null) throw new InvalidOperationException("Классификация неполна: project отсутствует в solution. Нужна сверка, не обычная запись.");
        return true;
    }
    internal static async Task<IReadOnlyList<WorkshopBuildWriteReport>> ReportsAsync(string receipts, CancellationToken token)
    {
        var directory = Path.Combine(receipts, "integrations"); PluginGit.DemandPlain(directory);
        if (!Directory.Exists(directory)) return [];
        var reports = new List<WorkshopBuildWriteReport>();
        foreach (var path in Directory.GetFiles(directory, "*-flow.json").Order(StringComparer.Ordinal))
        {
            try
            {
                var item = await Read<WorkshopBuildWriteState>(path, token) ?? throw new IOException("Пустой intent интеграции.");
                if (item.Intent.RequestId == Guid.Empty || item.Report.RequestId != item.Intent.RequestId || item.Report.Files is null || item.Report.Message is null || item.Report.RequestMessage is null)
                    throw new JsonException("Неполная проекция интеграции.");
                reports.Add(item.Report);
            }
            catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
            {
                Guid.TryParseExact(Path.GetFileName(path).Split('-')[0], "N", out var id);
                reports.Add(new(id, "", "Source-интеграция", "Unknown", "Не удалось прочитать сохранённый отчёт интеграции. История чата сохранена; восстановите доступ к исходной квитанции, не повторяйте запись. " + error.Message,
                    "", [], "План и адрес обращения не подтверждены. Решение и применение недоступны до восстановления исходных данных; обход новым UUID не разрешён.", null));
            }
        }
        return reports;
    }
    private string FencePath(WorkshopSourcePlugin plugin) => Path.Combine(fenceRoot, PluginGit.Digest(PluginGit.Address(platform) + "\0" + plugin.ProjectId.ToString("N") + "\0" + plugin.Key) + ".json");
    private FileStream FenceLease(WorkshopSourcePlugin plugin)
    {
        PluginGit.DemandPlain(fenceRoot); Directory.CreateDirectory(fenceRoot); PluginGit.DemandPlain(fenceRoot);
        var path = FencePath(plugin) + ".lock"; PluginGit.DemandPlain(path);
        return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
    }
    private static PluginReceipt Receipt(WorkshopBuildWriteState state) => new(state.Intent.RequestId, state.Report.Status, state.Report.Message, state.Report);
    private static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static string Flow(string journal, Guid id) => Path.Combine(journal, id.ToString("N") + "-flow.json");
    private static Task Save(string journal, WorkshopBuildWriteState state, CancellationToken token) => Write(Flow(journal, state.Intent.RequestId), state, token);
    private static async Task<T?> Read<T>(string path, CancellationToken token)
    {
        PluginGit.DemandPlain(path);
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > 4 * 1024 * 1024) throw new IOException("Metadata интеграции превышают4МиБ.");
            return await JsonSerializer.DeserializeAsync<T>(stream, Json, token);
        }
        catch (FileNotFoundException) { return default; }
        catch (DirectoryNotFoundException) { return default; }
    }
    private static async Task Write<T>(string path, T value, CancellationToken token)
    {
        var directory = Path.GetDirectoryName(path)!; PluginGit.DemandPlain(directory); Directory.CreateDirectory(directory); PluginGit.DemandPlain(path);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { await JsonSerializer.SerializeAsync(stream, value, Json, token); await stream.FlushAsync(token); stream.Flush(true); }
            File.Move(temporary, path, true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
