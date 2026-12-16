using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModuleContracts.Inbox;
using ModuleContracts.Plugins;

namespace TodoGraph.TasksPlugin;

// One private-generation owner for worker/decision network work, no waiting queue.
// UI commands only persist/coalesce desired state; JiraSource additionally shares its
// existing network gate with settings/check/preview.
internal sealed class MonitorWork
{
    private readonly object sync = new();
    private Guid? active;
    private bool occupied;
    internal bool Active(Guid? project) { lock (sync) return occupied && active == project; }
    internal IDisposable? Enter(Guid? project)
    {
        lock (sync) { if (occupied) return null; occupied = true; active = project; return new Lease(this); }
    }
    private sealed class Lease(MonitorWork owner) : IDisposable
    {
        private MonitorWork? current = owner;
        public void Dispose() { var value = Interlocked.Exchange(ref current, null); if (value is not null) lock (value.sync) { value.active = null; value.occupied = false; } }
    }
}

internal sealed class JiraMonitoring(TaskStore store, JiraSettings settings, JiraSource jira, MonitorWork work,
    IPluginProjectScope ownership, IPluginProjectSettings preferences, IPluginProjectAvailability availability,
    IPluginProjectContext projects, IServiceProvider services, BoardLifecycle board)
{
    internal MonitorView Read(Guid? project) => store.Read(project, state =>
    {
        var monitor = state.Monitor; var active = work.Active(project);
        return new MonitorView(project, monitor is null ? null : new(monitor.Enabled, monitor.Revision, monitor.StartedAt, monitor.Account,
             monitor.Items, monitor.LastReadAt, monitor.LastCycleAt, monitor.Problem is not { } problem ? null : new(problem.Code, problem.Message, problem.DecisionId, problem.Delivery, problem.DeliveryError), JiraLoading.View(monitor, active)),
            active, !active && monitor is { Enabled: true, Problem: null } && monitor.NextAt <= DateTimeOffset.UtcNow, JiraStatuses.Rules(state),
            (state.Creations ?? []).GroupBy(row => row.IssueId).Select(group => JiraWorktrees.Status(group.Last())!).ToArray());
    });
    internal TaskReceipt Command(Guid? project, MonitorCommand input)
    {
        if (input.Action is not ("start" or "pause" or "refresh" or "resume" or "publish" or "discover" or "refreshKnown")) throw new ArgumentException("Неизвестная команда наблюдения.");
        var digest = TaskStore.Digest(JsonSerializer.Serialize(input, TaskJson.Default.MonitorCommand));
        return store.Change(project, state =>
        {
            if (TaskStore.Prior(state, input.RequestId, "monitor", digest) is { } prior) return (state, TaskStore.View(prior));
            var monitor = state.Monitor; var now = DateTimeOffset.UtcNow;
            if ((monitor?.Revision ?? 0) != input.ExpectedRevision) throw new InvalidOperationException("Состояние наблюдения изменилось. Перечитайте его перед командой.");
            if (monitor is null)
            {
                if (input.Action != "start") throw new InvalidOperationException("Сначала начните наблюдение.");
                monitor = new(true, 1, now, null, [], "discover", 0, now, now);
            }
            else
            {
                if ((input.Action is "resume" or "refresh" or "start" or "discover" or "refreshKnown") && monitor.Problem is not null)
                    throw new InvalidOperationException("Нужно ответить на текущее обращение ниже. Согласие не заменяет настройку Jira.");
                monitor = input.Action switch
                {
                    "pause" => monitor with { Enabled = false, Revision = monitor.Revision + 1 },
                    "publish" when monitor.Problem is not null => monitor with { NextAt = now, Enabled = true, Revision = monitor.Revision + 1 },
                    "publish" => throw new InvalidOperationException("Нет ожидающего обращения."),
                    "discover" => JiraLoading.Apply(monitor with { Enabled = true, Revision = monitor.Revision + 1 }, JiraLoading.From(monitor) with { DiscoveryCursor = 0, PendingIds = [], NextDiscoveryCursor = null, DiscoveryDueAt = now }),
                    "refreshKnown" => JiraLoading.Apply(monitor with { Enabled = true, Revision = monitor.Revision + 1 }, JiraLoading.From(monitor) with { RefreshCursor = 0, RefreshCount = null, RefreshDueAt = now }),
                    "resume" => JiraLoading.Apply(monitor with { Enabled = true, Revision = monitor.Revision + 1 }, JiraLoading.From(monitor) with { DiscoveryDueAt = now, RefreshDueAt = now }),
                    _ => monitor with { Enabled = true, Revision = monitor.Revision + 1, NextAt = now, Phase = "discover", Cursor = 0, CycleStartedAt = now, Loading = null }
                };
            }
            var receipt = new Receipt(input.RequestId, "monitor", digest, null, null, monitor.Revision);
            return (state with { Monitor = monitor, Receipts = [.. state.Receipts, receipt] }, TaskStore.View(receipt));
        });
    }

    private async Task Guard(Guid? scope, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (scope is not { } project) { await board.Guard(token); return; }
        if (!ownership.Allows("tasks", project) || (await preferences.DisabledAsync(project, token)).Contains("tasks") ||
            !await availability.EnabledAsync("tasks", project, token)) throw new UnauthorizedAccessException("Наблюдение недоступно в этом проекте.");
        await projects.RepositoryAsync(project, token);
    }
    private bool Save(Guid? project, JiraMonitor before, int connectionRevision, Func<JiraMonitor, JiraMonitor> change) => store.Change(project, state =>
        state.Monitor is not { Enabled: true } current || current.Revision != before.Revision || (state.Jira?.Revision ?? 0) != connectionRevision
            ? (state, false) : (JiraStatuses.Synchronize(JiraStatuses.Synchronize(state) with { Monitor = change(current) }), true));

    internal async Task Tick(Guid? project, CancellationToken token)
    {
        using var admission = work.Enter(project); if (admission is null) return;
        await Guard(project, token);
        var monitor = store.Read(project, state => state.Monitor);
        if (monitor is not { Enabled: true } || monitor.NextAt > DateTimeOffset.UtcNow) return;
        if (monitor.Problem is not null) { await Decision(project, monitor, token); return; }
        var revision = settings.Read(project).Revision;
        var terminal = store.Read(project, JiraStatuses.TerminalIds);
        try
        {
            if (monitor.Account is null)
            {
                var identity = await jira.Account(project, token); await Guard(project, token);
                Save(project, monitor, identity.ConnectionRevision, current => current with { Account = identity.Account, NextAt = DateTimeOffset.UtcNow });
                return;
            }
            var loading = JiraLoading.From(monitor); var now = DateTimeOffset.UtcNow;
            var discoveryDue = loading.DiscoveryDueAt <= now; var refreshDue = loading.RefreshDueAt <= now;
            if (!discoveryDue && !refreshDue) return;
            var lane = discoveryDue && (!refreshDue || loading.LastLane == "refresh") ? "discover" : "refresh";
            loading = loading with { LastLane = lane };
            if (lane == "refresh" && loading.RefreshCount is null) loading = loading with { RefreshCount = monitor.Items.Count };
            if (!Save(project, monitor, revision, current => JiraLoading.Apply(current, loading))) return;
            if (lane == "discover") await Discover(project, monitor, loading, terminal, revision, token);
            else await Refresh(project, monitor, loading, terminal, revision, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (JiraReadFailure error) when (error.Code == "JiraBusy") { Save(project, monitor, revision, current => current with { NextAt = DateTimeOffset.UtcNow.AddSeconds(5) }); }
        catch (JiraReadFailure error)
        {
            await Guard(project, token);
            Save(project, monitor, revision, current => current with { Problem = Problem(project, error.Code, error.Message), NextAt = DateTimeOffset.UtcNow });
        }
        catch (IOException)
        {
            await Guard(project, token);
            Save(project, monitor, revision, current => current with { Problem = Problem(project, "JiraMonitorStorage", "Не удалось сохранить порцию наблюдений. Прежний снимок сохранён; проверьте каталог данных, доступ и предел 8 МиБ перед продолжением."), NextAt = DateTimeOffset.UtcNow });
        }
    }
    private static JiraLoading DiscoveryAdvance(JiraLoading value)
    {
        var now = DateTimeOffset.UtcNow;
        return value.PendingIds.Count > 0 ? value : value.NextDiscoveryCursor is { } next
            ? value with { DiscoveryCursor = next, NextDiscoveryCursor = null, DiscoveryDueAt = now }
            : value with { DiscoveryCursor = 0, DiscoveryDueAt = now.AddHours(1), LastDiscoveryAt = now };
    }
    private static JiraLoading RefreshComplete(JiraLoading value)
    {
        var now = DateTimeOffset.UtcNow;
        return value with { RefreshCursor = 0, RefreshCount = null, RefreshDueAt = now.AddHours(1), LastRefreshCompletedAt = now };
    }
    private async Task Discover(Guid? project, JiraMonitor before, JiraLoading loading, HashSet<string> terminal, int revision, CancellationToken token)
    {
        // A setup retry is not permission to exceed durable/source capacity.
        // Keep the remaining IDs and an actionable addressed problem, rather than
        // overflowing storage or falling into an unhandled cursor validation error.
        if (loading.DiscoveryCursor > JiraSource.AssignedMaximumStart || before.Items.Count >= 2000 && loading.PendingIds.Count > 0)
        {
            Save(project, before, revision, current => current with { Problem = Problem(project, "JiraMonitorCapacity", "Достигнут предел наблюдения (2000 задач или10000позиций). История и очередь новых задач сохранены; отложите наблюдение либо согласуйте отдельное расширение ёмкости.") });
            return;
        }
        if (loading.PendingIds.Count == 0)
        {
            var page = await jira.Discover(project, before.Account!, loading.DiscoveryCursor, terminal.ToArray(), token); await Guard(project, token);
            Save(project, before, page.ConnectionRevision, current =>
            {
                var known = current.Items.Select(row => row.Issue.Id).ToHashSet(StringComparer.Ordinal);
                var pending = page.Ids.Where(id => !known.Contains(id)).ToList();
                var capacity = current.Items.Count + pending.Count > 2000 || page.NextStartAt > JiraSource.AssignedMaximumStart;
                var next = loading with { PendingIds = pending, NextDiscoveryCursor = page.NextStartAt };
                return JiraLoading.Apply(current with { Account = page.Account, Problem = capacity ? Problem(project, "JiraMonitorCapacity", "Достигнут предел наблюдения (2000 задач или10000позиций). История и очередь новых задач сохранены; требуется отдельное решение по ёмкости.") : null }, capacity ? next : DiscoveryAdvance(next));
            });
            return;
        }
        var id = loading.PendingIds[0];
        var read = await jira.Issue(project, before.Account!, id, token); await Guard(project, token);
        Save(project, before, read.ConnectionRevision, current =>
        {
            var items = current.Items.ToList();
            // Assignment/status may change between light discovery and hydration.
            if (!items.Any(row => row.Issue.Id == id) && read.Issue.AssigneeKey == read.Account.Key && !terminal.Contains(read.Issue.StatusId))
                items.Add(new(read.Issue, read.ObservedAt, read.ObservedAt));
            var next = DiscoveryAdvance(loading with { PendingIds = loading.PendingIds.Skip(1).ToList() });
            return JiraLoading.Apply(current with { Items = items, Account = read.Account, LastReadAt = read.ObservedAt }, next);
        });
    }
    private async Task Refresh(Guid? project, JiraMonitor before, JiraLoading loading, HashSet<string> terminal, int revision, CancellationToken token)
    {
        var count = loading.RefreshCount ?? before.Items.Count; var cursor = loading.RefreshCursor;
        while (cursor < count && terminal.Contains(before.Items[cursor].Issue.StatusId)) cursor++;
        loading = loading with { RefreshCursor = cursor, RefreshCount = count };
        if (cursor >= count) { await Guard(project, token); Save(project, before, revision, current => JiraLoading.Apply(current, RefreshComplete(loading))); return; }
        var id = before.Items[cursor].Issue.Id;
        try
        {
            var read = await jira.Issue(project, before.Account!, id, token); await Guard(project, token);
            Save(project, before, read.ConnectionRevision, current =>
            {
                var items = current.Items.Select(row => row.Issue.Id == id ? row with { Issue = read.Issue, ReadAt = read.ObservedAt, Error = null } : row).ToList();
                var next = loading with { RefreshCursor = cursor + 1, LastRefreshAt = read.ObservedAt };
                return JiraLoading.Apply(current with { Items = items, Account = read.Account, LastReadAt = read.ObservedAt }, next.RefreshCursor >= count ? RefreshComplete(next) : next);
            });
        }
        catch (JiraReadFailure error) when (error.UpstreamStatus == 404)
        {
            await Guard(project, token);
            Save(project, before, revision, current =>
            {
                var items = current.Items.Select(row => row.Issue.Id == id ? row with { Error = "Jira не вернула задачу: она удалена или недоступна. Прежние данные сохранены; проверьте доступ по ссылке и повторите обновление сохранённых." } : row).ToList();
                var next = loading with { RefreshCursor = cursor + 1 };
                return JiraLoading.Apply(current with { Items = items }, next.RefreshCursor >= count ? RefreshComplete(next) : next);
            });
        }
    }
    private static MonitorProblem Problem(Guid? project, string code, string message) => new(code, message, "tasks-monitor:" + (project?.ToString("N") ?? "board") + ":" + Guid.NewGuid().ToString("N"));
    private static readonly InboxChoiceOption[] Options = [new("retry", "Подключение исправлено — продолжить", "Повторно проверить права/аккаунт и продолжить прежнее наблюдение; Jira не изменяется."),
        new("defer", "Отложить", "Приостановить опрос и сохранить задачи/настройки."), new("cancel", "Отменить наблюдение", "Остановить опрос без удаления накопленных задач.")];

    private async Task<TaskReceipt?> Decision(Guid? project, JiraMonitor before, CancellationToken token, MonitorReply? input = null, string? digest = null)
    {
        var problem = before.Problem!;
        try
        {
            var choices = services.GetRequiredService<IInboxChoiceRequests>();
            var source = project ?? store.Read(null, state => state.MigrationSourceProjectId);
            var legacy = source is { } id && problem.ExternalId.StartsWith("tasks-monitor:" + id.ToString("N") + ":", StringComparison.Ordinal);
            var context = project is not null || legacy ? $"Проект {source}" : "Общая доска Jira";
            var request = await choices.PublishAsync(new(problem.ExternalId, legacy || project is not null ? "Задачи Jira: требуется решение" : "Доска Jira: требуется решение", $"{context}. Наблюдение остановлено: {problem.Message}\n\nОткройте настройки Jira, исправьте подключение/доступ или восстановите исходный аккаунт. Затем продолжите тот же запрос, отложите либо отмените наблюдение. Новые права, смена аккаунта и удаление истории не разрешаются этим ответом.", null, Options), token);
            await Guard(project, token);
            var current = store.Read(project, state => state.Monitor);
            if (current?.Revision != before.Revision || current.Problem?.ExternalId != problem.ExternalId) return null;
            var saved = store.Change(project, state => state.Monitor?.Revision != before.Revision || state.Monitor.Problem?.ExternalId != problem.ExternalId ? (state, false)
                : (state with { Monitor = state.Monitor with { Problem = problem with { DecisionId = request.Id, Delivery = request.Status }, NextAt = DateTimeOffset.UtcNow.AddSeconds(15) } }, true));
            if (!saved) return null;
            if (request.Reply is not { } reply) return null;
            if (reply.OptionId is not ("retry" or "defer" or "cancel")) throw new InvalidOperationException("Неизвестный ответ AInbox.");
            await choices.ResolveAsync(request.Id, reply.OptionId, "applied", "История сохранена. Все условия перепроверяются перед чтением Jira.", token);
            await Guard(project, token);
            return store.Change(project, state =>
            {
                if (state.Monitor?.Revision != before.Revision || state.Monitor.Problem?.ExternalId != problem.ExternalId) return (state, (TaskReceipt?)null);
                var changed = state.Monitor with { Enabled = reply.OptionId == "retry", Revision = before.Revision + 1, Problem = null, NextAt = DateTimeOffset.UtcNow };
                if (input is null) return (state with { Monitor = changed }, (TaskReceipt?)null);
                var receipt = new Receipt(input.RequestId, "monitorReply", digest!, null, null, changed.Revision);
                return (state with { Monitor = changed, Receipts = [.. state.Receipts, receipt] }, (TaskReceipt?)TaskStore.View(receipt));
            });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (UnauthorizedAccessException) { throw; }
        catch (Exception)
        {
            store.Change(project, state => state.Monitor?.Revision != before.Revision || state.Monitor.Problem?.ExternalId != problem.ExternalId ? (state, false)
                : (state with { Monitor = state.Monitor with { Problem = state.Monitor.Problem with { Delivery = "Undelivered", DeliveryError = "AInbox недоступен или ответ не подтверждён. Восстановите HTTP-подключение AInbox и повторите проверку обращения; локальное согласие не принято." }, NextAt = DateTimeOffset.UtcNow.AddSeconds(30) } }, true));
            return null;
        }
    }
    internal async Task<TaskReceipt> Reply(Guid? project, MonitorReply input, CancellationToken token)
    {
        if (input.OptionId is not ("retry" or "defer" or "cancel") || input.DecisionId <= 0) throw new ArgumentException("Нужны адрес обращения и допустимый ответ.");
        var digest = TaskStore.Digest(JsonSerializer.Serialize(input, TaskJson.Default.MonitorReply));
        if (store.Read(project, state => TaskStore.Prior(state, input.RequestId, "monitorReply", digest)) is { } prior) return TaskStore.View(prior);
        using var admission = work.Enter(project) ?? throw new JiraReadFailure("JiraBusy", "Проверяем состояние наблюдения. Повторите ответ на то же обращение.", 429);
        await Guard(project, token);
        var monitor = store.Read(project, state => state.Monitor);
        if (monitor?.Revision != input.ExpectedRevision || monitor.Problem?.DecisionId != input.DecisionId) throw new InvalidOperationException("Обращение или редакция изменились. Перечитайте состояние; ответ не отправлен.");
        try { await services.GetRequiredService<IInboxChoiceRequests>().ReplyAsync(input.DecisionId, input.OptionId, token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception) { throw new JiraReadFailure("AInboxUnavailable", "Отправка ответа в AInbox не подтверждена. Восстановите HTTP-подключение AInbox и проверьте то же обращение; локальное согласие не принято.", 503); }
        return await Decision(project, monitor, token, input, digest) ?? throw new JiraReadFailure("AInboxUnavailable", "Ответ или его применение пока не подтверждены. Проверьте исходную квитанцию и состояние того же обращения, не создавая новый запрос.", 503);
    }
}

internal sealed class JiraMonitorWorker(IServiceScopeFactory scopes, TaskStore store, ILogger<JiraMonitorWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<BoardLifecycle>().Ensure(stoppingToken);
                if (store.HasBoard)
                {
                    // Projects are only native-operation addresses, never parallel Jira pollers.
                    var nativeProjects = store.Read(null, state => (state.Creations ?? []).Where(row => JiraWorktrees.Pending(row.State)).Select(row => row.ProjectId).OfType<Guid>().Distinct().ToArray());
                    foreach (var project in nativeProjects)
                    {
                        stoppingToken.ThrowIfCancellationRequested();
                        try { await scope.ServiceProvider.GetRequiredService<JiraWorktrees>().Synchronize(project, stoppingToken); }
                        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
                        catch (Exception) { logger.LogWarning("Не удалось прочитать состояние worktree проекта {Project}; исходное создание не повторялось.", project); }
                    }
                    await scope.ServiceProvider.GetRequiredService<JiraMonitoring>().Tick(null, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception) { logger.LogWarning("Каталог наблюдений Jira недоступен; записи не заменены пустым состоянием."); }
            try { await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken); } catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
}
