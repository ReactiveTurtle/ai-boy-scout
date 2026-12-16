using System.Globalization;

namespace TodoGraph.TasksPlugin;

internal sealed record JiraPageInfo(int Index, int Size, int Total, int Mine, int Previous, IReadOnlyList<JiraStatusRow> Statuses);
internal sealed record MonitorPageView(Guid? ProjectId, JiraMonitorStatus? Monitor, bool Active, bool Queued,
    IReadOnlyList<JiraStatusRule> Statuses, IReadOnlyList<JiraCreationStatus> Creations, JiraPageInfo Page,
    IReadOnlyList<WorktreeSearchSummary> Searches);

internal sealed class JiraBoardPage(TaskStore store, MonitorWork work)
{
    internal MonitorPageView Read(Guid? project, string group, string query, string statusId, int page, int size, IReadOnlyList<string>? statusIds = null)
    {
        if (group is not ("mine" or "previous") || query.Length > 300 || statusId.Length > 128 || page is < 0 or > 10000 || size is < 1 or > 50)
            throw new ArgumentException("Некорректный фильтр или страница: размер от 1 до 50.");
        if (statusIds is not null && (statusId.Length > 0 || statusIds.Count > 128 || statusIds.Any(id => id is null || id.Length > 128 || id.Any(char.IsControl)) ||
            statusIds.Any(string.IsNullOrWhiteSpace) && !(statusIds.Count == 1 && statusIds[0] == "")))
            throw new ArgumentException("Выберите до 128 статусов. Не смешивайте statusId и statusIds; пустой statusIds означает явное отсутствие выбранных статусов.");
        var selected = statusIds is null ? statusId.Length == 0 ? null : new HashSet<string>([statusId], StringComparer.Ordinal) :
            new HashSet<string>(statusIds.Where(id => id.Length > 0), StringComparer.Ordinal);
        return store.Read(project, state =>
        {
            var monitor = state.Monitor; var rules = JiraStatuses.Rules(state); var items = monitor?.Items ?? [];
            var mine = items.Count(row => row.Issue.AssigneeKey == monitor?.Account?.Key);
            var text = query.Trim();
            var filtered = items.Where(row => (row.Issue.AssigneeKey == monitor?.Account?.Key) == (group == "mine"))
                .Where(row => text.Length == 0 || new[] { row.Issue.Key, row.Issue.Title, row.Issue.Status, row.Issue.AssigneeDisplayName }
                    .Any(value => value?.Contains(text, StringComparison.OrdinalIgnoreCase) == true)).ToArray();
            var counts = filtered.GroupBy(row => row.Issue.StatusId).ToDictionary(rows => rows.Key, rows => rows.Count(), StringComparer.Ordinal);
            var options = rules.Select(rule => new JiraStatusRow(rule.Id, rule.Name, rule.Color, counts.GetValueOrDefault(rule.Id), rule.Terminal)).ToArray();
            var positions = rules.Select((rule, index) => (rule.Id, index)).ToDictionary(row => row.Id, row => row.index, StringComparer.Ordinal);
            var natural = CultureInfo.GetCultureInfo("ru-RU").CompareInfo;
            var order = Comparer<ObservedJiraTask>.Create((a, b) =>
            {
                var cmp = positions.GetValueOrDefault(a.Issue.StatusId, -1).CompareTo(positions.GetValueOrDefault(b.Issue.StatusId, -1));
                if (cmp != 0) return cmp;
                cmp = natural.Compare(a.Issue.Key, b.Issue.Key, CompareOptions.IgnoreCase | CompareOptions.NumericOrdering);
                return cmp != 0 ? cmp : StringComparer.Ordinal.Compare(a.Issue.Id, b.Issue.Id);
            });
            var sorted = filtered.Where(row => selected is null || selected.Contains(row.Issue.StatusId)).Order(order).ToArray();
            var index = Math.Min(page, Math.Max(0, (sorted.Length - 1) / size));
            var portion = sorted.Skip(index * size).Take(size).ToArray(); var ids = portion.Select(row => row.Issue.Id).ToHashSet(StringComparer.Ordinal);
            var active = work.Active(project);
            return new MonitorPageView(project, monitor is null ? null : new(monitor.Enabled, monitor.Revision, monitor.StartedAt, monitor.Account,
                portion, monitor.LastReadAt, monitor.LastCycleAt, monitor.Problem is not { } p ? null : new(p.Code, p.Message, p.DecisionId, p.Delivery, p.DeliveryError), JiraLoading.View(monitor, active)),
                active, !active && monitor is { Enabled: true, Problem: null } && monitor.NextAt <= DateTimeOffset.UtcNow, rules,
                (state.Creations ?? []).Where(row => ids.Contains(row.IssueId)).GroupBy(row => row.IssueId).Select(rows => JiraWorktrees.Status(rows.Last())!).ToArray(),
                new(index, size, sorted.Length, mine, items.Count - mine, options),
                (state.Searches ?? []).Where(row => ids.Contains(row.IssueId)).GroupBy(row => row.IssueId)
                    .Select(rows => rows.Last()).Select(row => new WorktreeSearchSummary(row.RequestId, row.ProjectId, row.IssueId,
                        row.State, row.Message, row.Candidates?.Count ?? 0, row.Problem is not { } p ? null : new(p.Code, p.Message, p.DecisionId, p.Delivery, p.DeliveryError))).ToArray());
        });
    }
}
