using System.Text.Json;

namespace TodoGraph.Domain.Processes;

public sealed record ManualRouteWait(Guid InteractionId, IReadOnlyList<Guid> ArtifactIds);
public sealed record ManualRouteAuthorization(long RequestId, Guid InteractionId, string TransitionId, string TransitionLabel, string? ActionId,
    IReadOnlyDictionary<string, string> Values, IReadOnlyList<Guid> ArtifactIds);

public sealed partial class ProcessRun
{
    private ProcessRunLogEntry? ManualRouteRequest => taskLog.LastOrDefault(entry =>
        entry.StageExecutionId == CurrentStageExecutionId && entry.Kind == ProcessRunLogEntryKind.ManualRouteRequested);
    public bool IsWaitingForRoute => Status == ProcessRunStatus.WaitingForUser && PendingInteractionId is not null &&
        CurrentStageSnapshot?.Workflow?.Selection == StageRouteSelection.Manual && ManualRouteRequest is { } request &&
        !taskLog.Any(entry => entry.StageExecutionId == CurrentStageExecutionId && entry.Sequence > request.Sequence && entry.Kind == ProcessRunLogEntryKind.ManualRouteSelected);
    public ManualRouteWait? PendingRouteChoice => IsWaitingForRoute
        ? JsonSerializer.Deserialize<ManualRouteWait>(ManualRouteRequest!.Text) : null;

    private void BeginManualRouteWait(Guid? interactionId = null)
    {
        PendingInteractionId = interactionId ?? Guid.NewGuid(); PendingUserResponse = null; LastUserAction = null;
        CurrentUserPrompt = "Работа этапа завершена и сохранена. Изучите результат и условия, затем выберите следующую связь. " +
            (CurrentStageSnapshot!.AfterInstructions is not null || CurrentStageSnapshot.Workflow!.Transitions.Any(route => route.AfterSourceInstructions is not null)
                ? "Если для выбранного выхода настроены инструкции после работы, агент выполнит только их в исходном чате, не повторяя основную работу. Выбор не выдаёт разрешений на операции."
                : "Выбор не вызывает агента повторно и не выдаёт разрешений на операции.");
        Status = ProcessRunStatus.WaitingForUser;
        AddTaskLog(CurrentStageExecution!, ProcessRunLogEntryKind.ManualRouteRequested,
            JsonSerializer.Serialize(new ManualRouteWait(PendingInteractionId.Value, LatestMarkdownArtifactIds())));
    }

    public bool RefreshManualRouteWait()
    {
        if (PendingRouteChoice is not { } choice || choice.ArtifactIds.ToHashSet().SetEquals(LatestMarkdownArtifactIds())) return false;
        BeginManualRouteWait(); return true;
    }

    public void RenewManualRouteWait()
    {
        if (!IsWaitingForRoute) throw new InvalidOperationException("Нет ожидания выбора связи.");
        BeginManualRouteWait();
    }

    public void AuthorizeManualRoute(Guid executionId, Guid interactionId, long requestId, string transitionId, string? actionId,
        IReadOnlyDictionary<string, string> values, IReadOnlyList<Guid> artifactIds)
    {
        DemandManualRoute(executionId, interactionId, artifactIds);
        if (requestId <= 0) throw new ArgumentException("Invalid addressed choice ID.");
        var workflow = CurrentStageSnapshot!.Workflow!;
        var route = workflow.Transitions.SingleOrDefault(route => route.Id == transitionId) ?? throw new ArgumentException("Unknown route.");
        if (route.RequiresApproval == true && !workflow.Actions.Any(action => action.Id == actionId && action.IsApproval && action.ApprovalTransitionId == transitionId) ||
            route.RequiresApproval != true && actionId is not null)
            throw new InvalidOperationException("Выберите адресную кнопку одобрения именно этой связи на текущие документы.");
        ValidateStageValues(workflow.Fields, values);
        DemandRuleReview(route.TargetStageId, true);
        var intent = new ManualRouteAuthorization(requestId, interactionId, transitionId, route.Label ?? route.Condition ?? "Безусловный переход", actionId,
            values.OrderBy(item => item.Key, StringComparer.Ordinal).ToDictionary(item => item.Key, item => item.Value.Trim()), artifactIds.Order().ToArray());
        var text = JsonSerializer.Serialize(intent);
        var previous = taskLog.LastOrDefault(entry => entry.Sequence > ManualRouteRequest!.Sequence &&
            entry.StageExecutionId == executionId && entry.Kind == ProcessRunLogEntryKind.ManualRouteAuthorized);
        if (previous is not null)
        {
            if (previous.Text != text) throw new InvalidOperationException("Выбор уже отправлен. Дождитесь его применения или обновите задачу.");
            return;
        }
        AddTaskLog(CurrentStageExecution!, ProcessRunLogEntryKind.ManualRouteAuthorized, text);
    }

