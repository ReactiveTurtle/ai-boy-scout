using System.Text.Json;

namespace TodoGraph.TasksPlugin;

internal sealed class JiraStatuses(TaskStore store)
{
    internal const string DefaultColor = "#64748b";
    internal static bool Color(string? value) => value is { Length: 7 } && value[0] == '#' && value.AsSpan(1).ToString().All(char.IsAsciiHexDigit);
    internal static bool Valid(JiraStatusPreferences value) => value.Revision > 0 && value.Rules is not null && value.Rules.Count <= 4096 &&
        value.Rules.All(row => row is not null && !string.IsNullOrWhiteSpace(row.Id) && row.Id.Length <= 128 && !row.Id.Any(char.IsControl) &&
            !string.IsNullOrWhiteSpace(row.Name) && row.Name.Length <= 512 && Color(row.Color) && (!row.Terminal || NumericId(row.Id))) && value.Rules.Count(row => row.Terminal) <= 128 && value.Rules.Select(row => row.Id).Distinct(StringComparer.Ordinal).Count() == value.Rules.Count;
    internal static bool NumericId(string? value) => value is { Length: > 0 and <= 19 } && value[0] != '0' && value.All(char.IsAsciiDigit) && long.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _);
    internal static HashSet<string> TerminalIds(ProjectState state) => (state.Statuses?.Rules ?? []).Where(row => row.Terminal).Select(row => row.Id).ToHashSet(StringComparer.Ordinal);
    internal static bool IsTerminal(ProjectState state, string issue) => state.Monitor?.Items.SingleOrDefault(row => row.Issue.Id == issue) is { } item && TerminalIds(state).Contains(item.Issue.StatusId);

    // Merge is pure. Reading a legacy snapshot must not silently write settings.
    // Remember IDs even at Count=0 so reappearing/renamed statuses are not 'new'.
    internal static List<JiraStatusRule> Rules(ProjectState state)
    {
        var known = state.Statuses?.Rules ?? [];
        var observed = (state.Monitor?.Items ?? []).GroupBy(row => row.Issue.StatusId, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.MaxBy(row => row.ReadAt)!.Issue.Status, StringComparer.Ordinal);
        var existing = known.Select(row => observed.TryGetValue(row.Id, out var name) ? row with { Name = name } : row).ToList();
        var ids = known.Select(row => row.Id).ToHashSet(StringComparer.Ordinal);
        var added = observed.Where(pair => !ids.Contains(pair.Key)).OrderBy(pair => pair.Value, StringComparer.OrdinalIgnoreCase).ThenBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => new JiraStatusRule(pair.Key, pair.Value, DefaultColor));
        return [.. added, .. existing];
    }
    internal static ProjectState Synchronize(ProjectState state)
    {
        var rules = Rules(state);
        if (state.Statuses is null && rules.Count == 0 || state.Statuses is not null && state.Statuses.Rules.SequenceEqual(rules)) return state;
        if (rules.Count > 4096) throw new IOException("Каталог статусов превысил 4096 записей; прежние настройки не удалены.");
        return state with { Statuses = new((state.Statuses?.Revision ?? 0) + 1, rules) };
    }
    internal JiraStatusSettingsView Read(Guid? project) => store.Read(project, state =>
    {
        var counts = (state.Monitor?.Items ?? []).GroupBy(row => row.Issue.StatusId, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        return new JiraStatusSettingsView(project, state.Statuses?.Revision ?? 0,
            Rules(state).Select(row => new JiraStatusRow(row.Id, row.Name, row.Color, counts.GetValueOrDefault(row.Id), row.Terminal)).ToArray());
    });
    internal TaskReceipt Save(Guid? project, SaveJiraStatuses input)
    {
        if (input.ExpectedRevision < 0 || input.Rules is null || input.Rules.Count > 4096 ||
            input.Rules.Any(row => row is null || string.IsNullOrWhiteSpace(row.Id) || row.Id.Length > 128 || !Color(row.Color)) ||
            input.Rules.Select(row => row.Id).Distinct(StringComparer.Ordinal).Count() != input.Rules.Count)
            throw new ArgumentException("Нужен список разных известных статусов с цветами в формате #RRGGBB, не более 4096.");
        var digest = TaskStore.Digest(JsonSerializer.Serialize(input, TaskJson.Default.SaveJiraStatuses));
        return store.Change(project, state =>
        {
            if (TaskStore.Prior(state, input.RequestId, "statuses", digest) is { } prior) return (state, TaskStore.View(prior));
            if ((state.Statuses?.Revision ?? 0) != input.ExpectedRevision) throw new InvalidOperationException("Порядок, цвета или каталог статусов изменились. Перечитайте настройки; ваш черновик можно применить к новой редакции.");
            var known = Rules(state).ToDictionary(row => row.Id, StringComparer.Ordinal);
            if (input.Rules.Any(row => !known.ContainsKey(row.Id))) throw new ArgumentException("Можно настраивать только статусы, уже замеченные плагином. Создание/изменение статуса Jira не выполняется.");
            if (input.Rules.Count != known.Count) throw new InvalidOperationException("Список статусов неполный или появился новый статус. Перечитайте настройки перед сохранением.");
            var rules = input.Rules.Select(row => known[row.Id] with { Color = row.Color.ToLowerInvariant(), Terminal = row.Terminal ?? known[row.Id].Terminal }).ToList();
            if (rules.Count(row => row.Terminal) > 128 || rules.Any(row => row.Terminal && !NumericId(row.Id))) throw new ArgumentException("Можно выбрать до 128 завершающих статусов с числовыми Jira ID. Имена в JQL не подставляются.");
            var preferences = new JiraStatusPreferences(input.ExpectedRevision + 1, rules);
            var policyChanged = !rules.Where(row => row.Terminal).Select(row => row.Id).ToHashSet(StringComparer.Ordinal).SetEquals(known.Values.Where(row => row.Terminal).Select(row => row.Id));
            var monitor = state.Monitor;
            if (policyChanged && monitor is not null) monitor = monitor with { Revision = monitor.Revision + 1, Phase = "discover", Cursor = 0, Loading = null,
                NextAt = monitor.Enabled && monitor.Problem is null ? DateTimeOffset.UtcNow : monitor.NextAt, CycleStartedAt = DateTimeOffset.UtcNow };
            var receipt = new Receipt(input.RequestId, "statuses", digest, null, null, null, preferences.Revision);
            return (state with { Statuses = preferences, Monitor = monitor, Receipts = [.. state.Receipts, receipt] }, TaskStore.View(receipt));
        });
    }
}
