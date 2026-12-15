using System.Text.Json;
using System.Text.Json.Nodes;
using ModuleContracts.Plugins;
using ModuleContracts.GitWorkspaces;

namespace TodoGraph.BoyScoutPlugin;

internal sealed class ScoutService(ScoutStore store, IPluginProjectContext projects, IGitWorktreeIdentityReader identities, ScoutResources resources)
{
    internal static bool ValidStatus(string status) => status is "open" or "accepted" or "planned" or "resolved" or "dismissed";
    internal JsonObject List(Guid project, string? status, string? query, long? before, int limit)
    {
        if (status is not null && !ValidStatus(status) || limit is < 1 or > 100 || before <= 0) throw new ArgumentException("Некорректный статус, курсор или limit (1–100).");
        return store.Read(project, state =>
        {
            var matches = state.Items.Where(item => (status is null || item.Status == status) && (string.IsNullOrWhiteSpace(query) || item.Search.Contains(query.Trim(), StringComparison.OrdinalIgnoreCase))).ToArray();
            var page = matches.Where(item => before is null || item.Sequence < before).OrderByDescending(item => item.Sequence).Take(limit + 1).ToArray();
            return new JsonObject { ["projectId"] = project.ToString(), ["items"] = new JsonArray(page.Take(limit).Select(item => (JsonNode)ScoutStore.View(item)).ToArray()),
                ["total"] = matches.Length, ["nextBefore"] = page.Length > limit ? page[limit - 1].Sequence : null, ["observedAt"] = ScoutStore.Now() };
        });
    }
    internal JsonObject Detail(Guid project, string id) => store.Read(project, state => ScoutStore.View(Find(state, id)));
    internal JsonObject Processing(Guid project) => store.Read(project, state =>
    {
        var result = ScoutStore.View(state.Processing);
        result["queued"] = state.Items.Count(item => Active(item) && item.Reviews.Count == 0);
        result["running"] = state.Items.Sum(item => item.Reviews.Count(review => review.State is "Queued" or "CreatingChat" or "Awaiting"));
        result["observedAt"] = ScoutStore.Now(); return result;
    });
    internal async Task<JsonObject> Add(Guid project, AddObservation input, CancellationToken token)
    {
        Required(input.Title, 300, "Название"); Required(input.Observation, 16000, "Наблюдение");
        Optional(input.Location, 4096); Optional(input.Impact, 16000); Optional(input.SuggestedAction, 16000); Optional(input.DiscoveredDuring, 2000);
        var directory = await DirectoryFor(project, input.Directory, token);
        return store.Command(project, input.RequestId, Digest("add", input, ScoutJson.Default.AddObservation), state =>
        {
            if (state.Items.Count >= 10000) throw new InvalidOperationException("Достигнут предел 10000 отчётов проекта. История не удалена.");
            var at = ScoutStore.Now();
            var report = new Observation("BSR-" + input.RequestId.ToString("N"), state.NextSequence, directory, input.Title.Trim(), input.Location,
                input.Observation, input.Impact, input.SuggestedAction, input.DiscoveredDuring, "open", at, at, [new("open", at)], [], null);
            return (state with { NextSequence = state.NextSequence + 1, Items = [.. state.Items, report] }, ScoutStore.View(report));
        });
    }
    internal JsonObject Status(Guid project, string id, ChangeStatus input)
    {
        if (!ValidStatus(input.Status)) throw new ArgumentException("Неизвестный статус отчёта.");
        return store.Command(project, input.RequestId, id + Digest("status", input, ScoutJson.Default.ChangeStatus), state =>
        {
            var item = Find(state, id); if (item.UpdatedAt != input.ExpectedUpdatedAt) throw new InvalidOperationException("Отчёт изменился. Перечитайте его перед сменой статуса.");
            if (item.Status == input.Status) return (state, ScoutStore.View(item));
            var at = ScoutStore.Now(); var changed = item with { Status = input.Status, UpdatedAt = at, History = [.. item.History, new(input.Status, at)] };
            return (Replace(state, changed), ScoutStore.View(changed));
        });
    }
    internal JsonObject Configure(Guid project, ChangeProcessing input) => store.Command(project, input.RequestId, Digest("processing", input, ScoutJson.Default.ChangeProcessing), state =>
    {
        if (input.ExpectedRevision != state.Processing.Revision) throw new InvalidOperationException("Настройки обработки изменились. Перечитайте их.");
        var answered = state.Processing.DecisionStatus is "continue" or "defer" or "cancel";
        var settings = state.Processing with { Enabled = input.Enabled, Revision = state.Processing.Revision + 1, Error = null,
            DecisionId = answered ? null : state.Processing.DecisionId, DecisionExternalId = answered ? null : state.Processing.DecisionExternalId,
            DecisionStatus = input.Enabled ? "RetryRequested" : "Paused" };
        return (state with { Processing = settings }, ScoutStore.View(settings));
    });
    internal JsonObject Retry(Guid project, string id, RetryReview input) => store.Command(project, input.RequestId, id + Digest("retry", input, ScoutJson.Default.RetryReview), state =>
    {
        var item = Find(state, id); if (item.UpdatedAt != input.ExpectedUpdatedAt) throw new InvalidOperationException("Карточка изменилась. Перечитайте исходный результат.");
        if (item.Reviews.Any(review => review.State is "Queued" or "CreatingChat" or "Awaiting")) throw new InvalidOperationException("Исходная проверка не завершена. Восстановите её, не создавая новую.");
        // A fresh explicit request retains every previous conclusion; background picks this marker once.
        var marker = new Review(input.RequestId, "Requested", item.Project, "", "", "", null, false, null, null, ScoutStore.Now(), null);
        var changed = item with { Reviews = [.. item.Reviews, marker], UpdatedAt = ScoutStore.Now() };
        return (Replace(state, changed), ScoutStore.View(changed));
    });
    internal async Task<JsonObject> Import(Guid project, ImportRequest input, CancellationToken token)
    {
        var root = await projects.RepositoryAsync(project, token);
        Required(input.SourceId, 128, "SourceId");
        // The legacy project registry already records moved-root aliases. Accept one
        // explicitly imported project's alias, never rewrite its original report paths.
        var sourcePaths = input.Tables?["project_paths"] as JsonArray;
        var hasSource = sourcePaths?.Any(row => row?["path"] is JsonValue value && value.TryGetValue<string>(out var path) && ScoutStore.SamePath(path, input.SourcePath)) == true;
        var hasRootAlias = hasSource && sourcePaths!.Any(row => row?["path"] is JsonValue value && value.TryGetValue<string>(out var path) && ScoutStore.SamePath(path, root));
        if (!ScoutStore.SamePath(input.SourcePath, root) && !hasRootAlias) throw new ArgumentException("Архив принадлежит другому корню проекта и не содержит его прежнего алиаса. Импортируйте его в соответствующий проект, без переназначения истории.");
        if (input.Items is null || input.Tables is null || input.Items.Count > 10000 || input.Items.Any(item => item is null) || input.Items.Select(item => item.Id).Distinct().Count() != input.Items.Count)
            throw new ArgumentException("Некорректный или слишком большой архив.");
        foreach (var item in input.Items)
            if (string.IsNullOrWhiteSpace(item.Id) || !item.Id.StartsWith("BSR-", StringComparison.Ordinal) || item.Sequence < 1 || !ValidStatus(item.Status) || string.IsNullOrWhiteSpace(item.Title) || string.IsNullOrWhiteSpace(item.Observation) || item.History is null ||
                !DateTimeOffset.TryParse(item.CreatedAt, out _) || !DateTimeOffset.TryParse(item.UpdatedAt, out _)) throw new ArgumentException("Архив содержит некорректный отчёт. Частичный импорт запрещён.");
        return store.Command(project, input.RequestId, Digest("import", input, ScoutJson.Default.ImportRequest), state =>
        {
            if (state.Imports.Any(row => row.SourceId == input.SourceId)) return (state, new JsonObject { ["imported"] = input.Items.Count, ["alreadyImported"] = true });
            if (state.Items.Count + input.Items.Count > 10000 || input.Items.Any(item => state.Items.Any(existing => existing.Id == item.Id))) throw new InvalidOperationException("Архив пересекается с сохранёнными отчётами либо превышен предел. Ничего не перезаписано.");
            // Sequence is presentation-local; original sequence is also preserved in the raw history.
            var next = state.NextSequence;
            var imported = input.Items.OrderBy(item => item.Sequence).Select(item => new Observation(item.Id, next++, item.Project, item.Title, item.Location, item.Observation,
                item.Impact, item.SuggestedAction, item.DiscoveredDuring, item.Status, item.CreatedAt, item.UpdatedAt, [], [], (JsonObject)item.History.DeepClone())).ToArray();
            var archive = new ImportArchive(input.SourceId, input.SourcePath, (JsonObject)input.Tables.DeepClone());
            return (state with { NextSequence = next, Items = [.. state.Items, .. imported], Imports = [.. state.Imports, archive] }, new JsonObject { ["imported"] = imported.Length, ["alreadyImported"] = false });
        });
    }
    internal async Task<string> DirectoryFor(Guid project, string? directory, CancellationToken token)
    {
        var root = await projects.RepositoryAsync(project, token);
        if (directory is null || ScoutStore.SamePath(root, directory)) return ScoutStore.PathKey(root);
        if (!Path.IsPathFullyQualified(directory)) throw new ArgumentException("Нужен абсолютный путь worktree.");
        using var admission = await resources.Io(token);
        var identity = await identities.ReadAsync(root, directory, token);
        if (identity.State != "Ready" || identity.Directory is null || !ScoutStore.SamePath(identity.Directory, directory)) throw new ArgumentException("Путь не является доступной зарегистрированной worktree этого проекта.");
        return ScoutStore.PathKey(directory);
    }
    internal async Task<string> ReviewDirectoryFor(Guid project, string original, CancellationToken token)
    {
        var root = await projects.RepositoryAsync(project, token);
        var movedRoot = store.Read(project, state => state.Imports.Any(import => import.Tables["project_paths"] is JsonArray paths &&
            paths.Any(row => row?["path"] is JsonValue value && value.TryGetValue<string>(out var path) && ScoutStore.SamePath(path, original)) &&
            paths.Any(row => row?["path"] is JsonValue value && value.TryGetValue<string>(out var path) && ScoutStore.SamePath(path, root))));
        return await DirectoryFor(project, movedRoot ? root : original, token);
    }
    internal static bool Active(Observation item) => item.Status is "open" or "accepted" or "planned";
    internal static Observation Find(ProjectState state, string id) => state.Items.SingleOrDefault(item => item.Id == id) ?? throw new KeyNotFoundException("Отчёт этого проекта не найден.");
    internal static ProjectState Replace(ProjectState state, Observation item) => state with { Items = state.Items.Select(row => row.Id == item.Id ? item : row).ToList() };
    private static string Digest<T>(string kind, T input, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type) => ScoutStore.Digest(kind + "\n" + JsonSerializer.Serialize(input, type));
    private static void Required(string text, int limit, string label) { if (string.IsNullOrWhiteSpace(text) || text.Length > limit) throw new ArgumentException($"{label}: нужен текст до {limit} символов."); }
    private static void Optional(string? text, int limit) { if (text?.Length > limit) throw new ArgumentException($"Поле превышает {limit} символов; текст не обрезается."); }
}
