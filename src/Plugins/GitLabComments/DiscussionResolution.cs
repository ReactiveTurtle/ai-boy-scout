using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Inbox;
using ModuleContracts.Plugins;

namespace TodoGraph.GitLabCommentsPlugin;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ResolutionRequest(Guid RequestId, string DiscussionId, string ExpectedVersion, string ExpectedBinding,
    string Directory, string ExpectedWorktreeRevision, string ExpectedConnectionRevision, bool ExpectedResolved, bool Resolved);
public sealed record ResolutionReceipt(Guid RequestId, ResolutionRequest Request, string State, DateTimeOffset CreatedAt,
    string? Error = null, long? InboxId = null, string? Choice = null, string? ActiveConnectionRevision = null, DateTimeOffset? AcknowledgedAt = null,
    Guid? DecisionId = null, string? DeliveryError = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ResolutionControl(string Action, string? ExpectedConnectionRevision = null, string? OptionId = null);

/// <summary>Human-confirmed PUT only. Started/Unknown never dispatch again, even
/// though GitLab's PUT looks idempotent: a reviewer may have reopened it meanwhile.</summary>
public sealed class DiscussionResolution(ReviewStore store, GitLabConnection connection, GitLabReader reader,
    WorktreeConnections worktrees, IPluginProjectSettings settings, IServiceProvider services)
{
    public async Task<ResolutionReceipt> SendAsync(Guid projectId, Guid id, ResolutionRequest request, CancellationToken token)
    {
        if (request.RequestId == Guid.Empty || string.IsNullOrWhiteSpace(request.DiscussionId) || request.DiscussionId.Length > 200 ||
            request.ExpectedVersion?.Length != 64 || request.ExpectedBinding?.Length != 64 || string.IsNullOrWhiteSpace(request.Directory) ||
            string.IsNullOrWhiteSpace(request.ExpectedWorktreeRevision) || string.IsNullOrWhiteSpace(request.ExpectedConnectionRevision) || request.ExpectedResolved == request.Resolved)
            throw new ArgumentException("Нужны адрес, точная редакция обсуждения/MR/подключения и изменение статуса обсуждения.");
        using var lease = store.ResolutionLease(id, request.RequestId);
        if (Find(store.Read(projectId, id), request.RequestId) is { } old)
        {
            if (old.Request != request) throw new InvalidOperationException("RequestId уже связан с другим действием обсуждения.");
            return old.State == "Started" ? await Save(projectId, id, old with { State = "Unknown", Error = "Прежний PUT прерван. Проверьте текущий статус; повтор запрещён." }, token) : old;
        }
        await DemandCurrent(projectId, id, request, token);
        var value = store.Read(projectId, id); DemandSnapshot(value.History.Last(), request);
        var receipt = new ResolutionReceipt(request.RequestId, request, "Preparing", DateTimeOffset.UtcNow);
        await store.ChangeAsync(projectId, id, current =>
        {
            DemandSnapshot(current.History.Last(), request);
            if ((current.Resolutions ?? []).Count >= 1000) throw new InvalidOperationException("Лимит истории действий достигнут. История сохранена.");
            if ((current.Resolutions ?? []).Any(item => item.Request.DiscussionId == request.DiscussionId && item.State is not ("Completed" or "Observed" or "Canceled" or "Rejected")))
                throw new InvalidOperationException("Для обсуждения есть ожидающее или неподтверждённое действие. Продолжите исходное действие.");
            return current with { Resolutions = [.. current.Resolutions ?? [], receipt] };
        }, token);
        return await Dispatch(projectId, id, receipt, token);
    }
    private async Task<ResolutionReceipt> Dispatch(Guid projectId, Guid id, ResolutionReceipt receipt, CancellationToken token)
    {
        var request = receipt.Request; var access = await connection.CaptureAsync(projectId, token);
        var revision = receipt.ActiveConnectionRevision ?? request.ExpectedConnectionRevision;
        if (!access.AllowResolveDiscussions || !access.Authenticated || access.Server is null || access.Revision != revision)
            return await Pause(projectId, id, receipt, "Не хватает отдельного разрешения закрывать/переоткрывать обсуждения, подключения или текущей редакции настройки. Настройте доступ проекта; требуется токен api с правами аккаунта в этом MR.", token);
        ReviewSnapshot snapshot;
        try
        {
            await DemandCurrent(projectId, id, request, token); await connection.DemandRevisionAsync(projectId, revision, token);
            snapshot = await reader.ReadForReplyAsync(projectId, store.Read(projectId, id).Url, access, token);
            await store.ChangeAsync(projectId, id, current => store.Merge(current, snapshot), token);
            DemandSnapshot(snapshot, request);
            _ = await reader.ReplyAccountAsync(access, token);
        }
        catch (Exception error) when (error is not OutOfMemoryException && !token.IsCancellationRequested)
        { return await Pause(projectId, id, receipt, "Изменение не выполнялось. Перечитайте MR и проверьте доступ: " + Safe(error), token); }
        try
        {
            await DemandCurrent(projectId, id, request, token); await connection.DemandRevisionAsync(projectId, revision, token);
            await store.ChangeAsync(projectId, id, current => { DemandSnapshot(current.History.Last(), request); return Replace(current, receipt with { State = "Started", Error = null }); }, token);
            receipt = receipt with { State = "Started", Error = null };
            await DemandCurrent(projectId, id, request, token); await connection.DemandRevisionAsync(projectId, revision, token);
            await reader.ResolveAsync(access, snapshot, request.DiscussionId, request.Resolved, request.RequestId, token);
            return await Save(projectId, id, receipt with { State = "Completed" }, CancellationToken.None);
        }
        catch (ResolutionRejectedException error)
        { return await Pause(projectId, id, receipt with { State = "Rejected" }, error.Message, CancellationToken.None); }
        catch (Exception error) when (error is not OutOfMemoryException)
        { return await Save(projectId, id, receipt with { State = "Unknown", Error = "Исход PUT не подтверждён. Проверьте текущий статус в GitLab; автоматического повтора нет." }, CancellationToken.None); }
    }
    public async Task<ResolutionReceipt> ControlAsync(Guid projectId, Guid id, Guid requestId, ResolutionControl control, CancellationToken token)
    {
        using var lease = store.ResolutionLease(id, requestId);
        var receipt = Find(store.Read(projectId, id), requestId) ?? throw new KeyNotFoundException();
        if (!services.GetRequiredService<IPluginProjectScope>().Allows("gitlab-comments", projectId) || (await settings.DisabledAsync(projectId, token)).Contains("gitlab-comments"))
            throw new InvalidOperationException("Плагин недоступен или отключён для проекта.");
        // Reading the original outcome or canceling local waiting is allowed even
        // after a branch/binding change. Only resuming PUT demands the original
        // current worktree; otherwise stale waiting would become impossible to close.
        if (control.Action == "check")
        {
            if (receipt.State is "Started" or "Unknown" or "Preparing")
            {
                var snapshot = await reader.ReadAsync(projectId, store.Read(projectId, id).Url, token);
                await store.ChangeAsync(projectId, id, current => store.Merge(current, snapshot), token);
                var discussion = snapshot.Discussions.SingleOrDefault(item => item.Id == receipt.Request.DiscussionId);
                return await Save(projectId, id, receipt with { State = discussion?.Resolved == receipt.Request.Resolved ? "Observed" : "Unknown",
                    Error = discussion?.Resolved == receipt.Request.Resolved ? "Требуемый статус наблюдается в GitLab. Это чтение, не повтор PUT и не доказательство авторства изменения." : "Требуемый статус не подтверждён. PUT не повторялся; проверьте GitLab и отмените ожидание, если действие больше не требуется." }, token);
            }
            return receipt.State is "AwaitingDecision" or "AwaitingDelivery" ? await Deliver(projectId, id, receipt, token) : receipt;
        }
        if (control.Action == "choice")
        {
            if (receipt.State != "AwaitingDecision" || receipt.InboxId is null || control.OptionId is not ("configure" or "defer" or "cancel")) throw new InvalidOperationException("Адресное решение пока недоступно; восстановите доставку исходного запроса.");
            var inbox = services.GetService<IInboxChoiceRequests>() ?? throw new InvalidOperationException("AInbox недоступен; решение не отправлено.");
            var answered = await inbox.ReplyAsync(receipt.InboxId.Value, control.OptionId, token);
            DemandAddress(receipt, projectId, id, answered);
            if (answered.Reply?.OptionId != control.OptionId) throw new IOException("AInbox не подтвердил выбранный вариант.");
            return await ApplyChoice(projectId, id, receipt, answered, token);
        }
        if (control.Action == "resume")
        {
            await DemandCurrent(projectId, id, receipt.Request, token);
            if (receipt.State is not ("ReadyToRetry" or "Deferred")) throw new InvalidOperationException("Продолжить можно только согласованное или отложенное действие. Неподтверждённый PUT не повторяется.");
            if (string.IsNullOrWhiteSpace(control.ExpectedConnectionRevision)) throw new ArgumentException("Перечитайте настройку подключения перед подтверждением продолжения.");
            await connection.DemandRevisionAsync(projectId, control.ExpectedConnectionRevision, token);
            receipt = await Save(projectId, id, receipt with { State = "Preparing", ActiveConnectionRevision = control.ExpectedConnectionRevision, Error = null }, token);
            return await Dispatch(projectId, id, receipt, token);
        }
        if (control.Action == "cancel")
        {
            if (receipt.State is "Completed" or "Observed" or "Canceled") return receipt;
            if (receipt.Choice is null && receipt.InboxId is { } inboxId && services.GetService<IInboxChoiceRequests>() is { } inbox) await inbox.CancelAsync(inboxId, token);
            return await Save(projectId, id, receipt with { State = "Canceled", AcknowledgedAt = DateTimeOffset.UtcNow, Error = "Дальнейшие действия отменены человеком. Уже выполненный PUT не отменяется и не повторяется." }, token);
        }
        throw new ArgumentException("Неизвестное управление обсуждением.");
    }
    private async Task<ResolutionReceipt> Pause(Guid projectId, Guid id, ResolutionReceipt receipt, string message, CancellationToken token)
    {
        // A rejected attempt was definitively not accepted. Start a new addressed
        // decision cycle only on explicit retry, never from polling.
        receipt = await Save(projectId, id, receipt with { State = "AwaitingDelivery", Error = message, Choice = null, InboxId = null, DecisionId = Guid.NewGuid(), DeliveryError = null }, token);
        return await Deliver(projectId, id, receipt, token);
    }
    private static string Address(Guid projectId, Guid id, ResolutionReceipt receipt) => $"gitlab-resolution:{projectId:N}:{id:N}:{receipt.RequestId:N}:{receipt.DecisionId:N}";
    private static void DemandAddress(ResolutionReceipt receipt, Guid projectId, Guid id, InboxChoiceRequest reply)
    {
        if (reply.ExternalId != Address(projectId, id, receipt) || receipt.InboxId is { } known && reply.Id != known) throw new IOException("AInbox вернул другой адрес решения.");
    }
    private async Task<ResolutionReceipt> Deliver(Guid projectId, Guid id, ResolutionReceipt receipt, CancellationToken token)
    {
        try
        {
            var inbox = services.GetService<IInboxChoiceRequests>() ?? throw new IOException("AInbox не подключён.");
            var request = receipt.Request;
            var published = await inbox.PublishAsync(new(Address(projectId, id, receipt), "TodoGraph · Действие GitLab требует решения",
                $"Проект {projectId}; MR {store.Read(projectId, id).Url}; обсуждение {request.DiscussionId}; worktree {request.Directory}.\n" +
                $"Операция: {(request.Resolved ? "закрыть" : "переоткрыть")} только это обсуждение.\n{receipt.Error}\n" +
                "Настройте подключение/отдельное разрешение в GitLab review. Scope api широк, запрашивается только для необходимого ручного действия. Согласие не меняет токен, не обходит права GitLab и не выполняет PUT. После настройки подтвердите продолжение в карточке; MR/обсуждение будут проверены заново.", null,
                [new("configure", "Настроить и продолжить", "Открыть настройку проекта, затем отдельно подтвердить исходное действие."), new("defer", "Отложить", "Сохранить намерение без действий и повторных обращений."), new("cancel", "Отменить", "Не выполнять дальнейшие действия.")]), token);
            DemandAddress(receipt, projectId, id, published);
            receipt = await Save(projectId, id, receipt with { State = "AwaitingDecision", InboxId = published.Id, DeliveryError = null }, token);
            return await ApplyChoice(projectId, id, receipt, published, token);
        }
        catch (Exception error) when (error is not OutOfMemoryException && !token.IsCancellationRequested)
        { return await Save(projectId, id, receipt with { State = "AwaitingDelivery", DeliveryError = "AInbox: доставка или сверка решения не подтверждена. Исходный адрес сохранён; восстановите подключение и проверьте доставку." }, token); }
    }
    private async Task<ResolutionReceipt> ApplyChoice(Guid projectId, Guid id, ResolutionReceipt receipt, InboxChoiceRequest reply, CancellationToken token)
    {
        if (reply.Status == "cancelled") return await Save(projectId, id, receipt with { State = "Canceled" }, token);
        if (reply.Status is not ("answered" or "applied") || reply.Reply is null) return receipt;
        var choice = reply.Reply.OptionId;
        if (choice is not ("configure" or "defer" or "cancel")) throw new IOException("Неизвестный адресный выбор.");
        await services.GetRequiredService<IInboxChoiceRequests>().ResolveAsync(reply.Id, choice, "applied", "Решение сохранено. GitLab не менялся; продолжение требует актуальных предусловий и отдельного подтверждения.", token);
        return await Save(projectId, id, receipt with { Choice = choice, State = choice == "configure" ? "ReadyToRetry" : choice == "defer" ? "Deferred" : "Canceled" }, token);
    }
    private async Task DemandCurrent(Guid projectId, Guid id, ResolutionRequest request, CancellationToken token)
    {
        if (!services.GetRequiredService<IPluginProjectScope>().Allows("gitlab-comments", projectId)) throw new InvalidOperationException("Плагин недоступен для этого проекта.");
        await worktrees.DemandCurrentAsync(projectId, id, request.Directory, request.ExpectedWorktreeRevision, token);
        if ((await settings.DisabledAsync(projectId, token)).Contains("gitlab-comments")) throw new InvalidOperationException("Плагин отключён; действие не выполняется.");
    }
    private static void DemandSnapshot(ReviewSnapshot snapshot, ResolutionRequest request)
    {
        var discussion = snapshot.Discussions.SingleOrDefault(item => item.Id == request.DiscussionId);
        if (ReviewIdentity.Binding(snapshot) != request.ExpectedBinding || discussion?.Version != request.ExpectedVersion || discussion.Resolved is null || discussion.Resolved != request.ExpectedResolved)
            throw new InvalidOperationException("Редакция MR, текст или статус обсуждения изменились; устаревшее действие не выполняется. Отмените его и перечитайте обсуждение.");
    }
    private static string Safe(Exception error) => error is InvalidOperationException ? error.Message : "GitLab недоступен или доступ/полнота данных не подтверждены.";
    private static ResolutionReceipt? Find(Subscription value, Guid requestId) => (value.Resolutions ?? []).SingleOrDefault(item => item.RequestId == requestId);
    private static Subscription Replace(Subscription current, ResolutionReceipt receipt) => current with { Resolutions = (current.Resolutions ?? []).Select(item => item.RequestId == receipt.RequestId ? receipt : item).ToArray() };
    private async Task<ResolutionReceipt> Save(Guid projectId, Guid id, ResolutionReceipt receipt, CancellationToken token) => Find(await store.ChangeAsync(projectId, id, current => Replace(current, receipt), token), receipt.RequestId)!;
}

public sealed class ResolutionDecisionWorker(ReviewStore store, IServiceScopeFactory scopes) : Microsoft.Extensions.Hosting.BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var settings = scope.ServiceProvider.GetRequiredService<IPluginProjectSettings>();
                var workflow = scope.ServiceProvider.GetRequiredService<DiscussionResolution>();
                foreach (var value in store.All())
                {
                    if (!scope.ServiceProvider.GetRequiredService<IPluginProjectScope>().Allows("gitlab-comments", value.ProjectId) || (await settings.DisabledAsync(value.ProjectId, stoppingToken)).Contains("gitlab-comments")) continue;
                    foreach (var receipt in (value.Resolutions ?? []).Where(r => r.State is "AwaitingDelivery" or "AwaitingDecision").Take(10))
                    {
                        try { await workflow.ControlAsync(value.ProjectId, value.Id, receipt.RequestId, new("check"), stoppingToken); }
                        catch (Exception error) when (error is not OutOfMemoryException && !stoppingToken.IsCancellationRequested) { /* Durable state remains visible; no PUT here. */ }
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) when (error is not OutOfMemoryException) { /* Retry addressed reads, never mutations. */ }
            try { await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken); }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
        }
    }
}
