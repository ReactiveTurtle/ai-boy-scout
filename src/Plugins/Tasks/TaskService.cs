using System.Text.Json;
using System.Text.Json.Nodes;
using ModuleContracts.Plugins;

namespace TodoGraph.TasksPlugin;

internal sealed class TaskService(TaskStore store, IPluginPublicApi api)
{
    internal TaskList List(Guid project) => store.Read(project, state => new TaskList(project, state.Items.OrderByDescending(item => item.UpdatedAt).ThenBy(item => item.Id).ToArray(), DateTimeOffset.UtcNow));
    internal TaskReceipt? Receipt(Guid project, Guid request) => store.Read(project, state => state.Receipts.SingleOrDefault(item => item.RequestId == request) is { } receipt ? TaskStore.View(receipt) : null)
        ?? (store.HasBoard ? store.Read(null, state => state.Receipts.SingleOrDefault(item => item.RequestId == request && (item.NativeProjectId is null || item.NativeProjectId == project)) is { } receipt ? TaskStore.View(receipt) : null) : null);
    internal async Task<TaskReceipt> Create(Guid project, CreateTask input, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(input.Title) || input.Title.Trim().Length > 300 || input.Description is null || input.Description.Length > 16000)
            throw new ArgumentException("Нужны название до 300 и описание до 16000 символов.");
        var digest = TaskStore.Digest(JsonSerializer.Serialize(input, TaskJson.Default.CreateTask));
        var prior = store.Read(project, state => TaskStore.Prior(state, input.RequestId, "create", digest));
        if (prior is not null) return TaskStore.View(prior);
        await DemandLink(project, input.Worktree, token);
        return store.Change(project, state =>
        {
            if (TaskStore.Prior(state, input.RequestId, "create", digest) is { } existing) return (state, TaskStore.View(existing));
            if (state.Items.Count >= 1000) throw new InvalidOperationException("Достигнут предел 1000 локальных задач проекта. Задачи не удаляются автоматически.");
            var now = DateTimeOffset.UtcNow; var item = new TaskItem(input.RequestId, input.Title.Trim(), input.Description, input.Worktree, 1, now, now);
            var receipt = new Receipt(input.RequestId, "create", digest, item, null);
            return (state with { Items = [.. state.Items, item], Receipts = [.. state.Receipts, receipt] }, TaskStore.View(receipt));
        });
    }
    internal async Task<TaskReceipt> Link(Guid project, Guid taskId, LinkTask input, CancellationToken token)
    {
        var digest = TaskStore.Digest(taskId + "\n" + JsonSerializer.Serialize(input, TaskJson.Default.LinkTask));
        var prior = store.Read(project, state => TaskStore.Prior(state, input.RequestId, "link", digest));
        if (prior is not null) return TaskStore.View(prior);
        if (!store.Read(project, state => state.Items.Any(item => item.Id == taskId))) throw new KeyNotFoundException("Задача этого проекта не найдена.");
        await DemandLink(project, input.Worktree, token);
        return store.Change(project, state =>
        {
            if (TaskStore.Prior(state, input.RequestId, "link", digest) is { } existing) return (state, TaskStore.View(existing));
            var item = state.Items.SingleOrDefault(item => item.Id == taskId) ?? throw new KeyNotFoundException();
            if (item.Revision != input.ExpectedRevision) throw new InvalidOperationException("Связь задачи изменилась. Перечитайте карточку, выбор сохранён в форме.");
            var changed = item with { Worktree = input.Worktree, Revision = item.Revision + 1, UpdatedAt = DateTimeOffset.UtcNow };
            var receipt = new Receipt(input.RequestId, "link", digest, changed, null);
            return (state with { Items = state.Items.Select(row => row.Id == taskId ? changed : row).ToList(), Receipts = [.. state.Receipts, receipt] }, TaskStore.View(receipt));
        });
    }
    internal async Task DemandLink(Guid project, WorktreeLink? link, CancellationToken token)
    {
        if (link is null) return;
        if (string.IsNullOrWhiteSpace(link.PluginId) || string.IsNullOrWhiteSpace(link.Directory) || link.Directory.Length > 4096)
            throw new ArgumentException("Выберите worktree из каталога или сохраните задачу без worktree.");
        var catalog = await Catalog(project, token);
        if (!catalog.Loaded || catalog.Error is not null || catalog.PluginId != link.PluginId || !catalog.Items.Any(item => Same(item.Directory, link.Directory) && item.Branch == link.Branch))
            throw new InvalidOperationException(catalog.Error ?? "Выберите доступный worktree из актуального каталога этого проекта. Новый worktree не создавался.");
    }
    internal async Task<WorktreeCatalog> Catalog(Guid project, CancellationToken token)
    {
        try
        {
            var (owner, discoveryError) = await FindCatalogOwner(project, token);
            if (owner is not { } source) return new(null, false, [], null, discoveryError);
            var read = await api.ReadAsync(source.Id, "catalog.read", source.Version, project, new(), token);
            if (read["statusCode"]?.GetValue<int>() != 200 || read["body"] is not JsonObject body) return new(source.Id, false, [], null, "Источник worktree не подтвердил чтение. Повторите загрузку каталога.");
            var observed = DateTimeOffset.TryParse(body["observedAt"]?.GetValue<string>(), out var time) ? (DateTimeOffset?)time : null;
            var error = body["error"]?.GetValue<string>() ?? body["storageError"]?.GetValue<string>();
            if (body["loaded"]?.GetValue<bool>() != true || body["snapshot"]?["worktrees"] is not JsonArray trees)
                return new(source.Id, false, [], observed, error ?? "Каталог worktree ещё загружается. Обновите только эту область.");
            var choices = trees.Where(tree => tree?["exists"]?.GetValue<bool>() == true && tree?["prunable"]?.GetValue<bool>() != true)
                .Select(tree => new WorktreeChoice(tree!["path"]!.GetValue<string>(), tree["branch"]?.GetValue<string>())).ToArray();
            return new(source.Id, true, choices, observed, error);
        }
        catch (Exception error) when (error is UnauthorizedAccessException or InvalidOperationException or KeyNotFoundException or HttpRequestException)
        { return new(null, false, [], null, "Каталог worktree недоступен. Проверьте подключение и плагины проекта; локальные задачи сохранены."); }
    }

    // Discovery only: unlike Catalog, this never calls the catalog operation or registers a Git read.
    internal async Task<((string Id, string Version)? Owner, string? Error)> FindCatalogOwner(Guid project, CancellationToken token)
    {
        var list = await api.CatalogAsync(project, token); var candidates = new List<(string Id, string Version)>(); string? unavailable = null;
        foreach (var row in list["plugins"]!.AsArray())
        {
            token.ThrowIfCancellationRequested();
            if (!row!["contributionSlots"]!.AsArray().Any(slot => slot?.GetValue<string>() == "repository.content")) continue;
            var id = row["id"]!.GetValue<string>(); var detail = await api.DescribeAsync(id, project, token);
            var operation = detail["api"]?["operations"]?.AsArray().FirstOrDefault(op => op?["id"]?.GetValue<string>() == "catalog.read" &&
                op["method"]?.GetValue<string>() == "GET" && op["readOnly"]?.GetValue<bool>() == true &&
                op["responseSchema"]?["properties"]?["snapshot"]?["properties"]?["worktrees"]?["type"]?.GetValue<string>() == "array");
            if (operation is null) continue;
            if (row["available"]?.GetValue<bool>() != true || detail["available"]?.GetValue<bool>() != true)
                unavailable = detail["reason"]?.GetValue<string>() ?? row["reason"]?.GetValue<string>() ?? "Источник worktree недоступен. Проверьте плагины проекта.";
            else if (detail["contractVersion"]?.GetValue<string>() is { Length: > 0 } version) candidates.Add((id, version));
        }
        if (candidates.Count == 1) return (candidates[0], null);
        return (null, unavailable ?? (candidates.Count == 0 ? "Публичный каталог worktree не подключён. Откройте настройки плагинов проекта." : "Найдено несколько каталогов worktree. Оставьте один подходящий источник; автоматически он не выбирается."));
    }
    private static bool Same(string a, string b) => string.Equals(a.TrimEnd('/', '\\'), b.TrimEnd('/', '\\'), OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
}
