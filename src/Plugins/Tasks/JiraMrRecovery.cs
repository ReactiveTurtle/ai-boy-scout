using System.Text.Json;
using ModuleContracts.Inbox;
using ModuleContracts.Plugins;

namespace TodoGraph.TasksPlugin;

internal sealed class JiraMrRecoveryAdmission : IDisposable
{
    private readonly SemaphoreSlim slot = new(1, 1);
    internal IDisposable? TryEnter(CancellationToken token) => slot.Wait(0, token) ? new Lease(slot) : null;
    internal IDisposable Enter(CancellationToken token) => TryEnter(token) ?? throw new JiraReadFailure("MrRecoveryBusy", "Подтверждается другое обращение MR. Повторите исходный запрос после его завершения.", 429);
    public void Dispose() => slot.Dispose();
    private sealed class Lease(SemaphoreSlim semaphore) : IDisposable
    {
        private SemaphoreSlim? current = semaphore;
        public void Dispose() => Interlocked.Exchange(ref current, null)?.Release();
    }
}

internal sealed class JiraMrRecoveryService(JiraRegistry registry, JiraMrWorktrees reads, IInboxChoiceRequests inbox,
    IPluginProjectSettings settings, JiraMrRecoveryAdmission admission)
{
    private static readonly InboxChoiceOption[] Choices = [
        new("retry", "Подключение исправлено — продолжить", "Перепроверить только исходное чтение Jira/MR/worktree. Не устанавливает и не включает плагины, не выдаёт права, не создаёт worktree и не меняет связь."),
        new("defer", "Отложить", "Сохранить контекст без дальнейшего чтения."),
        new("cancel", "Отменить поиск по MR", "Не продолжать исходное чтение. Уже сохранённая связь и история остаются.")];

    private static JiraMrRecoveryView View(JiraMrRecovery? row) => new(row is null ? null : new(row.RequestId, row.ProjectId, row.IssueId,
        row.ExpectedRevision, row.Target, row.State, row.Message, row.Problem is not { } problem ? null : new(problem.Code, problem.Message, problem.DecisionId, problem.Delivery, problem.DeliveryError), row.State == "WaitingDecision" && (row.ReplyIntent is not null || row.ReplyObserved)));
    private JiraMrRecovery Get(Guid project, string issue, Guid original) => registry.Read(project, state =>
        state.MrRecoveries?.SingleOrDefault(row => row.RequestId == original && row.ProjectId == project && row.IssueId == issue) ?? throw new KeyNotFoundException("Исходное обращение этого проекта и задачи не найдено."));
    internal JiraMrRecoveryView Read(Guid project, string issue) => registry.Read(project, state => View(state.MrRecoveries?.LastOrDefault(row => row.ProjectId == project && row.IssueId == issue)));
    private async Task Enabled(Guid project, CancellationToken token)
    {
        if ((await settings.DisabledAsync(project, token)).Contains("tasks")) throw new UnauthorizedAccessException("Доска Jira отключена для проекта. Обращение не применяется; чтение не выполняется.");
    }
    private void Current(JiraMrRecovery row) => reads.Recheck(row.ProjectId, row.IssueId, (row.Account, row.ExpectedRevision));
    private void Change(Guid project, Guid id, Func<JiraMrRecovery, JiraMrRecovery> change) => registry.Change(project, state =>
        (state with { MrRecoveries = state.MrRecoveries!.Select(row => row.RequestId == id ? change(row) : row).ToList() }, true));
    private async Task<string?> Check(Guid project, string issue, JiraMrReadTarget target, CancellationToken token)
    {
        try
        {
            if (target.Stage == "links") await reads.Links(project, issue, token);
            else if (target.Stage == "candidates")
            {
                var result = await reads.Candidates(project, issue, target.Url!, token);
                if (result.Error is not null) return result.Error;
            }
            else await reads.Verify(project, issue, target.Url!, target.Directory!, token);
            return null;
        }
        catch (JiraReadFailure error) when (error.Status != 429 && error.Code != "JiraAccountChanged") { return error.Message; }
        catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException or HttpRequestException or IOException)
        { return "Чтение выбранной задачи/MR/worktree не подтверждено. Проверьте подключение Jira и GitLab, доступ read_api, включение совместимых источников и каталог worktree выбранного проекта. Прежняя связь не меняется."; }
    }
    private static void Validate(StartJiraMrRecovery input)
    {
        var target = input.Target;
        if (input.RequestId == Guid.Empty || input.ExpectedRevision < 0 || target is null || target.Stage is not ("links" or "candidates" or "verify")) throw new ArgumentException("Нужны original RequestId, редакция связи и исходный этап чтения.");
        if (target.Stage == "links" && (target.Url is not null || target.Directory is not null) || target.Stage == "candidates" && target.Directory is not null) throw new ArgumentException("Параметры не соответствуют исходному чтению.");
        if (target.Stage != "links" && (target.Url is not { Length: > 0 and <= 4096 } url || url.Any(char.IsControl) || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)) throw new ArgumentException("Нужна исходная HTTPS ссылка MR без credentials, query и fragment.");
        if (target.Stage != "links")
        {
            var path = new Uri(target.Url!).AbsolutePath; const string marker = "/-/merge_requests/";
            var split = path.LastIndexOf(marker, StringComparison.Ordinal);
            if (split <= 1 || !long.TryParse(path.AsSpan(split + marker.Length), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var iid) || iid <= 0)
                throw new ArgumentException("Нужна исходная ссылка GitLab /-/merge_requests/ с положительным числовым номером MR.");
        }
        if (target.Stage == "verify" && (target.Directory is not { Length: > 0 and <= 4096 } directory || directory.Any(char.IsControl))) throw new ArgumentException("Нужен исходный путь worktree.");
    }
    internal async Task<JiraMrRecoveryView> Start(Guid project, string issue, StartJiraMrRecovery input, CancellationToken token)
    {
        Validate(input); await Enabled(project, token); using var slot = admission.Enter(token); registry.DemandRequest(project, input.RequestId);
        var digest = TaskStore.Digest(issue + "\n" + JsonSerializer.Serialize(input, JiraMrJson.Default.StartJiraMrRecovery));
        var prior = registry.Read(project, state => state.MrRecoveries?.SingleOrDefault(row => row.RequestId == input.RequestId));
        if (prior is not null)
        {
            if (prior.ProjectId != project || prior.IssueId != issue || prior.Digest != digest) throw new InvalidOperationException("RequestId уже относится к другому обращению/контексту.");
            return View(prior);
        }
        registry.Read(project, state => TaskStore.Prior(state, input.RequestId, "mrRecoveryStart", digest));
        var active = registry.Read(project, state => state.MrRecoveries?.LastOrDefault(row => row.ProjectId == project && row.IssueId == issue && row.State == "WaitingDecision"));
        if (active is not null)
        {
            if (active.ExpectedRevision == input.ExpectedRevision && active.Target == input.Target) return View(active);
            throw new InvalidOperationException("Есть адресное обращение по другому чтению этой задачи. Сначала ответьте на него или отмените через AInbox; новое обращение не создано.");
        }
        var captured = reads.Snapshot(project, issue);
        if (captured.Revision != input.ExpectedRevision) throw new InvalidOperationException("Связь изменилась. Перечитайте задачу перед созданием обращения.");
        var reason = await Check(project, issue, input.Target, token); reads.Recheck(project, issue, captured);
        var key = registry.Read(project, state => state.Monitor!.Items.Single(row => row.Issue.Id == issue).Issue.Key);
        var now = DateTimeOffset.UtcNow;
        var row = new JiraMrRecovery(input.RequestId, project, issue, key, captured.Account, captured.Revision, input.Target, digest,
            reason is null ? "Ready" : "WaitingDecision", reason ?? "Условия исходного чтения подтверждены. Можно получить свежий результат; связь не менялась.",
            reason is null ? null : new("MrReadNeedsSetup", reason, "tasks-mr-read:" + project.ToString("N") + ":" + input.RequestId.ToString("N")), now, now);
        registry.Change(project, state =>
        {
            if ((state.MrRecoveries?.Count ?? 0) >= 128) throw new InvalidOperationException("Достигнут предел 128 обращений MR. История не удалялась; нужно отдельное архивирование.");
            return (state with { MrRecoveries = [.. state.MrRecoveries ?? [], row], Receipts = [.. state.Receipts, new(input.RequestId, "mrRecoveryStart", digest, null, null, NativeProjectId: project)] }, true);
        });
        // The worker publishes the already durable request. The UI can show its full content now.
        return View(row);
    }
    internal async Task Tick(CancellationToken token)
    {
        using var slot = admission.TryEnter(token); if (slot is null) return;
        var row = registry.ReadGlobal(state => state.MrRecoveries?.Where(row => row.State == "WaitingDecision" && row.NextAt <= DateTimeOffset.UtcNow).OrderBy(row => row.NextAt).FirstOrDefault());
        if (row is null) return;
        Change(row.ProjectId, row.RequestId, saved => saved with { NextAt = DateTimeOffset.UtcNow.AddSeconds(10) });
        await Enabled(row.ProjectId, token); await Publish(row, token);
    }
    private async Task Publish(JiraMrRecovery row, CancellationToken token)
    {
        if (row.State != "WaitingDecision" || row.Problem is not { } problem) return;
        Change(row.ProjectId, row.RequestId, saved => saved with { NextAt = DateTimeOffset.UtcNow.AddSeconds(10) });
        try
        {
            // Before the first external side effect, reject an obsolete context. After
            // an uncertain publish, reconcile the SAME external address before retiring it.
            string? obsolete = null;
            try { Current(row); }
            catch (Exception error) when (error is InvalidOperationException or KeyNotFoundException)
            { obsolete = "Аккаунт или связь изменились до продолжения. Исходное обращение больше не применяется; начните новый поиск по текущей карточке."; }
            if (obsolete is not null && problem.DecisionId is null && problem.Delivery == "Publishing")
            {
                Change(row.ProjectId, row.RequestId, saved => saved with { State = "Blocked", Message = obsolete, Problem = null }); return;
            }
            Change(row.ProjectId, row.RequestId, saved => saved with { Problem = saved.Problem! with { Delivery = "Submitting" } });
            var request = await inbox.PublishAsync(new(problem.ExternalId, "Поиск worktree по MR: требуется решение",
                $"Проект {row.ProjectId}, задача {row.IssueKey}, этап {row.Target.Stage}.\nMR: {row.Target.Url ?? "чтение ссылок Jira"}\nWorktree: {row.Target.Directory ?? "ещё не выбран"}\n\n{problem.Message}\n\nНастройте подключение/доступ или явно включите совместимый источник в настройках проекта, затем продолжите, отложите либо отмените. Это решение не устанавливает/не включает код, не выдаёт права, не создаёт worktree и не меняет связь.", null, Choices), token);
            if (request.ExternalId != problem.ExternalId || problem.DecisionId is { } pinned && pinned != request.Id) throw new InvalidOperationException("Адрес обращения не подтверждён.");
            Change(row.ProjectId, row.RequestId, saved => saved with { Problem = saved.Problem! with { DecisionId = request.Id, Delivery = request.Status, DeliveryError = null } });
            if (obsolete is not null && request.Reply is null)
            {
                await inbox.CancelAsync(request.Id, token);
                Change(row.ProjectId, row.RequestId, saved => saved with { State = "Blocked", Message = obsolete, Problem = null }); return;
            }
            if (request.Reply is not { OptionId: "retry" or "defer" or "cancel" } reply) return;
            Change(row.ProjectId, row.RequestId, saved => saved with { ReplyObserved = true });
            var state = reply.OptionId == "defer" ? "Deferred" : "Canceled";
            var message = reply.OptionId == "defer" ? "Чтение отложено. Контекст сохранён; автоматически не возобновляется." : "Исходное чтение отменено. Связь и история не изменялись.";
            if (reply.OptionId == "retry")
            {
                await Enabled(row.ProjectId, token);
                try
                {
                    Current(row); var reason = await Check(row.ProjectId, row.IssueId, row.Target, token); Current(row);
                    state = reason is null ? "Ready" : "Blocked";
                    message = reason ?? "Условия исходного чтения перепроверены. Получаем свежий результат без изменения связи.";
                }
                catch (Exception error) when (error is ArgumentException or InvalidOperationException or KeyNotFoundException or JiraReadFailure)
                { state = "Blocked"; message = "Исходные условия изменились или ещё не подтверждены. Проверьте текущий аккаунт/связь и настройки, затем явно повторите чтение. Новый запрос согласия не создан."; }
            }
            await inbox.ResolveAsync(request.Id, reply.OptionId, state == "Blocked" ? "rejected" : "applied", message, token);
            Change(row.ProjectId, row.RequestId, saved => saved with { State = state, Message = message, Problem = null, ReplyIntent = null });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            Change(row.ProjectId, row.RequestId, saved => saved.State != "WaitingDecision" || saved.Problem is null ? saved : saved with
            { Problem = saved.Problem with { Delivery = "Undelivered", DeliveryError = "AInbox не подтвердил доставку/применение. Восстановите HTTP-подключение AInbox и повторите исходное обращение. Локальный ответ не принят." } });
        }
    }
    internal async Task<JiraMrRecoveryView> Command(Guid project, string issue, Guid original, SearchCommand input, CancellationToken token)
    {
        if (input.RequestId == Guid.Empty || input.Action is not ("publish" or "resume")) throw new ArgumentException("Нужны RequestId и действие обращения.");
        await Enabled(project, token); using var slot = admission.Enter(token); registry.DemandRequest(project, input.RequestId);
        var row = Get(project, issue, original);
        var digest = TaskStore.Digest(original + "\n" + JsonSerializer.Serialize(input, TaskJson.Default.SearchCommand));
        if (registry.Read(project, state => TaskStore.Prior(state, input.RequestId, "mrRecoveryCommand", digest)) is not null) return View(row);
        if (input.Action == "publish") await Publish(row, token);
        else
        {
            if (row.State is not ("Deferred" or "Blocked")) throw new InvalidOperationException("Продолжить можно только отложенное или неподтверждённое чтение. Отменённое обращение не возобновляется.");
            Current(row); var reason = await Check(project, issue, row.Target, token); Current(row);
            Change(project, original, saved => saved with { State = reason is null ? "Ready" : "Blocked", Message = reason ?? "Условия исходного чтения перепроверены; связь не менялась." });
        }
        registry.Change(project, state => (state with { Receipts = [.. state.Receipts, new(input.RequestId, "mrRecoveryCommand", digest, null, null, NativeProjectId: project)] }, true));
        return View(Get(project, issue, original));
    }
    internal async Task<JiraMrRecoveryView> Reply(Guid project, string issue, Guid original, SearchReply input, CancellationToken token)
    {
        if (input.RequestId == Guid.Empty || input.DecisionId <= 0 || input.OptionId is not ("retry" or "defer" or "cancel")) throw new ArgumentException("Некорректный адресный ответ MR.");
        await Enabled(project, token); using var slot = admission.Enter(token); registry.DemandRequest(project, input.RequestId);
        var row = Get(project, issue, original);
        var digest = TaskStore.Digest(original + "\n" + JsonSerializer.Serialize(input, TaskJson.Default.SearchReply));
        if (registry.Read(project, state => TaskStore.Prior(state, input.RequestId, "mrRecoveryReply", digest)) is not null) return View(row);
        if (row.State != "WaitingDecision" || row.Problem?.DecisionId != input.DecisionId) throw new InvalidOperationException("Адресное обращение изменилось. Перечитайте его; локальное согласие не принято.");
        if (row.ReplyObserved) throw new InvalidOperationException("AInbox уже подтвердил адресный ответ. Дождитесь применения исходного решения; другое решение не отправлено.");
        if (row.ReplyIntent is { } intent && (intent.RequestId != input.RequestId || intent.Digest != digest)) throw new InvalidOperationException("Есть неподтверждённый ответ. Проверьте исходный RequestId, не заменяя решение.");
        Change(project, original, saved => saved with { ReplyIntent = new(input.RequestId, input.DecisionId, input.OptionId, digest) });
        var response = await inbox.ReplyAsync(input.DecisionId, input.OptionId, token);
        if (response.Id != input.DecisionId || response.Reply?.OptionId != input.OptionId) throw new InvalidOperationException("AInbox не подтвердил адресный ответ. Проверьте исходное обращение.");
        registry.Change(project, state => (state with { Receipts = [.. state.Receipts, new(input.RequestId, "mrRecoveryReply", digest, null, null, NativeProjectId: project)] }, true));
        return View(Get(project, issue, original));
    }
}
