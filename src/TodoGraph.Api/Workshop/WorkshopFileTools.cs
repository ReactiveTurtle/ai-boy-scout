using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ModuleContracts.Plugins;
using TodoGraph.PluginSupport;

namespace TodoGraph.Api.Workshop;

/// <summary>The model supplies package IDs and relative paths, never host paths or executable commands.</summary>
public sealed partial class WorkshopFileTools(WorkshopPluginCatalog catalog, string receipts,
    Func<CancellationToken, Task<IDisposable>> authority,
    Func<WorkshopSourcePlugin, CancellationToken, Task> enterRepository,
    Func<string, CancellationToken, Task> selected,
    Func<Guid, WorkshopSourcePlugin, WorkshopPackageSnapshot, string, Func<CancellationToken, Task>, CancellationToken, Task<WorkshopVerificationReport>>? verify = null,
    Func<Guid, WorkshopSourcePlugin, string, string, string, string, Func<CancellationToken, Task>, CancellationToken, Task<PluginReceipt?>>? projectWrite = null,
    IPluginPublicApi? publicApi = null, int toolVersion = WorkshopPluginDiscovery.LegacyVersion,
    Func<int, CancellationToken, Task<WorkshopConversationEntry>>? historyRead = null) : IAsyncDisposable
{
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly HashSet<string> rulesRead = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Revision, int Next)> rulePages = new(StringComparer.Ordinal);
    private bool sdkRead;
    private bool revoked;
    private readonly SemaphoreSlim checking = new(1, 1);
    private readonly CancellationTokenSource stopped = new();
    public async Task<object> HistoryAsync(int turn, int offset, int length, CancellationToken token)
    {
        if (turn < 0 || offset < 0 || length is < 1 or > 8192) throw new ArgumentException("История: turn/offset≥0, length1–8192.");
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, stopped.Token);
        using var lease = await Enter(linked.Token);
        try
        {
            if (historyRead is null) throw new UnauthorizedAccessException("Чтение истории не закреплено в этом поручении.");
            var entry = await historyRead(turn, linked.Token); var (fragment, end) = Slice(entry.Text, offset, length);
            return new { turn, turnCount = entry.TurnCount, revision = Hash(Utf8.GetBytes(entry.Text)), offset, totalLength = entry.Text.Length,
                nextOffset = end < entry.Text.Length ? (int?)end : null, nextTurn = turn + 1 < entry.TurnCount ? (int?)(turn + 1) : null, text = fragment };
        }
        finally { gate.Release(); }
    }
    private async Task<IDisposable> Enter(CancellationToken token)
    {
        await gate.WaitAsync(token);
        try { if (revoked) throw new UnauthorizedAccessException("Инструменты мастерской отозваны."); return await authority(token); }
        catch { gate.Release(); throw; }
    }
    public async Task<object> CatalogAsync(CancellationToken token)
    {
        using var lease = await Enter(token);
        try
        {
            var owners = await catalog.OwnersAsync(token); var plugins = await catalog.PluginsAsync(token);
            return new { owners = owners.Select(owner => new { owner.Id, owner.Name, owner.Error }), plugins = plugins.Select(plugin => new { plugin.Key, plugin.OwnerId, plugin.OwnerName, plugin.Id, plugin.Name }),
                limits = "Запись только в исходники перечисленных пакетов. Новый пакет — create_plugin. Сначала owner_rules. Проверки — только plugin_verify: компиляция без project hooks и изолированный backend smoke, без установки. Исправляйте ошибки и повторяйте проверки в этом поручении, без просьб продолжить. Для нужных материалов вне плагинов вызовите native read/glob/grep и дождитесь реального permission-решения человека. Нет shell, произвольного build/run, install, удаления каталогов или записи в ядро/Host/Shared; нельзя отвечать на permission за пользователя." };
        }
        finally { gate.Release(); }
    }
    public async Task<object> RulesAsync(string ownerId, CancellationToken token, int offset = 0, int length = 8192)
    {
        if (offset < 0 || length is < 1 or > 8192) throw new ArgumentException("Инструкции: offset≥0, length1–8192.");
        using var lease = await Enter(token);
        try
        {
            var owner = await Owner(ownerId, token); var files = new List<(string Path, string Text)>();
            for (string? directory = owner.Directory; directory is not null; directory = Path.GetDirectoryName(directory))
            {
                var file = Path.Combine(directory, "AGENTS.md"); PluginGit.DemandPlain(file);
                if (File.Exists(file)) files.Add((file, await Text(file, token)));
            }
            // Fixed read-only SDK material; source ownership never grants editing these documents.
            var platform = (await catalog.OwnersAsync(token)).Single(item => item.Id == "todograph");
            if (!sdkRead) files.Add(("host-pinned/plugin-bounded-concurrency", WorkshopPluginDiscovery.ConcurrencyGuide));
            if (!sdkRead && platform.Directory is { } sdk)
                foreach (var relative in new[] { "docs/todograph-plugins.md", "docs/plugin-development-and-self-improvement.md", "src/Modules/Contracts/Plugins/ITodoGraphPlugin.cs",
                    "src/Modules/Contracts/Plugins/IPluginPackageScripts.cs", "src/Modules/Contracts/Plugins/IDevelopmentDialog.cs", "src/Modules/Contracts/Sessions/IExternalChatSessions.cs", "src/Modules/Contracts/Applications/IApplicationLaunchEngine.cs",
                     "src/Modules/Contracts/Applications/ApplicationProcessRequest.cs", "src/Modules/Contracts/Applications/IManagedApplicationProcess.cs",
                     "src/Modules/Contracts/Applications/ApplicationLaunchCommands.cs", "src/Modules/Contracts/Applications/ApplicationLaunchProviderInfo.cs", "src/Modules/Contracts/Applications/IApplicationLaunchProviders.cs",
                     "src/Modules/Contracts/Applications/ApplicationLaunchRecoveryCheck.cs",
                     "src/Modules/Contracts/GitWorkspaces/IGitWorktreeMembershipReader.cs",
                     "src/Modules/Contracts/Plugins/IPluginWorktreeMutationGuard.cs", "src/Modules/Contracts/Plugins/WorktreeMutationContext.cs",
                     "src/Modules/Contracts/Plugins/IPluginWorktreeMutations.cs", "src/Modules/Contracts/Applications/IWorktreeMutationAdmission.cs",
                     "src/Plugins/UI/sdk.mjs", "src/TodoGraph.WebApp/src/app/tokens.scss", "src/ui/_typography.scss", "src/ui/_code-syntax.scss" })
                {
                    var file = Path.Combine(sdk, relative); PluginGit.DemandPlain(file);
                    if (File.Exists(file)) files.Add((file, await Text(file, token)));
                }
            if (!sdkRead && toolVersion == WorkshopPluginDiscovery.CurrentVersion && platform.Directory is { } discoverySdk)
            {
                files.Add(("host-pinned/plugin-discovery-v2", WorkshopPluginDiscovery.Guide));
                foreach (var relative in new[] { "src/Modules/Contracts/Plugins/PluginPublicApi.cs", "src/Modules/Contracts/Plugins/PluginImportSnapshots.cs",
                    "docs/plugin-discovery.md", "docs/isolated-plugin-runtime.md",
                    "src/Plugins/UI/contributions.mjs", "src/Plugins/UI/remark-source.mjs", "src/Plugins/UI/navigation.mjs" })
                {
                    var file = Path.Combine(discoverySdk, relative); PluginGit.DemandPlain(file);
                    if (File.Exists(file)) files.Add((file, await Text(file, token)));
                }
            }
            var text = string.Join("\n\n", files.Select(file => "## Read-only instructions: " + file.Path + "\n" + file.Text));
            if (Encoding.UTF8.GetByteCount(text) > 512 * 1024) throw new InvalidOperationException("Инструкции/SDK больше 512 КиБ; они не обрезаны, запись не разрешена.");
            var revision = Hash(Utf8.GetBytes(text));
            if (offset == 0) { rulesRead.Remove(ownerId); rulePages[ownerId] = (revision, 0); await selected(ownerId, token); }
            if (!rulePages.TryGetValue(ownerId, out var prior) || prior.Revision != revision || prior.Next != offset)
                throw new InvalidOperationException("Инструкции изменились или пропущена страница. Начните owner_rules с offset=0.");
            var (fragment, end) = Slice(text, offset, length); rulePages[ownerId] = (revision, end);
            if (end == text.Length) { rulesRead.Add(ownerId); sdkRead = true; }
            return new { owner = owner.Name, revision, offset, totalLength = text.Length, nextOffset = end < text.Length ? (int?)end : null, text = fragment };
        }
        finally { gate.Release(); }
    }
    public async Task<object> FilesAsync(string key, string relative, CancellationToken token)
    {
        using var lease = await Enter(token);
        try
        {
            var plugin = await Plugin(key, token); var directory = relative.Length == 0 ? plugin.Directory : PathFor(plugin, relative);
            var entries = Directory.GetFileSystemEntries(directory).Where(path => !new[] { "bin", "obj", "node_modules", ".git", ".opencode" }.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)).ToArray();
            if (entries.Length > 500) throw new InvalidOperationException("Больше 500 элементов каталога; результат не обрезан. Выберите подкаталог.");
            foreach (var path in entries) PluginGit.DemandPlain(path);
            return entries.Select(path => new { path = Path.GetRelativePath(plugin.Directory, path).Replace('\\', '/'), directory = Directory.Exists(path) }).ToArray();
        }
        finally { gate.Release(); }
    }
    public async Task<object> ReadAsync(string key, string relative, int offset, int length, CancellationToken token)
    {
        if (offset < 0 || length is < 1 or > 8192) throw new ArgumentException("Чтение: offset≥0, length1–8192.");
        using var lease = await Enter(token);
        try
        {
            var plugin = await Plugin(key, token); var path = PathFor(plugin, relative);
            var bytes = await Bytes(path, token); var text = Utf8.GetString(bytes);
            var (fragment, end) = Slice(text, offset, length);
            return new { revision = Hash(bytes), offset, totalLength = text.Length, nextOffset = end < text.Length ? (int?)end : null, text = fragment };
        }
        finally { gate.Release(); }
    }
    public async Task<PluginReceipt> WriteAsync(Guid requestId, string key, string relative, string expectedRevision, string content, CancellationToken token)
    {
        DemandNoActiveVerification();
        if (requestId == Guid.Empty || content is null || Encoding.UTF8.GetByteCount(content) > 1024 * 1024 || string.IsNullOrWhiteSpace(expectedRevision)) throw new ArgumentException("Нужны RequestId, версия чтения либо absent и UTF-8 до1МиБ.");
        if (revoked) throw new UnauthorizedAccessException("Инструменты мастерской отозваны.");
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, stopped.Token);
        token = linked.Token;
        WorkshopSourcePlugin target;
        using (var initial = await Enter(token))
        {
            try
            {
                target = await Plugin(key, token); DemandRules(target.OwnerId); await enterRepository(target, token);
                var path = PathFor(target, relative);
                if (target.OwnerId == "todograph" && Path.GetExtension(path).Equals(".csproj", StringComparison.OrdinalIgnoreCase) &&
                    !File.Exists(path) && projectWrite is null)
                    throw new InvalidOperationException("Новый project-файл требует штатной host-интеграции в registry/solution и адресного согласия AInbox. Сценарий ещё не подключён: source не записан. Нужен поддержанный host с inline решением; запись другим инструментом или новым UUID не разрешена.");
            }
            finally { gate.Release(); }
        }
        // No input/file gate or build lock while waiting for the addressed human answer.
        if (projectWrite is not null && await projectWrite(requestId, target, relative, expectedRevision, content, receipts, DemandCurrent, token) is { } integrated)
            return integrated;
        using var lease = await Enter(token);
        try
        {
            DemandNoActiveVerification();
            var plugin = await Plugin(key, token); DemandRules(plugin.OwnerId); await enterRepository(plugin, token);
            var path = PathFor(plugin, relative);
            if (relative.Equals("plugin.json", StringComparison.OrdinalIgnoreCase))
            {
                using var manifest = JsonDocument.Parse(content);
                if (manifest.RootElement.GetProperty("id").GetString() != plugin.Id || manifest.RootElement.GetProperty("apiVersion").GetInt32() != 1 ||
                    string.IsNullOrWhiteSpace(manifest.RootElement.GetProperty("name").GetString()) || string.IsNullOrWhiteSpace(manifest.RootElement.GetProperty("version").GetString()) ||
                    manifest.RootElement.GetProperty("contributions").ValueKind != JsonValueKind.Array)
                    throw new UnauthorizedAccessException("Идентичность/ABI существующего пакета нельзя заменить.");
            }
            if (!File.Exists(Path.Combine(receipts, requestId.ToString("N") + ".json")) &&
                (File.Exists(path) ? Hash(await Bytes(path, token)) : "absent") != expectedRevision)
                throw new InvalidOperationException("Файл изменён; перечитайте его. Чужие правки не перезаписаны.");
            return await MutationJournal.Execute(receipts, requestId, new { kind = "write", key, relative, expectedRevision, content }, async ct =>
            {
                var current = File.Exists(path) ? Hash(await Bytes(path, ct)) : "absent";
                if (current != expectedRevision) throw new InvalidOperationException("Файл изменён; перечитайте его. Чужие правки не перезаписаны.");
                Directory.CreateDirectory(Path.GetDirectoryName(path)!); PluginGit.DemandPlain(path);
                var temporary = path + "." + Guid.NewGuid().ToString("N") + ".workshop.tmp";
                try
                {
                    var bytes = Utf8.GetBytes(content); await File.WriteAllBytesAsync(temporary, bytes, ct);
                    PluginGit.DemandPlain(path);
                    if ((File.Exists(path) ? Hash(await Bytes(path, ct)) : "absent") != expectedRevision) throw new InvalidOperationException("Файл изменился во время подготовки записи.");
                    // Replace the directory entry, not the contents behind an existing hardlink.
                    File.Move(temporary, path, expectedRevision != "absent");
                    await selected(plugin.OwnerId, ct); return new { plugin.Key, plugin.OwnerId, plugin.Id, path = relative, revision = Hash(bytes) };
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }, token);
        }
        finally { gate.Release(); }

        async Task DemandCurrent(CancellationToken ct)
        {
            using var current = await Enter(ct);
            try
            {
                var actual = await Plugin(key, ct);
                if (actual != target) throw new UnauthorizedAccessException("Владелец/source-пакет изменился после запроса интеграции.");
                DemandRules(actual.OwnerId); await enterRepository(actual, ct);
            }
            finally { gate.Release(); }
        }
    }
    public async Task<PluginReceipt> CreateAsync(Guid requestId, string ownerId, string id, string name, CancellationToken token)
    {
        DemandNoActiveVerification();
        if (!Regex.IsMatch(id ?? "", "^[a-z][a-z0-9-]{1,63}$") || string.IsNullOrWhiteSpace(name) || name.Length > 200 || name.Any(char.IsControl)) throw new ArgumentException("Нужны стабильный ID и понятное название.");
        using var lease = await Enter(token);
        try
        {
            var owner = await Owner(ownerId, token); DemandRules(ownerId);
            var directory = Path.Combine(WorkshopPluginCatalog.NewContainer(owner), id!); PluginGit.DemandPlain(directory);
            var key = WorkshopPluginCatalog.Key(ownerId, owner.Directory!, directory);
            var plugin = new WorkshopSourcePlugin(key, ownerId, owner.Name, owner.ProjectId!.Value, owner.Directory!, directory, id!, name);
            await enterRepository(plugin, token);
            return await MutationJournal.Execute(receipts, requestId, new { kind = "create", ownerId, id, name }, async ct =>
            {
                if (Directory.Exists(directory) || File.Exists(directory)) throw new InvalidOperationException("Папка уже существует; её содержимое не перезаписано.");
                if ((await catalog.PluginsAsync(ct)).Any(item => item.OwnerId == ownerId && item.Id == id)) throw new InvalidOperationException("Такой source ID уже существует у владельца.");
                Directory.CreateDirectory(directory); PluginGit.DemandPlain(directory);
                await File.WriteAllTextAsync(Path.Combine(directory, "plugin.json"), JsonSerializer.Serialize(new { id, name, version = "1.0.0", apiVersion = 1, contributions = Array.Empty<object>(), dependencies = Array.Empty<string>() }), Utf8, ct);
                await selected(ownerId, ct); return new { key, ownerId, id, name, installed = false };
            }, token);
        }
        finally { gate.Release(); }
    }
    private async Task<WorkshopOwner> Owner(string id, CancellationToken token)
    {
        var owner = (await catalog.OwnersAsync(token)).SingleOrDefault(item => item.Id == id);
        if (owner is not { Directory: not null, ProjectId: not null, Error: null } || !Directory.Exists(owner.Directory)) throw new UnauthorizedAccessException("Владелец исходников недоступен.");
        PluginGit.DemandPlain(owner.Directory); return owner;
    }
    private async Task<WorkshopSourcePlugin> Plugin(string key, CancellationToken token) =>
        (await catalog.PluginsAsync(token)).SingleOrDefault(item => item.Key == key) ?? throw new UnauthorizedAccessException("Пакет отсутствует в разрешённом source-каталоге.");
    private void DemandRules(string owner) { if (!rulesRead.Contains(owner)) throw new UnauthorizedAccessException("Сначала прочитайте owner_rules для выбранного владельца."); }
    public Task<PluginReceipt> VerifyAsync(Guid requestId, string key, CancellationToken token) => VerifyCoreAsync(requestId, key, token, null);
    private async Task<PluginReceipt> VerifyCoreAsync(Guid requestId, string key, CancellationToken token, TaskCompletionSource<WorkshopVerificationReport>? admitted)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, stopped.Token);
        await checking.WaitAsync(linked.Token);
        try
        {
            WorkshopSourcePlugin plugin; WorkshopPackageSnapshot snapshot;
            using (var lease = await Enter(linked.Token))
            {
                try
                {
                    plugin = await Plugin(key, linked.Token); DemandRules(plugin.OwnerId); await enterRepository(plugin, linked.Token);
                    if (WorkshopVerification.Reports(receipts).Any(report => report.Key == key && report.RequestId != requestId && report.Status is "Cancelled" or "Deferred"))
                        throw new UnauthorizedAccessException("Проверка отменена или отложена человеком в этом поручении. Не запрашивайте то же согласие повторно; дальнейшая работа требует нового сообщения пользователя.");
                    if (WorkshopVerification.Reports(receipts).Any(report => report.Key == key && report.RequestId != requestId && report.Status == "Blocked" && report.InboxRequestId is not null))
                        throw new UnauthorizedAccessException("После адресного ответа условия проверки не выполнены. Новый ID не разрешает повторно запрашивать то же решение в этом поручении; нужен новый ввод пользователя после устранения причины.");
                    var checks = Path.Combine(receipts, "checks");
                    if (Directory.Exists(checks))
                        foreach (var file in Directory.GetFiles(checks, "*.json").Where(file => Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out _)))
                        {
                            var saved = JsonNode.Parse(await File.ReadAllTextAsync(file, linked.Token))!;
                            var unresolved = saved["state"]?.GetValue<string>() is "Pending" or "Unknown" || saved["result"]?["status"]?.GetValue<string>() == "Unknown";
                            if (!unresolved || saved["requestId"]?.GetValue<Guid>() == requestId) continue;
                            if (JsonNode.Parse(saved["payload"]!.GetValue<string>())?["key"]?.GetValue<string>() == key)
                                throw new UnauthorizedAccessException("Исход прежней проверки этого пакета неизвестен. Новый RequestId не снимает fence; нужна адресная сверка прежней проверки, а не повтор исполнения.");
                        }
                    if (verify is null) throw new InvalidOperationException("Ограниченный verifier не подключён; свободный build/run не является fallback.");
                    snapshot = await WorkshopPackageSnapshot.CaptureAsync(plugin, linked.Token);
                }
                finally { gate.Release(); }
            }
            // Do not hold the task-input/file gate while waiting for the build queue,
            // Docker or a human. Stop and independent reads must remain available.
            var storedFile = Path.Combine(receipts, "checks", requestId.ToString("N") + ".json");
            var waiting = WorkshopVerification.Reports(receipts).SingleOrDefault(report => report.RequestId == requestId && report.Key == key && report.Status == "Waiting");
            if (waiting is not null && File.Exists(storedFile))
            {
                var stored = JsonNode.Parse(await File.ReadAllTextAsync(storedFile, linked.Token))!;
                var payload = JsonSerializer.Serialize(new { key }, WorkshopVerification.Json);
                if (stored["state"]?.GetValue<string>() == "Pending" && stored["payload"]?.GetValue<string>() == payload && waiting.Revision == snapshot.Revision)
                {
                    // The previous process had a KNOWN finished Blocked check and was
                    // waiting for this exact addressed answer. This is not replay of an
                    // unknown compiler/container process, and cannot use a new snapshot.
                    admitted?.TrySetResult(waiting);
                    var report = await verify!(requestId, plugin, snapshot, receipts, DemandCurrent, linked.Token);
                    await DemandCurrent(linked.Token);
                    var currentReceipt = JsonNode.Parse(await File.ReadAllTextAsync(storedFile, linked.Token))!;
                    if (!JsonNode.DeepEquals(currentReceipt, stored)) throw new InvalidOperationException("Квитанция ожидающей проверки изменилась; её состояние не перезаписано.");
                    stored["state"] = "Completed"; stored["result"] = JsonSerializer.SerializeToNode(report, WorkshopVerification.Json);
                    await File.WriteAllTextAsync(storedFile + ".resume.tmp", stored.ToJsonString(), linked.Token); File.Move(storedFile + ".resume.tmp", storedFile, true);
                    return new(requestId, "Completed", null, report);
                }
            }
            return await MutationJournal.Execute(Path.Combine(receipts, "checks"), requestId, new { key }, async ct =>
            {
                if (admitted is not null)
                {
                    var queued = new WorkshopVerificationReport(requestId, key, plugin.Name, snapshot.Revision, "Queued", "Проверка принята host и ожидает исполнения. MCP-вызов завершён; результат будет передан тому же поручению автоматически.", [], [], "");
                    await WorkshopVerification.Save(receipts, queued, ct);
                    admitted.TrySetResult(queued);
                }
                return await verify(requestId, plugin, snapshot, receipts, DemandCurrent, ct);
            }, linked.Token);
        }
        finally { checking.Release(); }

        async Task DemandCurrent(CancellationToken ct)
        {
            using var lease = await Enter(ct);
            try { _ = await Plugin(key, ct); }
            finally { gate.Release(); }
        }
    }
    public async Task<string?> CompletionFeedbackAsync(CancellationToken token)
    {
        using var lease = await Enter(token);
        try
        {
            if (!Directory.Exists(receipts)) return null;
            var integration = (await WorkshopProjectWrite.ReportsAsync(receipts, token)).FirstOrDefault(report => report.Status != "Completed");
            if (integration is not null) return "Интеграция source-проекта не завершена: " + integration.Message + " Исходный RequestId=" + integration.RequestId + ". Не создавай повторное обращение, не отвечай за человека и не объявляй плагин готовым; сообщи конкретное ожидаемое решение/сверку.";
            var plugins = await catalog.PluginsAsync(token); var touched = new HashSet<string>(StringComparer.Ordinal);
            foreach (var file in Directory.GetFiles(receipts, "*.json"))
            {
                var receipt = JsonNode.Parse(await File.ReadAllTextAsync(file, token))!;
                var payload = JsonNode.Parse(receipt["payload"]!.GetValue<string>())!;
                if (payload["kind"]?.GetValue<string>() is not ("write" or "create")) continue;
                if (receipt["state"]?.GetValue<string>() != "Completed") return "Исход изменения не подтверждён. Не повторяй его; объясни конкретный блокер/нужную сверку человеку, не объявляй плагин готовым.";
                if (payload["kind"]?.GetValue<string>() == "write" && Path.GetExtension(payload["relative"]?.GetValue<string>()) is ".md" or ".txt") continue;
                var key = receipt["result"]?["key"]?.GetValue<string>();
                if (key is not null) touched.Add(key);
            }
            var reports = WorkshopVerification.Reports(receipts);
            foreach (var key in touched)
            {
                var plugin = plugins.SingleOrDefault(item => item.Key == key);
                if (plugin is null) return "Изменённый source-пакет больше не доступен; выясни причину без обхода границ.";
                var snapshot = await WorkshopPackageSnapshot.CaptureAsync(plugin, token);
                if (!reports.Any(report => report.Key == key && report.Revision == snapshot.Revision && report.Status == "Passed"))
                {
                    var blocked = reports.LastOrDefault(report => report.Key == key && report.Revision == snapshot.Revision);
                    if (blocked?.Status is "Blocked" or "Unknown" or "Interrupted" or "Cancelled" or "Deferred")
                        return "Проверка текущего снимка плагина «" + plugin.Name + "» завершилась конкретным препятствием: " + blocked.Message + " Не объявляй работу готовой и не повторяй ту же проверку ради PASS. Верни outcome Blocked с этой причиной, выполненными проверками и необходимым следующим действием; сохрани исходные RequestId и границы. Ни это сообщение, ни прежнее поручение не разрешают повтор неизвестного исполнения, обход отказа, установку или расширение host-возможностей.";
                    return "Продолжи исходное поручение: для плагина «" + plugin.Name + "» (key=" + key + ", revision=" + snapshot.Revision + ") нет успешной plugin_verify для текущего снимка. Прочитай owner_rules при восстановлении, выполни plugin_verify, исправь диагностику и повторяй до результата. Не проси «продолжить» после промежуточного этапа. При реально отсутствующей возможности/решении укажи конкретный Blocked; не удаляй нужные возможности ради PASS. Установка и включение по-прежнему не разрешены.";
                }
            }
            return null;
        }
        finally { gate.Release(); }
    }
    public async Task<string> ProgressFingerprintAsync(CancellationToken token)
    {
        using var lease = await Enter(token);
        try
        {
            var keys = new SortedSet<string>(StringComparer.Ordinal); var material = new StringBuilder();
            foreach (var integration in await WorkshopProjectWrite.ReportsAsync(receipts, token))
            {
                keys.Add(integration.Key);
                material.Append(integration.RequestId).Append(':').Append(integration.Status).Append(':').Append(integration.InboxRequestId).Append('\n');
            }
            if (Directory.Exists(receipts))
                foreach (var file in Directory.GetFiles(receipts, "*.json").Order(StringComparer.Ordinal))
                {
                    var receipt = JsonNode.Parse(await File.ReadAllTextAsync(file, token))!;
                    var payload = JsonNode.Parse(receipt["payload"]!.GetValue<string>())!;
                    if (payload["kind"]?.GetValue<string>() is not ("write" or "create")) continue;
                    var key = receipt["result"]?["key"]?.GetValue<string>() ?? payload["key"]?.GetValue<string>();
                    if (key is not null) keys.Add(key);
                    if (receipt["state"]?.GetValue<string>() != "Completed") material.Append(receipt["requestId"]).Append(':').Append(receipt["state"]).Append('\n');
                }
            var plugins = await catalog.PluginsAsync(token);
            foreach (var key in keys)
            {
                var plugin = plugins.SingleOrDefault(item => item.Key == key);
                material.Append(key).Append(':').Append(plugin is null ? "missing" : (await WorkshopPackageSnapshot.CaptureAsync(plugin, token)).Revision).Append('\n');
            }
            return PluginGit.Digest(material.ToString());
        }
        finally { gate.Release(); }
    }
    internal static string PathFor(WorkshopSourcePlugin plugin, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || relative.Length > 500 || relative.Contains('\\') || Path.IsPathRooted(relative) || relative.Any(char.IsControl) ||
            relative.Split('/').Any(part => part.Length == 0 || part is "." or ".." || part.Contains(':') || part.EndsWith('.') || part.EndsWith(' ') ||
                part.Equals(".git", StringComparison.OrdinalIgnoreCase) || part.Equals(".opencode", StringComparison.OrdinalIgnoreCase) ||
                (part.Equals(".env", StringComparison.OrdinalIgnoreCase) || part.StartsWith(".env.", StringComparison.OrdinalIgnoreCase)) && !part.Equals(".env.example", StringComparison.OrdinalIgnoreCase) ||
                new[] { ".npmrc", ".netrc", ".pypirc", "id_rsa", "id_ed25519" }.Contains(part, StringComparer.OrdinalIgnoreCase) ||
                new[] { ".pem", ".pfx", ".p12", ".key" }.Contains(Path.GetExtension(part), StringComparer.OrdinalIgnoreCase) ||
                Regex.IsMatch(part, "^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])($|[ .])", RegexOptions.IgnoreCase)))
            throw new UnauthorizedAccessException("Нужен безопасный относительный путь внутри одного плагина.");
        var root = PluginGit.Address(plugin.Directory);
        var path = Path.GetFullPath(Path.Combine(root, relative));
        if (!path.StartsWith(root + Path.DirectorySeparatorChar, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new UnauthorizedAccessException("Путь вне исходников плагина.");
        PluginGit.DemandPlain(path); return path;
    }
    private static async Task<byte[]> Bytes(string path, CancellationToken token)
    {
        if (new FileInfo(path).Length > 1024 * 1024) throw new ArgumentException("Файл больше1МиБ.");
        var bytes = await File.ReadAllBytesAsync(path, token); if (bytes.Length > 1024 * 1024) throw new ArgumentException("Файл вырос за пределы бюджета."); return bytes;
    }
    private static async Task<string> Text(string path, CancellationToken token) => Utf8.GetString(await Bytes(path, token));
    private static (string Text, int End) Slice(string text, int offset, int length)
    {
        if (offset > text.Length || offset < text.Length && char.IsLowSurrogate(text[offset])) throw new ArgumentException("Offset вне текста или посередине surrogate pair.");
        var end = Math.Min(text.Length, offset + length);
        if (end < text.Length && end > offset && char.IsHighSurrogate(text[end - 1])) end--;
        if (end == offset && offset < text.Length) throw new ArgumentException("Увеличьте length для полного символа.");
        return (text[offset..end], end);
    }
    private static string Hash(byte[] value) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(value));
    public async ValueTask DisposeAsync()
    {
        stopped.Cancel(); await gate.WaitAsync(); try { revoked = true; } finally { gate.Release(); }
        await DrainVerificationJobsAsync();
    }
}
