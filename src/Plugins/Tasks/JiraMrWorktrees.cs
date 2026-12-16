using System.Text.Json.Nodes;
using ModuleContracts.Plugins;

namespace TodoGraph.TasksPlugin;

// Per-generation owner budget, shared by every browser/API caller; no unbounded queue.
internal sealed class JiraMrAdmission : IDisposable
{
    private readonly SemaphoreSlim slots = new(2, 2);
    internal IDisposable Enter(CancellationToken token) => slots.Wait(0, token) ? new Lease(slots) : throw new JiraReadFailure("MrBusy", "Два чтения MR уже выполняются. Повторите эту область после их завершения.", 429);
    public void Dispose() => slots.Dispose();
    private sealed class Lease(SemaphoreSlim slots) : IDisposable
    {
        private SemaphoreSlim? current = slots;
        public void Dispose() => Interlocked.Exchange(ref current, null)?.Release();
    }
}

internal sealed record JiraMrCandidates(string Url, long Iid, string State, bool? Draft, string SourceBranch,
    string? SourceProject, string SourceStatus, string? PluginId, IReadOnlyList<WorktreeChoice> Items, DateTimeOffset ObservedAt, string? Error);
internal sealed record JiraMrVerification(bool Matches, WorktreeLink? Worktree, int ExpectedRevision, DateTimeOffset ObservedAt);

