using ModuleContracts.Plugins;

namespace TodoGraph.TasksPlugin;

// Owner-local cutover, under the same bounded monitor admission as background Jira work.
internal sealed class BoardLifecycle(TaskStore store, IPluginPublicApi api, IPluginProjectScope ownership,
    IPluginProjectSettings preferences, IPluginProjectContext projects, MonitorWork work)
{
    internal async Task Guard(CancellationToken token)
    {
        var descriptor = await api.DescribeAsync("tasks", null, token);
        if (descriptor["available"]?.GetValue<bool>() != true || descriptor["ownerProjectId"] is not null)
            throw new UnauthorizedAccessException("Общая доска доступна только общему включённому пакету.");
    }
    internal async Task<BoardStatus> Status(CancellationToken token)
    {
        await Guard(token);
        if (store.HasBoard) return new(true, [], LegacyProjectId: store.Read(null, state => state.MigrationSourceProjectId));
        var sources = new List<BoardSource>(); string? blocked = null;
        var count = 0;
        foreach (var project in store.Projects())
        {
            if (++count > 1000) throw new IOException("Каталог исходных данных превысил 1000 проектов. Автоматический перенос остановлен; данные не изменялись.");
            if (!ownership.Allows("tasks", project) || (await preferences.DisabledAsync(project, token)).Contains("tasks"))
            { blocked = "Есть недоступный источник прежних данных. Проверьте включение плагина для исходного проекта, затем повторите перенос."; continue; }
            var state = store.Read(project, state => state);
            if (state.Jira is null && state.Monitor is null) continue;
            var root = await projects.RepositoryAsync(project, token);
            sources.Add(new(project, Path.GetFileName(root.TrimEnd('/', '\\')), state.Monitor?.Items.Count ?? 0));
        }
        return new(false, sources, blocked);
    }
    internal async Task Ensure(CancellationToken token)
    {
        var status = await Status(token);
        if (status.Ready || status.Error is not null || status.Sources.Count > 1) return;
        using var slot = work.Enter(null); if (slot is null) return;
        status = await Status(token);
        if (status.Ready || status.Error is not null || status.Sources.Count > 1) return;
        store.InitializeBoard(status.Sources.SingleOrDefault()?.ProjectId);
    }
    internal async Task<BoardStatus> Initialize(InitializeBoard input, CancellationToken token)
    {
        if (input.RequestId == Guid.Empty) throw new ArgumentException("Не указан адрес переноса.");
        using var slot = work.Enter(null) ?? throw new JiraReadFailure("JiraBusy", "Доска подготавливается. Дождитесь окончания и повторите проверку.", 429);
        var status = await Status(token);
        if (status.Ready)
        {
            if (status.LegacyProjectId != input.SourceProjectId) throw new InvalidOperationException("Доска уже перенесена из другого источника. Прежние данные не изменялись.");
            return status;
        }
        if (status.Error is not null) throw new InvalidOperationException(status.Error);
        if (input.SourceProjectId is { } id && !status.Sources.Any(source => source.ProjectId == id) || input.SourceProjectId is null && status.Sources.Count != 0)
            throw new InvalidOperationException("Выберите исходное подключение. Разные аккаунты не объединяются автоматически.");
        store.InitializeBoard(input.SourceProjectId);
        return new(true, [], LegacyProjectId: input.SourceProjectId);
    }
}
