using Microsoft.Extensions.DependencyInjection;
using ModuleContracts.Inbox;

namespace TodoGraph.GitLabCommentsPlugin;

/// <summary>AInbox owns requests/delivery/replies. The plugin owns only its paused operation.</summary>
public sealed class ReviewResearchDecisions(ReviewStore store, IServiceProvider services)
{
    public async Task ReconcileAsync(Guid projectId, Guid subscriptionId, Guid requestId, CancellationToken token)
    {
        // Same job lease as the runner. Called from inside that lease on first failure,
        // and serialized by the worker on later passes; store CAS preserves newer states.
        var subscription = store.Read(projectId, subscriptionId); var job = ReviewService.Find(subscription, requestId);
        if (job.Status != "Unknown" || job.ResearchWait is not { State: "PendingDelivery" or "Waiting" } wait) return;
        try { await services.GetRequiredService<ReviewService>().DemandEnabled(projectId, token); }
        catch (ReviewGuardException) { return; }
        var inbox = services.GetService<IInboxChoiceRequests>();
        var externalId = "gitlab-review-research:" + projectId.ToString("N") + ":" + subscriptionId.ToString("N") + ":" + requestId.ToString("N");
        try
        {
            if (inbox is null) throw new InvalidOperationException("Канал AInbox не подключён.");
            InboxChoiceRequest? request;
            if (wait.RequestId is null)
                request = await inbox.PublishAsync(new(externalId, "Восстановить исследование замечания GitLab",
                    $"Проект {projectId}; MR {subscription.Url}; обсуждение {job.Request.DiscussionId}; worktree {job.Directory}.\n{wait.Reason}\nНужно восстановить поддержку client-MCP/доступность службы. Разрешение не добавляет отсутствующую возможность. Продолжение использует только прежний ChatId/RequestId и ограниченные read-only инструменты; код, GitLab, commit/push не меняются.",
                    null, [new("retry", "Восстановлено — продолжить", "Повторно проверить предусловия и исходную сессию без дублирования input."), new("defer", "Отложить", "Сохранить контекст без автоматического продолжения."), new("cancel", "Отменить продолжение", "Не подключать инструменты снова; уже выполненная read-only работа не откатывается.")]), token);
            else
                request = (await inbox.ListAsync(null, token)).SingleOrDefault(item => item.Id == wait.RequestId);
            if (request is null || request.ExternalId != externalId || wait.RequestId is { } expectedId && request.Id != expectedId) throw new InvalidOperationException("AInbox не подтвердил адрес исходного обращения.");
            var option = request.Reply?.OptionId;
            if (option is null)
            {
                await Update(wait with { State = "Waiting", RequestId = request.Id, DeliveryError = null }); return;
            }
            if (option is not ("retry" or "defer" or "cancel")) throw new InvalidOperationException("Ответ AInbox не относится к вариантам этого обращения.");
            // A reply never expands access. CheckAsync/runner will repeat project,
            // binding, model, instructions, permissions and input-admission checks.
            var state = option == "retry" ? "Resuming" : option == "defer" ? "Deferred" : "Cancelled";
            await inbox.ResolveAsync(request.Id, option, "applied", "Решение применено только к продолжению исходного read-only исследования: " + state, token);
            await store.ChangeAsync(projectId, subscriptionId, current =>
            {
                var saved = ReviewService.Find(current, requestId);
                if (saved.Status != "Unknown" || saved.ResearchWait != wait) return current;
                return ReviewService.Replace(current, saved with { ResearchWait = wait with { State = state, RequestId = request.Id, DeliveryError = null },
                    Status = option == "retry" ? "Queued" : "Unknown", Error = option == "retry" ? null : saved.Error });
            }, token);
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or HttpRequestException || error is OperationCanceledException && !token.IsCancellationRequested)
        {
            await Update(wait with { State = "PendingDelivery", DeliveryError = "Обращение не доставлено/ответ не подтверждён. Восстановите AInbox и проверьте исходную сессию; ожидание ответа не объявлено." });
        }
        async Task Update(ReviewResearchWait next) => _ = await store.ChangeAsync(projectId, subscriptionId, current =>
        {
            var saved = ReviewService.Find(current, requestId);
            return saved.Status == "Unknown" && saved.ResearchWait == wait ? ReviewService.Replace(current, saved with { ResearchWait = next }) : current;
        }, token);
    }
}