internal sealed class JiraMrWorktrees(JiraRegistry registry, JiraSource jira, TaskService tasks, IPluginPublicApi api, JiraMrAdmission admission)
{
    internal (JiraAccount Account, int Revision) Snapshot(Guid project, string issue) => registry.Read(project, state =>
    {
        var monitor = state.Monitor ?? throw new InvalidOperationException("Сначала подключите наблюдение Jira.");
        var row = monitor.Items.SingleOrDefault(row => row.Issue.Id == issue) ?? throw new KeyNotFoundException("Задача не найдена в сохранённой доске Jira.");
        return (monitor.Account ?? throw new InvalidOperationException("Аккаунт Jira не подтверждён."), row.WorktreeRevision);
    });
    internal void Recheck(Guid project, string issue, (JiraAccount Account, int Revision) expected)
    {
        var now = Snapshot(project, issue);
        if (now.Account.Key != expected.Account.Key || now.Account.BaseUrl != expected.Account.BaseUrl || now.Revision != expected.Revision)
            throw new InvalidOperationException("Аккаунт или связь изменились. Перечитайте результат перед сохранением; прежняя связь не изменена.");
    }
    private async Task<JiraMrLinks> LinksCore(Guid project, string issue, JiraAccount account, CancellationToken token) =>
        await jira.MergeRequests(registry.Global ? null : project, account, issue, token);
    internal async Task<JiraMrLinks> Links(Guid project, string issue, CancellationToken token)
    {
        using var slot = admission.Enter(token);
        var snapshot = Snapshot(project, issue);
        var result = await LinksCore(project, issue, snapshot.Account, token);
        Recheck(project, issue, snapshot); return result;
    }
    private async Task<(string Id, string Version)> Owner(Guid project, CancellationToken token)
    {
        var list = await api.CatalogAsync(project, token); var owners = new List<(string, string)>();
        foreach (var item in list["plugins"]!.AsArray())
        {
            if (item?["available"]?.GetValue<bool>() != true) continue;
            var id = item["id"]!.GetValue<string>(); var detail = await api.DescribeAsync(id, project, token);
            if (detail["available"]?.GetValue<bool>() != true) continue;
            var operations = detail["api"]?["operations"]?.AsArray();
            bool Read(string operation, string context) => operations?.Any(op => op?["id"]?.GetValue<string>() == operation &&
                op["method"]?.GetValue<string>() == "GET" && op["context"]?.GetValue<string>() == context && op["readOnly"]?.GetValue<bool>() == true) == true;
            if (Read("lookup", "project") && Read("find", "worktree") && operations!.Any(op => op?["id"]?.GetValue<string>() == "lookup" &&
                op["responseSchema"]?["properties"]?["sourceStatus"]?["type"]?.GetValue<string>() == "string" &&
                op["responseSchema"]?["properties"]?["sourceProject"]?["type"]?.GetValue<string>() == "string"))
                owners.Add((id, detail["contractVersion"]!.GetValue<string>()));
        }
        return owners.Count == 1 ? owners[0] : throw new InvalidOperationException("Нужен один доступный источник MR с операциями lookup/source и find. Включите совместимый плагин в настройках проекта и повторите; ручной выбор worktree остаётся доступен.");
    }
    private async Task<JsonObject> Lookup(Guid project, string issue, string url, JiraAccount account, (string Id, string Version) owner, CancellationToken token)
    {
        var links = await LinksCore(project, issue, account, token);
        if (!links.Urls.Contains(url, StringComparer.Ordinal)) throw new ArgumentException("MR не найден среди текущих ссылок выбранной задачи Jira. Перечитайте ссылки.");
        return Body(await api.ReadAsync(owner.Id, "lookup", owner.Version, project, new() { ["url"] = url }, token));
    }
    internal async Task<JiraMrCandidates> Candidates(Guid project, string issue, string url, CancellationToken token)
    {
        using var slot = admission.Enter(token);
        var snapshot = Snapshot(project, issue); var owner = await Owner(project, token);
        var mr = await Lookup(project, issue, url, snapshot.Account, owner, token);
        var sourceStatus = Text(mr, "sourceStatus"); var branch = Text(mr, "sourceBranch");
        WorktreeCatalog? catalog = sourceStatus == "Available" ? await tasks.Catalog(project, token) : null;
        if (catalog?.Items.Count > 1000) throw new InvalidOperationException("В каталоге больше 1000 worktree. Автоматический обход не выполнен; выберите worktree вручную.");
        Recheck(project, issue, snapshot);
        return new(Text(mr, "url"), mr["iid"]!.GetValue<long>(), Text(mr, "state"), mr["draft"]?.GetValue<bool>(), branch,
            mr["sourceProject"]?.GetValue<string>(), sourceStatus, catalog?.PluginId,
            catalog is { Loaded: true, Error: null } ? catalog.Items.Where(row => row.Branch == branch).ToArray() : [], DateTimeOffset.UtcNow,
            sourceStatus != "Available" ? "Source-репозиторий не подтверждён. Проверьте доступ GitLab; отсутствие worktree не доказано." : catalog?.Error ?? (catalog?.Loaded != true ? "Каталог worktree не подтверждён. Повторите чтение этой области." : null));
    }
    internal async Task<JiraMrVerification> Verify(Guid project, string issue, string url, string directory, CancellationToken token)
    {
        using var slot = admission.Enter(token);
        var snapshot = Snapshot(project, issue); var owner = await Owner(project, token);
        var mr = await Lookup(project, issue, url, snapshot.Account, owner, token);
        if (Text(mr, "sourceStatus") != "Available") throw new InvalidOperationException("Source-репозиторий MR не подтверждён. Проверьте доступ и повторите чтение MR.");
        var catalog = await tasks.Catalog(project, token);
        var choice = catalog.Items.SingleOrDefault(row => row.Directory == directory && row.Branch == Text(mr, "sourceBranch"));
        if (!catalog.Loaded || catalog.Error is not null || choice is null || catalog.PluginId is null) throw new InvalidOperationException("Worktree больше не подтверждён каталогом и source-веткой. Перечитайте кандидатов.");
        var found = Body(await api.ReadAsync(owner.Id, "find", owner.Version, project, new() { ["directory"] = directory }, token));
        if (Text(found, "connectionRevision") != Text(mr, "connectionRevision")) throw new InvalidOperationException("Подключение GitLab изменилось во время проверки. Повторите чтение MR.");
        if (found["projects"] is not JsonArray projects) throw new InvalidOperationException("Источник не подтвердил список remote-репозиториев. Требуется совместимая версия плагина поиска MR.");
        var matches = Text(found, "directory") == choice.Directory && Text(found, "branch") == choice.Branch &&
            projects.Any(value => value?.GetValue<string>() == Text(mr, "sourceProject"));
        Recheck(project, issue, snapshot);
        return new(matches, matches ? new(catalog.PluginId, choice.Directory, choice.Branch, project) : null, snapshot.Revision, DateTimeOffset.UtcNow);
    }
    private static string Text(JsonObject body, string key) => body[key]?.GetValue<string>() is { Length: > 0 } text ? text : throw new InvalidOperationException("Источник MR не подтвердил необходимые данные. Нужна проверка совместимости плагина.");
    private static JsonObject Body(JsonObject response) => response["statusCode"]?.GetValue<int>() == 200 && response["body"] is JsonObject body ? body :
        throw new InvalidOperationException("Чтение MR не подтверждено источником. Проверьте подключение GitLab/read_api и повторите область. Пустой результат не подставлялся.");
}