    public bool HasAppliedManualRoute(long requestId, string transitionId) => taskLog
        .Where(entry => entry.Kind == ProcessRunLogEntryKind.ManualRouteSelected)
        .Select(entry => JsonSerializer.Deserialize<ManualRouteAuthorization>(entry.Text)!)
        .Any(intent => intent.RequestId == requestId && intent.TransitionId == transitionId);

    public void ApplyManualRoute(long requestId, string transitionId)
    {
        if (HasAppliedManualRoute(requestId, transitionId)) return;
        if (!IsWaitingForRoute) throw new InvalidOperationException("Исходное ожидание выбора изменилось.");
        var entry = taskLog.LastOrDefault(entry => entry.Sequence > ManualRouteRequest!.Sequence &&
            entry.StageExecutionId == CurrentStageExecutionId && entry.Kind == ProcessRunLogEntryKind.ManualRouteAuthorized)
            ?? throw new InvalidOperationException("Нет адресного пользовательского действия. Выберите связь в TodoGraph.");
        var intent = JsonSerializer.Deserialize<ManualRouteAuthorization>(entry.Text)!;
        if (intent.RequestId != requestId || intent.TransitionId != transitionId)
            throw new InvalidOperationException("Ответ AInbox не соответствует адресному действию пользователя.");
        DemandManualRoute(CurrentStageExecutionId!.Value, intent.InteractionId, intent.ArtifactIds);
        var route = CurrentStageSnapshot!.Workflow!.Transitions.Single(route => route.Id == transitionId);
        DemandRuleReview(route.TargetStageId, true);
        var blockId = CurrentBlockId!.Value;
        AddTaskLog(CurrentStageExecution!, ProcessRunLogEntryKind.ManualRouteSelected, entry.Text);
        CurrentUserPrompt = null; PendingInteractionId = null; PendingUserResponse = null; LastUserAction = null;
        Status = ProcessRunStatus.Running;
        if (PrepareAfterInstructions(route))
        {
            if (intent.ActionId is { } approval)
                LastUserAction = new(approval, true, intent.Values, intent.ArtifactIds);
            return;
        }
        FollowConfiguredRoute(blockId, route);
    }

    private void DemandManualRoute(Guid executionId, Guid interactionId, IReadOnlyList<Guid> artifactIds)
    {
        ArgumentNullException.ThrowIfNull(artifactIds);
        if (!IsWaitingForRoute || CurrentStageExecutionId != executionId || PendingInteractionId != interactionId || PendingRouteChoice?.InteractionId != interactionId)
            throw new InvalidOperationException("Ожидание выбора изменилось. Обновите задачу.");
        if (artifactIds.Distinct().Count() != artifactIds.Count || !artifactIds.ToHashSet().SetEquals(LatestMarkdownArtifactIds()) ||
            !artifactIds.ToHashSet().SetEquals(PendingRouteChoice!.ArtifactIds))
            throw new InvalidOperationException("Документы изменились. Изучите текущие версии и выберите связь заново.");
    }

    private static void ValidateStageValues(IReadOnlyList<StageInputField> fields, IReadOnlyDictionary<string, string> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Any(item => item.Value is null || fields.All(field => field.Id != item.Key))) throw new ArgumentException("Unknown or invalid Stage input field.");
        foreach (var field in fields)
        {
            var value = values.GetValueOrDefault(field.Id) ?? "";
            if (value.Length > 8000 || field.Required && (string.IsNullOrWhiteSpace(value) || field.Kind == StageInputKind.Checkbox && value != "true") ||
                field.Kind == StageInputKind.Checkbox && value is not ("" or "true" or "false"))
                throw new ArgumentException($"Invalid or missing value for field '{field.Label}'.");
        }
    }
}
