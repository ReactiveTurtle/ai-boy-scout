using System.Security.Cryptography;
using System.Text.Json;
using ModuleContracts.Inbox;
using TodoGraph.PluginSupport;

namespace TodoGraph.Api.Workshop;

internal sealed record WorkshopIntegrationReceipt(Guid RequestId, string State, WorkshopBuildIntegrationPlan Plan,
    long? ApprovalRequestId = null, long? RepairRequestId = null);
internal sealed record WorkshopIntegrationReconciliation(string State, IReadOnlyList<string> Files);

/// <summary>Trusted host-only metadata transaction. Not an agent tool, installer, build runner or approval channel.</summary>
internal sealed class WorkshopBuildIntegrationJournal(string journal, Func<int, Task>? afterWrite = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal async Task<WorkshopIntegrationReceipt> ProposeAsync(Guid requestId, WorkshopBuildIntegrationPlan plan, CancellationToken token)
    {
        Validate(plan);
        using var lease = Lease(requestId);
        var prior = await Read(requestId, token);
        if (prior is not null)
        {
            if (prior.Plan.Fingerprint != plan.Fingerprint) throw new InvalidOperationException("RequestId уже относится к другому плану; исходный intent сохранён.");
            return prior;
        }
        var receipt = new WorkshopIntegrationReceipt(requestId, "Proposed", plan);
        await Save(receipt, token);
        return receipt;
    }

    internal async Task<WorkshopIntegrationReceipt> ApplyAsync(Guid requestId, WorkshopSourcePlugin plugin,
        InboxTextRequest answer, Func<CancellationToken, Task> demandCurrent, CancellationToken token)
    {
        using var lease = Lease(requestId);
        var receipt = await Required(requestId, token);
        DemandPlugin(receipt.Plan, plugin);
        // A completed receipt never repeats writes over later user edits.
        if (receipt.State == "Completed") return receipt;
        if (receipt.State != "Proposed") throw new InvalidOperationException("Исход записи неизвестен. Сверьте исходную интеграцию; автоматического повтора нет.");
        DemandAnswer(answer, receipt, repair: false);
        DemandVerificationLock(receipt.Plan.Root);
        await demandCurrent(token);
        await DemandSource(receipt.Plan, plugin, token);
        var states = await States(receipt.Plan, token);
        if (states.Any(state => state is not ("Before" or "Unchanged"))) throw new InvalidOperationException("Файлы плана уже изменены. Нужна адресная сверка, не перезапись.");
        receipt = receipt with { State = "Applying" };
        await Save(receipt, token); // Durable intent before the first shared-file write.
        return await Finish(receipt, plugin, demandCurrent, token);
    }

    internal async Task<WorkshopIntegrationReconciliation> ReconcileAsync(Guid requestId, WorkshopSourcePlugin plugin,
        Func<CancellationToken, Task> demandCurrent, CancellationToken token)
    {
        using var lease = Lease(requestId);
        var receipt = await Required(requestId, token);
        DemandPlugin(receipt.Plan, plugin);
        await demandCurrent(token);
        var states = await States(receipt.Plan, token);
        if (receipt.State == "Completed") return new("Completed", states);
        // Observation alone can acknowledge a fully committed result, never complete a partial write.
        if (receipt.State == "Applying" && states.All(state => state is "After" or "Unchanged"))
        {
            await Save(receipt with { State = "Completed" }, token);
            return new("Completed", states);
        }
        return new(states.Any(state => state == "Diverged") ? "Conflict" : receipt.State == "Applying" ? "RepairRequired" : "Proposed", states);
    }

    internal async Task<WorkshopIntegrationReceipt> CompleteAfterReapprovalAsync(Guid requestId, WorkshopSourcePlugin plugin,
        InboxTextRequest answer, Func<CancellationToken, Task> demandCurrent, CancellationToken token)
    {
        using var lease = Lease(requestId);
        var receipt = await Required(requestId, token);
        DemandPlugin(receipt.Plan, plugin);
        if (receipt.State == "Completed") return receipt;
        if (receipt.State != "Applying") throw new InvalidOperationException("Нет исходной частично записанной интеграции.");
        DemandAnswer(answer, receipt, repair: true);
        DemandVerificationLock(receipt.Plan.Root);
        await demandCurrent(token);
        var states = await States(receipt.Plan, token);
        if (states.Any(state => state == "Diverged") || states[^1] is not ("Before" or "Unchanged"))
            throw new InvalidOperationException("Файлы отличаются от точного pre/post плана. Чужая работа сохранена; нужна отдельная интеграция после разбора.");
        await DemandSource(receipt.Plan, plugin, token);
        return await Finish(receipt, plugin, demandCurrent, token);
    }

    private async Task<WorkshopIntegrationReceipt> Finish(WorkshopIntegrationReceipt receipt, WorkshopSourcePlugin plugin,
        Func<CancellationToken, Task> demandCurrent, CancellationToken token)
    {
        for (var index = 0; index < receipt.Plan.Files.Count; index++)
        {
            DemandVerificationLock(receipt.Plan.Root);
            await demandCurrent(token);
            await DemandSource(receipt.Plan, plugin, token);
            var file = receipt.Plan.Files[index];
            var path = PathFor(receipt.Plan, file);
            var revision = await Revision(path, token);
            if (revision == Digest(file.After)) continue;
            if (revision != file.BeforeRevision) throw new InvalidOperationException("Файл изменён после согласия: " + file.Path + ". Он не перезаписан.");
            // Keep temporary bytes OUTSIDE plugin source: a hard crash must not
            // contaminate the pinned package snapshot and make repair impossible.
            var stage = Path.Combine(receipt.Plan.Root, "artifacts/workshop-build-integration", receipt.RequestId.ToString("N"));
            PluginGit.DemandPlain(stage); Directory.CreateDirectory(stage); PluginGit.DemandPlain(stage);
            var temporary = Path.Combine(stage, index + "-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                await DurableWrite(temporary, file.After, token);
                PluginGit.DemandPlain(path);
                if (await Revision(path, token) != file.BeforeRevision) throw new InvalidOperationException("CAS conflict: " + file.Path);
                File.Move(temporary, path, file.BeforeRevision != "absent");
                if (afterWrite is not null) await afterWrite(index);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        if ((await States(receipt.Plan, token)).Any(state => state is not ("After" or "Unchanged"))) throw new IOException("Post-state не подтверждён; интеграция требует сверки.");
        receipt = receipt with { State = "Completed" };
        await Save(receipt, token);
        return receipt;
    }

    private static void Validate(WorkshopBuildIntegrationPlan plan)
    {
        var expectedProject = "src/Plugins/Optional/" + plan.Plugin + "/" + Path.GetFileName(plan.Project);
        if (plan.Files.Count != 3 || plan.Owner != "WorkshopPlugin:" + plan.Plugin || plan.Project != expectedProject ||
            !plan.Files.Select(file => file.Path).SequenceEqual(["src/Modules/modules.json", "BoyScout.sln", expectedProject]) ||
            plan.Fingerprint != WorkshopBuildIntegrationPlanner.Fingerprint(plan.Root, plan.ProjectId, plan.Key, plan.SourceRevision, plan.Owner, plan.Files))
            throw new InvalidOperationException("Сохранённый host-план изменён; произвольная запись не разрешена.");
        foreach (var file in plan.Files) _ = PathFor(plan, file);
    }
    private static void DemandPlugin(WorkshopBuildIntegrationPlan plan, WorkshopSourcePlugin plugin)
    {
        if (plugin.OwnerId != "todograph" || plugin.Id != plan.Plugin || plugin.Key != plan.Key || plugin.ProjectId != plan.ProjectId ||
            !PluginGit.Same(plugin.Repository, plan.Root) || !PluginGit.Same(plugin.Directory, Path.Combine(plan.Root, "src/Plugins/Optional", plan.Plugin)))
            throw new UnauthorizedAccessException("План не относится к текущему владельцу/source-пакету.");
    }
    internal async Task<WorkshopIntegrationReceipt> BindRequestAsync(Guid requestId, InboxTextRequest request, bool repair, CancellationToken token)
    {
        using var lease = Lease(requestId);
        var receipt = await Required(requestId, token);
        var external = (repair ? "workshop-build-repair-" : "workshop-build-") + requestId.ToString("N");
        var bound = repair ? receipt.RepairRequestId : receipt.ApprovalRequestId;
        if (request.Id <= 0 || request.ExternalId != external || receipt.State != (repair ? "Applying" : "Proposed") ||
            bound is not null && bound != request.Id || repair && receipt.ApprovalRequestId == request.Id)
            throw new InvalidOperationException("Доставка не относится к исходному адресу/фазе интеграции либо уже связана с другим AInbox ID.");
        receipt = repair ? receipt with { RepairRequestId = request.Id } : receipt with { ApprovalRequestId = request.Id };
        await Save(receipt, token);
        return receipt;
    }
    private static void DemandAnswer(InboxTextRequest answer, WorkshopIntegrationReceipt receipt, bool repair)
    {
        var external = (repair ? "workshop-build-repair-" : "workshop-build-") + receipt.RequestId.ToString("N");
        var text = (repair ? "Завершить интеграцию " : "Включить в сборку ") + receipt.Plan.Fingerprint;
        var bound = repair ? receipt.RepairRequestId : receipt.ApprovalRequestId;
        if (bound is null || answer.Id != bound || answer.ExternalId != external || answer.Status is not ("answered" or "applied") || answer.Reply?.Text != text)
            throw new UnauthorizedAccessException("Нет точного адресного ответа AInbox на этот план и вид операции. Проверка/согласие другой области не являются разрешением.");
    }
    private static async Task DemandSource(WorkshopBuildIntegrationPlan plan, WorkshopSourcePlugin plugin, CancellationToken token)
    {
        if ((await WorkshopPackageSnapshot.CaptureAsync(plugin, token)).Revision != plan.SourceRevision)
            throw new InvalidOperationException("Source снимок изменён; прежнее согласие не применяется.");
    }
    internal static void DemandVerificationLock(string root)
    {
        var session = Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION");
        if (string.IsNullOrWhiteSpace(session)) throw new InvalidOperationException("Интеграция требует штатной очереди invoke-verify.");
        var path = Path.Combine(root, "artifacts/build-test.lock");
        PluginGit.DemandPlain(path);
        using (var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)))
        using (var metadata = JsonDocument.Parse(reader.ReadToEnd()))
            if (metadata.RootElement.GetProperty("sessionId").GetString() != session)
                throw new InvalidOperationException("Очередь сборки принадлежит другой операции.");
        try
        {
            using var probe = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            throw new InvalidOperationException("Метаданные блокировки устарели; нет удерживаемого допуска сборки.");
        }
        catch (IOException error) when ((error.HResult & 0xFFFF) is 32 or 33) { }
    }
    private static string PathFor(WorkshopBuildIntegrationPlan plan, WorkshopIntegrationFile file)
    {
        var path = Path.GetFullPath(Path.Combine(plan.Root, file.Path));
        if (!path.StartsWith(PluginGit.Address(plan.Root) + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new UnauthorizedAccessException("Путь записи вне подтверждённого repository root.");
        PluginGit.DemandPlain(path);
        return path;
    }
    private static async Task<string[]> States(WorkshopBuildIntegrationPlan plan, CancellationToken token)
    {
        var states = new List<string>();
        foreach (var file in plan.Files)
        {
            var current = await Revision(PathFor(plan, file), token);
            var after = Digest(file.After);
            states.Add(current == after && current == file.BeforeRevision ? "Unchanged" : current == after ? "After" : current == file.BeforeRevision ? "Before" : "Diverged");
        }
        return states.ToArray();
    }
    private static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static async Task<string> Revision(string path, CancellationToken token)
    {
        PluginGit.DemandPlain(path);
        if (Directory.Exists(path)) throw new IOException("Файл заменён каталогом: " + path);
        if (!File.Exists(path)) return "absent";
        if (new FileInfo(path).Length > 4 * 1024 * 1024) throw new IOException("Файл превышает предел metadata transaction.");
        var bytes = await File.ReadAllBytesAsync(path, token);
        if (bytes.Length > 4 * 1024 * 1024) throw new IOException("Файл вырос за пределы metadata transaction.");
        return Digest(bytes);
    }
    private string FileFor(Guid id)
    {
        if (id == Guid.Empty) throw new ArgumentException("Нужен стабильный RequestId интеграции.");
        PluginGit.DemandPlain(journal);
        Directory.CreateDirectory(journal);
        var path = Path.Combine(journal, id.ToString("N") + ".json");
        PluginGit.DemandPlain(path);
        return path;
    }
    private FileStream Lease(Guid id)
    {
        var path = FileFor(id) + ".lock";
        PluginGit.DemandPlain(path);
        return new(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
    }
    internal Task<WorkshopIntegrationReceipt> InspectAsync(Guid id, CancellationToken token) => Required(id, token);
    private async Task<WorkshopIntegrationReceipt?> Read(Guid id, CancellationToken token)
    {
        var path = FileFor(id);
        if (!File.Exists(path)) return null;
        if (new FileInfo(path).Length > 16 * 1024 * 1024) throw new IOException("Журнал интеграции превышает 16 МиБ.");
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var receipt = await JsonSerializer.DeserializeAsync<WorkshopIntegrationReceipt>(stream, Json, token) ?? throw new IOException("Пустой журнал интеграции.");
        if (receipt.RequestId != id || receipt.State is not ("Proposed" or "Applying" or "Completed")) throw new IOException("Журнал относится к другому intent/неизвестному состоянию.");
        Validate(receipt.Plan);
        return receipt;
    }
    private async Task<WorkshopIntegrationReceipt> Required(Guid id, CancellationToken token) => await Read(id, token) ?? throw new KeyNotFoundException("Исходный план интеграции не найден.");
    private async Task Save(WorkshopIntegrationReceipt receipt, CancellationToken token)
    {
        var path = FileFor(receipt.RequestId);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { await DurableWrite(temporary, JsonSerializer.SerializeToUtf8Bytes(receipt, Json), token); File.Move(temporary, path, true); }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
    private static async Task DurableWrite(string path, byte[] bytes, CancellationToken token)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await stream.WriteAsync(bytes, token);
        stream.Flush(flushToDisk: true);
    }
}
