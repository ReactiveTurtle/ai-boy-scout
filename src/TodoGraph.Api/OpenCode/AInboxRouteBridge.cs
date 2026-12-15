using ModuleContracts.Inbox;
using TodoGraph.Application.Processes;
using TodoGraph.Domain.Processes;

namespace TodoGraph.Api.OpenCode;

/// <summary>Only the addressed AInbox choice advances a completed manual Stage; never sends native chat messages.</summary>
public sealed class AInboxRouteBridge(IInboxChoiceRequests inbox, IProcessRunRepository runs,
    ProcessRunHandler handler, ProcessRunCancellation changes, IServiceProvider services)
{
    public async Task<ProcessRunDto?> SubmitAsync(Guid projectId, Guid taskId, Guid runId, Guid executionId, Guid interactionId,
        string transitionId, string? actionId, IReadOnlyDictionary<string, string> values, IReadOnlyList<Guid> artifactIds, CancellationToken token) =>
        await changes.ChangeAsync(taskId, async () =>
        {
            var dto = await handler.GetAsync(projectId, taskId, token);
            if (dto is null) return null;
            if (!(await runs.ListInboxEntriesAsync(token)).Any(entry => entry.ProjectId == projectId && entry.ProjectTaskId == taskId && entry.ProcessRunId == runId && entry.Status == "WaitingForUser"))
                throw new InvalidOperationException("Задача больше не ожидает выбора или находится в архиве.");
            var run = (await runs.GetForProjectTaskAsync(taskId, token))!;
            if (run.Id != runId || run.CurrentStageExecutionId != executionId || run.PendingInteractionId != interactionId || !run.IsWaitingForRoute)
                throw new InvalidOperationException("Ожидание выбора изменилось. Обновите задачу.");
            var draft = Draft(projectId, taskId, run);
            var request = await inbox.PublishAsync(draft, token);
            if (request.ExternalId != draft.ExternalId) throw new IOException("AInbox вернул другое адресное обращение.");
            if (request.Status is not ("pending" or "answered")) throw new InvalidOperationException("Исходное обращение уже закрыто.");
            run.AuthorizeManualRoute(executionId, interactionId, request.Id, transitionId, actionId, values, artifactIds);
            await runs.SaveAsync(taskId, run, token); // Persist trusted intent BEFORE the external reply; retry survives loss of either response.
            var answered = await inbox.ReplyAsync(request.Id, transitionId, token);
            if (answered.Id != request.Id || answered.ExternalId != draft.ExternalId || answered.Reply?.OptionId != transitionId || answered.Status != "answered")
                throw new InvalidOperationException("AInbox не подтвердил точный выбор.");
            if (!await ApplyAsync(projectId, taskId, run, request.Id, transitionId, token))
                throw new InvalidOperationException("Переход удерживается скриптами после этапа. Работа и выбор сохранены; проверьте диагностику скриптов задачи.");
            await runs.SaveAsync(taskId, run, token);
            await inbox.ResolveAsync(request.Id, transitionId, "applied", null, token);
            return await handler.GetAsync(projectId, taskId, token);
        }, token);

    public async Task SynchronizeAsync(CancellationToken token)
    {
        foreach (var request in await inbox.ListAsync("answered", token))
        {
            if (!RouteChoiceAddress.TryParse(request.ExternalId, out var address) || request.Reply is null) continue;
            var outcome = await changes.ChangeAsync(address.TaskId, async () =>
            {
                var dto = await handler.GetAsync(address.ProjectId, address.TaskId, token);
                if (dto is null || dto.Id != address.RunId) return "rejected";
                var run = (await runs.GetForProjectTaskAsync(address.TaskId, token))!;
                if (run.HasAppliedManualRoute(request.Id, request.Reply.OptionId)) return "applied";
                if (!address.Matches(run)) return "rejected";
                if (!(await runs.ListInboxEntriesAsync(token)).Any(entry => entry.ProjectId == address.ProjectId && entry.ProjectTaskId == address.TaskId && entry.ProcessRunId == address.RunId && entry.Status == "WaitingForUser")) return "rejected";
                try
                {
                    if (!await ApplyAsync(address.ProjectId, address.TaskId, run, request.Id, request.Reply.OptionId, token)) return "pending";
                }
                catch (Exception error) when (error is ArgumentException or InvalidOperationException)
                {
                    var fresh = (await runs.GetForProjectTaskAsync(address.TaskId, token))!;
                    if (address.Matches(fresh))
                    {
                        fresh.RenewManualRouteWait();
                        await runs.SaveAsync(address.TaskId, fresh, token);
                    }
                    return "rejected";
                }
                await runs.SaveAsync(address.TaskId, run, token);
                return "applied";
            }, token);
            if (outcome == "pending") continue;
            await inbox.ResolveAsync(request.Id, request.Reply.OptionId, outcome,
                outcome == "applied" ? null : "Ожидание или документы изменились либо нет адресного действия пользователя. Ответ не применён к другому этапу.", token);
        }
        var current = new Dictionary<string, PublishChoiceRequest>(StringComparer.Ordinal);
        foreach (var entry in await runs.ListInboxEntriesAsync(token))
        {
            if (entry.Status != "WaitingForUser") continue;
            var draft = await changes.ChangeAsync(entry.ProjectTaskId, async () =>
            {
                if (await handler.GetAsync(entry.ProjectId, entry.ProjectTaskId, token) is not { } dto || dto.Id != entry.ProcessRunId) return null;
                var run = (await runs.GetForProjectTaskAsync(entry.ProjectTaskId, token))!;
                if (!run.IsWaitingForRoute) return null;
                if (run.RefreshManualRouteWait()) await runs.SaveAsync(entry.ProjectTaskId, run, token);
                return Draft(entry.ProjectId, entry.ProjectTaskId, run);
            }, token);
            if (draft is not null) current[draft.ExternalId] = draft;
        }
        var pending = await inbox.ListAsync("pending", token);
        foreach (var request in pending)
            if (RouteChoiceAddress.TryParse(request.ExternalId, out _) && !current.ContainsKey(request.ExternalId)) await inbox.CancelAsync(request.Id, token);
        var published = pending.Select(request => request.ExternalId).ToHashSet(StringComparer.Ordinal);
        foreach (var draft in current.Values.Where(draft => !published.Contains(draft.ExternalId))) await inbox.PublishAsync(draft, token);
    }

    private static PublishChoiceRequest Draft(Guid projectId, Guid taskId, ProcessRun run)
    {
        var workflow = run.CurrentStageSnapshot!.Workflow!;
        var conclusion = run.TaskLog.Last(entry => entry.StageExecutionId == run.CurrentStageExecutionId && entry.Kind == ProcessRunLogEntryKind.StageConclusion).Text;
        var address = new RouteChoiceAddress(projectId, taskId, run.Id, run.CurrentStageExecutionId!.Value, run.PendingInteractionId!.Value);
        return new(address.ToString(), "TodoGraph · Выберите следующую связь", $"Этап: {run.CurrentStageSnapshot.Title}\n\n{conclusion}\n\n{run.CurrentUserPrompt}",
            run.CurrentStageExecution!.OpenCodeChat?.SessionId,
            workflow.Transitions.Select((route, index) => new InboxChoiceOption(route.Id, route.Label ?? $"Вариант {index + 1}",
                route.Condition ?? (workflow.Routing == StageRouting.OutgoingCount ? "Безусловный переход" : null))).ToArray());
    }

    private async Task<bool> ApplyAsync(Guid projectId, Guid taskId, ProcessRun run, long requestId, string transitionId, CancellationToken token)
    {
        var original = (await runs.GetForProjectTaskAsync(taskId, token))!;
        run.ApplyManualRoute(requestId, transitionId); // Validate the candidate, including approval and review, before any external effect.
        if (run.PendingAfterTransition is not null) return true; // Agent after-prompts precede the actual exit and its shell After hooks.
        if (services.GetService<TodoGraph.Api.StageAutomation.StageAutomationRunner>() is not { } automation) return true;
        using var operation = changes.Register(taskId, token);
        operation.Token.ThrowIfCancellationRequested();
        if (!await automation.EnsureAsync(projectId, taskId, original, "After", operation.Token, original.PendingInteractionId)) return false;
        operation.Token.ThrowIfCancellationRequested();
        // A document adoption can occur independently of this task-operation gate.
        var fresh = (await runs.GetForProjectTaskAsync(taskId, token))!;
        fresh.ApplyManualRoute(requestId, transitionId);
        if (!fresh.LatestMarkdownArtifactIds().ToHashSet().SetEquals(run.LatestMarkdownArtifactIds()))
            throw new InvalidOperationException("Документы изменились во время скриптов после этапа.");
        return true;
    }
}

public sealed record RouteChoiceAddress(Guid ProjectId, Guid TaskId, Guid RunId, Guid ExecutionId, Guid InteractionId)
{
    public override string ToString() => $"route:{ProjectId:N}:{TaskId:N}:{RunId:N}:{ExecutionId:N}:{InteractionId:N}";
    public bool Matches(ProcessRun run) => run.Id == RunId && run.CurrentStageExecutionId == ExecutionId &&
        run.PendingInteractionId == InteractionId && run.IsWaitingForRoute;
    public static bool TryParse(string value, out RouteChoiceAddress address)
    {
        address = null!; var parts = value.Split(':');
        if (parts.Length != 6 || parts[0] != "route") return false;
        var ids = new List<Guid>();
        foreach (var part in parts.Skip(1))
        {
            if (!Guid.TryParseExact(part, "N", out var id) || id == Guid.Empty) return false;
            ids.Add(id);
        }
        address = new(ids[0], ids[1], ids[2], ids[3], ids[4]); return true;
    }
}
