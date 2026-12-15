using System.ComponentModel;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Inbox;
using ModuleContracts.Plugins;
using TodoGraph.PluginSupport;

namespace TodoGraph.GitWorktreesPlugin;

public sealed record ProcessStopIntent(Guid Id, int Pid, DateTimeOffset StartedAt, string Name, string Executable,
    string Stage, string State, Guid DecisionId, string Reason, long? InboxId = null, string? DeliveryError = null,
    DateTimeOffset? ExecutedAt = null, bool CancellationPending = false, IReadOnlyList<ProcessStopStep>? History = null, long Revision = 0);
public sealed record ProcessStopStep(string Stage, string State, Guid DecisionId, long? InboxId, DateTimeOffset? ExecutedAt);
public sealed record ProcessStopView(Guid Id, int Pid, DateTimeOffset StartedAt, string Name, string Executable, string Stage, string State,
    Guid DecisionId, string Reason, long? InboxId, string? DeliveryError, bool CancellationPending);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RequestProcessStop(Guid RequestId, int Pid, DateTimeOffset StartedAt);

public sealed class ProcessStops(RemovalQueueStore store, DirectoryUsers users, IServiceProvider services)
{
    internal static ProcessStopView View(ProcessStopIntent stop) => new(stop.Id, stop.Pid, stop.StartedAt, stop.Name, stop.Executable, stop.Stage,
        stop.State, stop.DecisionId, stop.Reason, stop.InboxId, stop.DeliveryError, stop.CancellationPending);
    internal static bool Pending(ProcessStopIntent stop) => stop.CancellationPending || stop.State is "AwaitingDelivery" or "AwaitingDecision" or "Executing" or "CloseRequested" or "StopRequested";
    internal static bool Executing(QueuedRemoval job) => job.ProcessStops?.Any(stop => stop.State == "Executing") == true;
    private QueuedRemoval Job(Guid projectId, Guid id) => store.Read().SingleOrDefault(job => job.ProjectId == projectId && job.Request.RequestId == id) ?? throw new KeyNotFoundException();
    private ProcessStopIntent Current(Guid projectId, Guid id, Guid stopId) => Job(projectId, id).ProcessStops?.SingleOrDefault(stop => stop.Id == stopId) ?? throw new KeyNotFoundException();
    private async Task<bool> Enabled(Guid projectId, CancellationToken token)
    {
        if (!services.GetRequiredService<IPluginProjectScope>().Allows("git-worktrees", projectId)) return false;
        try { return !(await services.GetRequiredService<IPluginProjectSettings>().DisabledAsync(projectId, token)).Contains("git-worktrees"); }
        catch (KeyNotFoundException) { return false; }
    }
    private Task<bool> Update(QueuedRemoval job, ProcessStopIntent expected, Func<ProcessStopIntent, ProcessStopIntent> change, CancellationToken token) => store.Change(jobs =>
    {
        var index = jobs.FindIndex(value => value.ProjectId == job.ProjectId && value.Request.RequestId == job.Request.RequestId);
        if (index < 0 || jobs[index].ProcessStops?.SingleOrDefault(stop => stop.Id == expected.Id)?.Revision != expected.Revision) return false;
        jobs[index] = jobs[index] with { ProcessStops = jobs[index].ProcessStops!.Select(stop =>
        {
            if (stop.Id != expected.Id) return stop;
            var updated = change(stop);
            return updated == stop ? stop : updated with { Revision = checked(stop.Revision + 1) };
        }).ToArray() }; return true;
    }, token);
    private async Task<WindowsProcessTarget> Target(QueuedRemoval job, int pid, DateTimeOffset startedAt, bool terminate, CancellationToken token)
    {
        if (!await Enabled(job.ProjectId, token)) throw new InvalidOperationException("Плагин выключен или недоступен для проекта. Остановка не выполняется.");
        var current = await users.Read(job.ProjectId, job.Request.RequestId, token);
        if (current.State is not ("Ready" or "Partial")) throw new IOException(current.Message);
        var owner = current.Processes.SingleOrDefault(owner => owner.Pid == pid && owner.StartedAt == startedAt);
        if (owner is null || owner.DiagnosticProcess) throw new InvalidOperationException("Этот экземпляр процесса больше не подтверждён как внешний владелец папки. Обновите диагностику.");
        return new(pid, startedAt, terminate);
    }
    public async Task<ProcessStopIntent> Request(Guid projectId, Guid id, RequestProcessStop request, CancellationToken token)
    {
        if (request.RequestId == Guid.Empty || request.Pid <= 4 || request.StartedAt == default) throw new ArgumentException("Нужны RequestId и точный PID/время запуска из диагностики.");
        var job = Job(projectId, id);
        if (job.ProcessStops?.SingleOrDefault(stop => stop.Id == request.RequestId) is { } replay)
            return replay.Pid == request.Pid && replay.StartedAt == request.StartedAt ? replay : throw new InvalidOperationException("RequestId использован с другими аргументами.");
        WindowsProcessTarget selected;
        try { selected = await Target(job, request.Pid, request.StartedAt, false, token); }
        catch (Exception error) when (error is Win32Exception or UnauthorizedAccessException or NotSupportedException)
        { throw new InvalidOperationException("Остановка этого процесса недоступна: " + error.Message + " Права не повышаются. Закройте программу вручную или восстановите доступ и обновите диагностику."); }
        using var target = selected;
        var intent = new ProcessStopIntent(request.RequestId, target.Pid, target.StartedAt, Path.GetFileNameWithoutExtension(target.Executable), target.Executable,
            "close", "AwaitingDelivery", Guid.NewGuid(), "Запросить штатное закрытие только этого экземпляра процесса. Если он не закроется, принудительная остановка потребует отдельного решения.");
        await store.Change(jobs =>
        {
            var index = jobs.FindIndex(value => value.ProjectId == projectId && value.Request.RequestId == id);
            if (index < 0 || jobs[index].Identity != job.Identity || jobs[index].State is not ("AwaitingDelivery" or "AwaitingDecision" or "Deferred") ||
                jobs[index].Archive is not { DeletionStarted: true } || jobs[index].Archive!.DecisionKind != "partial" && jobs[index].State != "Deferred")
                throw new InvalidOperationException("Операция удаления изменилась. Обновите очередь.");
            var stops = jobs[index].ProcessStops ?? [];
            if (stops.SingleOrDefault(stop => stop.Id == intent.Id) is { } previous)
            { if (previous.Pid != intent.Pid || previous.StartedAt != intent.StartedAt) throw new InvalidOperationException("RequestId использован с другими аргументами."); return false; }
            if (stops.Count >= 20) throw new InvalidOperationException("Сохранено20 запросов остановки. История сохранена; новые запросы не создаются.");
            if (stops.Any(stop => stop.Pid == intent.Pid && stop.StartedAt == intent.StartedAt && (Pending(stop) || stop.State == "Deferred"))) throw new InvalidOperationException("Для этого экземпляра уже есть запрос. Ответьте на него или явно возобновите отложенный.");
            jobs[index] = jobs[index] with { ProcessStops = [.. stops, intent] }; return true;
        }, token);
        return Current(projectId, id, intent.Id);
    }
    private static string Address(QueuedRemoval job, ProcessStopIntent stop) => $"worktree-process-stop:{job.ProjectId:N}:{job.Request.RequestId:N}:{stop.Id:N}:{stop.DecisionId:N}";
    private static IReadOnlyList<InboxChoiceOption> Options(ProcessStopIntent stop) => [
        new(stop.Stage.StartsWith("repair-", StringComparison.Ordinal) ? "retry" : "allow", stop.Stage.StartsWith("repair-", StringComparison.Ordinal) ? "Повторить проверку" : stop.Stage == "force" ? "Принудительно остановить" : "Разрешить штатное закрытие", "Только указанный PID и время запуска; актуальность и права будут перепроверены. Дерево процессов не завершается."),
        new("deny", "Оставить работать", "Не закрывать процесс и не повторять запрос автоматически."),
        new("defer", "Отложить", "Сохранить контекст без остановки и без повторного запроса до явного возобновления."),
        new("cancel", "Отменить остановку", "Не выполнять следующие действия. Уже отправленный запрос закрытия отозвать нельзя.")];
    private static PublishChoiceRequest Draft(QueuedRemoval job, ProcessStopIntent stop) => new(Address(job, stop), "TodoGraph · Остановка процесса worktree",
        $"Проект: {job.ProjectId}\nКопия: {job.Request.Directory}\nПроцесс: {stop.Name}\nPID: {stop.Pid}\nЗапущен: {stop.StartedAt:O}\nПрограмма: {stop.Executable}\n\n{stop.Reason}\n\n" +
        "Закрывается ВЕСЬ процесс: он может обслуживать другие worktree, проекты и AI-сессии. Несохранённые данные могут быть потеряны; при принудительной остановке программа не сможет запросить сохранение. Дочерние процессы не завершаются автоматически. Разрешение не относится к другому экземпляру после повторного использования PID. Права не повышаются. Удаление worktree само не продолжится. Ответить можно на месте удаления или в AInbox.", null, Options(stop));
    private Task Next(QueuedRemoval job, ProcessStopIntent stop, string stage, string reason, CancellationToken token) => Update(job, stop,
        current => current with { Stage = stage, State = "AwaitingDelivery", DecisionId = Guid.NewGuid(), InboxId = null, DeliveryError = null, Reason = reason,
            History = [.. current.History ?? [], new(current.Stage, current.State, current.DecisionId, current.InboxId, current.ExecutedAt)] }, token);
    public async Task Reply(Guid projectId, Guid id, Guid stopId, RemovalDecision request, CancellationToken token)
    {
        var job = Job(projectId, id); var stop = Current(projectId, id, stopId);
        if (request.RequestId == Guid.Empty || stop.DecisionId != request.DecisionId || stop.State != "AwaitingDecision" || stop.InboxId is null || !Options(stop).Any(option => option.Id == request.OptionId)) throw new InvalidOperationException("Решение изменилось или не доставлено. Обновите очередь.");
        var inbox = services.GetService<IInboxChoiceRequests>() ?? throw new IOException("AInbox не подключён. Ответ не отправлен; восстановите подключение или отмените запрос.");
        var response = await inbox.ReplyAsync(stop.InboxId.Value, request.OptionId, token);
        if (response.Id != stop.InboxId || response.ExternalId != Address(job, stop) || response.Reply?.OptionId != request.OptionId) throw new IOException("Адресный ответ не подтверждён. Проверьте исходный запрос, не создавая новый.");
    }
    public async Task Cancel(Guid projectId, Guid id, Guid stopId, CancellationToken token)
    {
        var job = Job(projectId, id); var stop = Current(projectId, id, stopId);
        if (stop.State == "Executing") throw new InvalidOperationException("Действие уже началось; отмена не может обещать, что процесс не будет закрыт. Проверьте результат.");
        if (stop.State is "Stopped" or "Declined" or "Canceled") return;
        if (!await Update(job, stop, value => value with { State = "Canceled", CancellationPending = value.State is "AwaitingDelivery" or "AwaitingDecision" || value.CancellationPending }, token))
            throw new InvalidOperationException("Состояние запроса изменилось. Отмена не подтверждена; обновите очередь и проверьте исходную остановку.");
    }
    public async Task Resume(Guid projectId, Guid id, Guid stopId, CancellationToken token)
    {
        var job = Job(projectId, id); var stop = Current(projectId, id, stopId);
        if (stop.State != "Deferred") throw new InvalidOperationException("Возобновить можно только отложенный запрос.");
        using var target = await Target(job, stop.Pid, stop.StartedAt, false, token);
        await Next(job, stop, stop.Stage, stop.Reason, token);
    }
    // Called only by the existing serialized worker. Interrupted Executing is
    // observed, never replayed. No untracked background work or process handles.
    public async Task Sweep(CancellationToken token)
    {
        foreach (var saved in store.Read().Where(job => job.ProcessStops?.Any(Pending) == true))
        {
            if (!await Enabled(saved.ProjectId, token)) continue;
            foreach (var original in saved.ProcessStops!.Where(Pending))
            {
                var job = Job(saved.ProjectId, saved.Request.RequestId); var stop = Current(job.ProjectId, job.Request.RequestId, original.Id);
                try
                {
                    if (stop.State == "Executing") { await Update(job, stop, value => value with { State = "Unknown", Reason = "Прерывание после сохранённого намерения остановить. Команда не повторялась; проверьте процесс и исходный запрос. Для новой попытки нужно отдельное решение." }, token); continue; }
                    if (job.State is not ("AwaitingDelivery" or "AwaitingDecision" or "Deferred") && !stop.CancellationPending)
                    { await Update(job, stop, value => value with { State = "Canceled", CancellationPending = value.State is "AwaitingDelivery" or "AwaitingDecision" }, token); continue; }
                    if (stop.State is "CloseRequested" or "StopRequested")
                    {
                        if (!WindowsProcessTarget.IsAlive(stop.Pid, stop.StartedAt)) { await Update(job, stop, value => value with { State = "Stopped", Reason = "Выбранный экземпляр процесса завершён. Удаление не продолжалось; обновите диагностику папки." }, token); continue; }
                        if (stop.ExecutedAt is { } time && DateTimeOffset.UtcNow - time < TimeSpan.FromSeconds(15)) continue;
                        if (stop.State == "CloseRequested") await Next(job, stop, "force", "После штатного запроса процесс не завершился за15 секунд. Принудительная остановка может потерять несохранённые данные. Требуется отдельное согласие.", token);
                        else await Update(job, stop, value => value with { State = "Unknown", Reason = "После запроса принудительной остановки завершение не подтверждено. Команда не повторяется; проверьте выбранный экземпляр процесса." }, token);
                        continue;
                    }
                    var inbox = services.GetService<IInboxChoiceRequests>() ?? throw new IOException("AInbox не подключён. Восстановите подключение либо отмените запрос; процесс не останавливается.");
                    var response = await inbox.PublishAsync(Draft(job, stop), token);
                    if (response.ExternalId != Address(job, stop) || stop.InboxId is { } known && known != response.Id) throw new IOException("AInbox вернул другое адресное обращение.");
                    if (stop.CancellationPending)
                    {
                        if (response.Status is "pending" or "answered") await inbox.CancelAsync(response.Id, token);
                        await Update(job, stop, value => value with { CancellationPending = false, InboxId = response.Id, DeliveryError = null }, token); continue;
                    }
                    await Update(job, stop, value => value with { State = "AwaitingDecision", InboxId = response.Id, DeliveryError = null }, token);
                    stop = Current(job.ProjectId, job.Request.RequestId, stop.Id);
                    if (stop.State != "AwaitingDecision") continue;
                    if (response.Status == "cancelled") { await Update(job, stop, value => value with { State = "Canceled" }, token); continue; }
                    if (response.Status is not ("answered" or "applied") || response.Reply?.OptionId is not { } choice) continue;
                    if (!Options(stop).Any(option => option.Id == choice)) throw new IOException("Ответ не относится к этому запросу остановки.");
                    await inbox.ResolveAsync(response.Id, choice, "applied", "Адресный выбор сохранён. Это не подтверждение остановки; перед действием перепроверяются процесс и папка.", token);
                    if (choice is "deny" or "defer" or "cancel")
                    { await Update(job, stop, value => value with { State = choice == "defer" ? "Deferred" : choice == "deny" ? "Declined" : "Canceled", Reason = choice == "defer" ? "Остановка отложена до явного возобновления." : "Пользователь отказался от дальнейшей остановки. Ранее отправленный WM_CLOSE не отзывается." }, token); continue; }
                    if (choice == "retry") { await Next(job, stop, stop.Stage["repair-".Length..], "Проверка возобновлена. Для самой остановки требуется новое адресное согласие.", token); continue; }
                    await Execute(job, stop, token); return; // At most one OS action per tick.
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception error) when (error is IOException or Win32Exception or InvalidOperationException or HttpRequestException or UnauthorizedAccessException or NotSupportedException or ArgumentException or KeyNotFoundException || error is OperationCanceledException && !token.IsCancellationRequested)
                {
                    stop = Current(job.ProjectId, job.Request.RequestId, original.Id);
                    if (stop.State == "Executing") await Update(job, stop, value => value with { State = "Unknown", Reason = "Исход остановки неизвестен; автоматического повтора нет: " + error.Message }, CancellationToken.None);
                    else await Update(job, stop, value => value with { State = value.State is "AwaitingDelivery" or "AwaitingDecision" ? "AwaitingDelivery" : value.State, DeliveryError = "Сверка/выполнение не подтверждены: " + error.Message }, token);
                }
            }
        }
    }
    private async Task Execute(QueuedRemoval job, ProcessStopIntent stop, CancellationToken token)
    {
        WindowsProcessTarget target;
        try
        {
            if (!WindowsProcessTarget.IsAlive(stop.Pid, stop.StartedAt))
            { await Update(job, stop, value => value with { State = "Stopped", Reason = "Выбранный экземпляр уже завершился до команды. Другой процесс с тем же PID не трогался. Удаление не продолжалось." }, token); return; }
            target = await Target(job, stop.Pid, stop.StartedAt, stop.Stage == "force", token);
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or Win32Exception or UnauthorizedAccessException or NotSupportedException)
        { await Next(job, stop, "repair-" + stop.Stage, "Остановка не выполнялась: " + error.Message + " Закройте программу вручную или восстановите доступ и повторите проверку. Права автоматически не повышаются.", token); return; }
        using (target)
        {
            if (!PluginGit.Same(target.Executable, stop.Executable)) throw new InvalidOperationException("Путь программы изменился. Прежнее согласие не применяется.");
            // Atomic admission against cancellation/another decision. No cancellation
            // can claim to undo the following synchronous OS call after this claim.
            var armed = await store.Change(jobs =>
            {
                var index = jobs.FindIndex(value => value.ProjectId == job.ProjectId && value.Request.RequestId == job.Request.RequestId);
                if (index < 0 || jobs[index].State is not ("AwaitingDelivery" or "AwaitingDecision" or "Deferred") || jobs[index].ProcessStops?.SingleOrDefault(value => value.Id == stop.Id)?.Revision != stop.Revision) return false;
                jobs[index] = jobs[index] with { ProcessStops = jobs[index].ProcessStops!.Select(value => value.Id == stop.Id ? value with { State = "Executing", ExecutedAt = DateTimeOffset.UtcNow, Revision = checked(value.Revision + 1) } : value).ToArray() }; return true;
            }, token);
            if (!armed) return;
            stop = Current(job.ProjectId, job.Request.RequestId, stop.Id);
            if (!await Enabled(job.ProjectId, token)) throw new InvalidOperationException("Проект/плагин стали недоступны перед остановкой.");
            using var finalTarget = await Target(job, stop.Pid, stop.StartedAt, stop.Stage == "force", token);
            token.ThrowIfCancellationRequested();
            if (stop.Stage == "force") { finalTarget.Terminate(); await Update(job, stop, value => value with { State = "StopRequested", Reason = "Запрос остановки отправлен только этому экземпляру. Проверяем его завершение; удаление не продолжается." }, CancellationToken.None); }
            else if (finalTarget.Close()) await Update(job, stop, value => value with { State = "CloseRequested", Reason = "Штатный запрос закрытия отправлен. Сохраните данные в окне программы, если она спрашивает. Дальнейшая принудительная остановка требует отдельного решения." }, CancellationToken.None);
            else await Next(job, stop, "force", "У процесса нет доступного главного окна: штатное закрытие не поддержано. Для принудительной остановки требуется отдельное согласие; несохранённые данные могут быть потеряны.", CancellationToken.None);
        }
    }
}
