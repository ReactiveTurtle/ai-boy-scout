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
            monitor.Items, monitor.LastReadAt, monitor.LastCycleAt, monitor.Problem is not { } problem ? null : new(problem.Code, problem.Message, problem.DecisionId, problem.Delivery, problem.DeliveryError)),
            active, !active && monitor is { Enabled: true, Problem: null } && monitor.NextAt <= DateTimeOffset.UtcNow, JiraStatuses.Rules(state),
            (state.Creations ?? []).GroupBy(row => row.IssueId).Select(group => JiraWorktrees.Status(group.Last())!).ToArray());
    });
    internal TaskReceipt Command(Guid? project, MonitorCommand input)
    {
        if (input.Action is not ("start" or "pause" or "refresh" or "resume" or "publish")) throw new ArgumentException("Неизвестная команда наблюдения.");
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
                if ((input.Action is "resume" or "refresh" or "start") && monitor.Problem is not null)
                    throw new InvalidOperationException("Нужно ответить на текущее обращение ниже. Согласие не заменяет настройку Jira.");
                monitor = input.Action switch
                {
                    "pause" => monitor with { Enabled = false, Revision = monitor.Revision + 1 },
                    "publish" when monitor.Problem is not null => monitor with { NextAt = now, Enabled = true, Revision = monitor.Revision + 1 },
                    "publish" => throw new InvalidOperationException("Нет ожидающего обращения."),
                    _ => monitor with { Enabled = true, Revision = monitor.Revision + 1, NextAt = now, Phase = "discover", Cursor = 0, CycleStartedAt = now }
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
            if (monitor.Phase == "discover")
            {
                var page = await jira.Assigned(project, monitor.Account, monitor.Cursor, token, terminal.ToArray()); await Guard(project, token);
                Save(project, monitor, page.ConnectionRevision, current =>
                {
                    var items = current.Items.ToList(); var capacity = false;
                    foreach (var issue in page.Items)
                    {
                        var index = items.FindIndex(row => row.Issue.Id == issue.Id);
                        if (index >= 0) items[index] = items[index] with { Issue = issue, ReadAt = page.ObservedAt, Error = null };
                        else if (items.Count < 2000) items.Add(new(issue, page.ObservedAt, page.ObservedAt));
                        else capacity = true;
                    }
                    var problem = capacity || page.NextStartAt > JiraSource.AssignedMaximumStart
                        ? Problem(project, "JiraMonitorCapacity", "Достигнут предел наблюдения (2000 задач или 10000 позиций поиска). Сохранённые задачи не удалены; полный список не подтверждён. Требуется отдельное решение по ёмкости, а не автоматическое удаление истории.") : null;
                    return current with { Items = items, Account = page.Account, Cursor = problem is not null ? current.Cursor : page.NextStartAt ?? 0, Phase = problem is not null || page.NextStartAt is not null ? "discover" : "refresh",
                        LastReadAt = page.ObservedAt, NextAt = DateTimeOffset.UtcNow, Problem = problem };
                });
            }
            else
            {
                var segment = monitor.Items.Skip(monitor.Cursor).Take(50).ToArray();
                if (segment.Length == 0) { await Guard(project, token); Save(project, monitor, revision, Complete); return; }
                var group = segment.Where(row => !terminal.Contains(row.Issue.StatusId)).ToArray();
                if (group.Length == 0)
                {
                    await Guard(project, token);
                    Save(project, monitor, revision, current => current.Cursor + segment.Length >= current.Items.Count ? Complete(current) : current with { Cursor = current.Cursor + segment.Length, NextAt = DateTimeOffset.UtcNow }); return;
                }
                var page = await jira.Tracked(project, monitor.Account, group.Select(row => row.Issue.Id).ToArray(), token); await Guard(project, token);
                Save(project, monitor, page.ConnectionRevision, current =>
                {
                    var returned = page.Items.ToDictionary(row => row.Id, StringComparer.Ordinal);
                    var items = current.Items.ToList();
                    var requested = group.Select(row => row.Issue.Id).ToHashSet(StringComparer.Ordinal);
                    for (var index = monitor.Cursor; index < monitor.Cursor + segment.Length; index++)
                    {
                        if (!requested.Contains(items[index].Issue.Id)) continue;
                        items[index] = returned.TryGetValue(items[index].Issue.Id, out var issue)
                            ? items[index] with { Issue = issue, ReadAt = page.ObservedAt, Error = null }
                            : items[index] with { Error = "Jira не вернула задачу: она удалена или недоступна этому аккаунту. Прежние данные сохранены; проверьте доступ по ссылке Jira и повторите обновление." };
                    }
                    var next = current with { Items = items, Account = page.Account, Cursor = current.Cursor + segment.Length, LastReadAt = page.ObservedAt, NextAt = DateTimeOffset.UtcNow };
                    return next.Cursor >= items.Count ? Complete(next) : next;
                });
            }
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
    private static JiraMonitor Complete(JiraMonitor current)
    {
        var now = DateTimeOffset.UtcNow;
        var next = now.AddHours(1);
        return current with { Phase = "discover", Cursor = 0, LastCycleAt = now, NextAt = next, CycleStartedAt = next };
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
