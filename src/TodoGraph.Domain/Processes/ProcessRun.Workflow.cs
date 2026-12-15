using System.Collections.ObjectModel;
using System.Text.Json;

namespace TodoGraph.Domain.Processes;

public sealed partial class ProcessRun
{
    public Guid? PendingInteractionId { get; private set; }
    public SubmittedStageAction? LastUserAction { get; private set; }
    public int? CurrentStageResumeLogSequence => taskLog.LastOrDefault(entry => entry.StageExecutionId == CurrentStageExecutionId &&
        entry.Kind is ProcessRunLogEntryKind.UserComment or ProcessRunLogEntryKind.UserPromptReformulationRequested or ProcessRunLogEntryKind.StageResultRequested or ProcessRunLogEntryKind.StageModelChanged or ProcessRunLogEntryKind.ProcessResumed or ProcessRunLogEntryKind.StageAutoContinuationRequested or ProcessRunLogEntryKind.StageAutoResultRequested or ProcessRunLogEntryKind.TaskSupplementApplied or ProcessRunLogEntryKind.StageAfterRequested)?.Sequence;
    public ProcessRunLogEntry? PendingStageModelChange => Status == ProcessRunStatus.Running && taskLog.LastOrDefault() is
        { Kind: ProcessRunLogEntryKind.StageModelChanged } entry && entry.StageExecutionId == CurrentStageExecutionId ? entry : null;
    public bool CanChangeStageModel => Status == ProcessRunStatus.Blocked && CurrentArtifactId is null &&
        CurrentStageExecution?.OpenCodeChat is not null && Error is { } error && (error.StartsWith(OpenCodeStageModelUnavailableError, StringComparison.Ordinal) ||
        error.StartsWith("Ошибка в чате OpenCode: APIError (HTTP 400):", StringComparison.Ordinal) &&
        error.Contains("model is not supported", StringComparison.OrdinalIgnoreCase));

    public void ChangeStageModel(Guid expectedExecutionId, int? expectedResumeLogSequence, string model, string? variant)
    {
        if (!CanChangeStageModel || CurrentStageExecutionId != expectedExecutionId || CurrentStageResumeLogSequence != expectedResumeLogSequence)
            throw new InvalidOperationException("Состояние этапа изменилось. Обновите задачу перед сменой модели.");
        var previous = CurrentStageSnapshot!;
        var snapshot = Snapshot.WithStageModel(CurrentStageId!.Value, model, variant);
        var replacementHash = snapshot.Blocks.SelectMany(block => block.Stages).Single(stage => stage.StageId == CurrentStageId).StageHash;
        var replacement = snapshot.StageSnapshots.Single(stage => stage.Hash == replacementHash);
        if (replacement.Model == previous.Model) throw new ArgumentException("Выберите другую модель для этого этапа.", nameof(model));
        Snapshot = snapshot;
        AddTaskLog(CurrentStageExecution!, ProcessRunLogEntryKind.StageModelChanged,
            $"Пользователь сменил модель текущего этапа только в снимке этой задачи: {previous.Model} ({previous.Variant ?? "по умолчанию"}) → {replacement.Model} ({replacement.Variant ?? "по умолчанию"}). Чат и выполнение сохранены. Смена модели не является одобрением результата.");
        Error = null;
        Status = ProcessRunStatus.Running;
    }
    public ProcessRunLogEntry? PendingStageResultRequest => Status == ProcessRunStatus.Running && taskLog.LastOrDefault() is
        { Kind: ProcessRunLogEntryKind.StageResultRequested or ProcessRunLogEntryKind.StageAutoResultRequested } entry && entry.StageExecutionId == CurrentStageExecutionId ? entry : null;
    public bool CanAutomaticallyContinueIdleStage => CanCollectLateStageResult && taskLog.LastOrDefault(entry =>
        entry.Sequence == CurrentStageResumeLogSequence)?.Kind is not (ProcessRunLogEntryKind.StageAutoContinuationRequested or ProcessRunLogEntryKind.StageAutoResultRequested);

    public void AutomaticallyContinueIdleStage(bool resultOnly)
    {
        if (!CanAutomaticallyContinueIdleStage) throw new InvalidOperationException("Автоматическое продолжение этого ожидания уже запрошено или состояние этапа изменилось.");
        RestoreCurrentCommentProcessing();
        AddTaskLog(CurrentStageExecution!, resultOnly ? ProcessRunLogEntryKind.StageAutoResultRequested : ProcessRunLogEntryKind.StageAutoContinuationRequested,
            (resultOnly
                ? "Система подтвердила простой исходного чата без ответа, работы или запроса пользователю и автоматически запросила только итоговый JSON по существующей работе. Не выполнять работу и проверки повторно. Это не ответ пользователя, не разрешение и не одобрение."
                : "Система подтвердила простой исходного чата без итога, работы или запроса пользователю и автоматически продолжила тот же этап в том же чате. Сначала учесть выполненную работу и реальные ответы пользователя; продолжить только оставшуюся работу в пределах уже выданных разрешений. Это не новое одобрение и не разрешение повторить выполненные действия.") +
            $"\nОшибка предыдущей попытки: {Error}");
        Error = null;
        Status = ProcessRunStatus.Running;
    }
    public bool CanRequestStageResult => CanCollectLateStageResult;

    public void RequestStageResult(Guid expectedExecutionId, int? expectedResumeLogSequence)
    {
        if (!CanRequestStageResult || CurrentStageExecutionId != expectedExecutionId || CurrentStageResumeLogSequence != expectedResumeLogSequence)
            throw new InvalidOperationException("Состояние этапа изменилось. Обновите задачу перед запросом итога.");
        RestoreCurrentCommentProcessing();
        AddTaskLog(CurrentStageExecution!, ProcessRunLogEntryKind.StageResultRequested,
            "Пользователь запросил только итоговый JSON в том же чате по уже выполненной работе. Не выполнять этап заново, не продолжать работу, не вызывать инструменты и не повторять проверки. Это не ответ на вопрос, не разрешение и не принятие результата." +
            $"\nОшибка предыдущей попытки: {Error}");
        Error = null;
        Status = ProcessRunStatus.Running;
    }
    // Continuation is a capability of the saved execution, not an allowlist of error descriptions.
    public bool CanCollectLateStageResult => !AfterInstructionsCompleted && Status == ProcessRunStatus.Blocked && Error is not null &&
        CurrentStageExecution?.OpenCodeChat is not null && CanContinueCurrentComment;

    private bool CanContinueCurrentComment => CurrentArtifactId is null || CurrentArtifact is
        { Kind: ProcessArtifactKind.GitLabReviewComment, StageExecutionId: not null,
          Status: ProcessArtifactStatus.Error or ProcessArtifactStatus.Processing or ProcessArtifactStatus.Processed } comment &&
        comment.SourceGroupId == CurrentGitLabDiscussionId && CurrentGitLabDiscussionThroughSequence > 0 &&
        (comment.Status != ProcessArtifactStatus.Processed || artifacts.Any(item =>
            item.Kind == ProcessArtifactKind.GitLabReviewDecision && item.SourceArtifactId == comment.Id));

    private void RestoreCurrentCommentProcessing()
    {
        if (CurrentArtifact is not { Status: ProcessArtifactStatus.Error, StageExecutionId: { } owner } comment) return;
        // A commit Stage still owns the SAME review cycle; the comment keeps its original fix execution.
        // Already processed comments and their decisions must never be reopened by continuation.
        comment.PrepareForRetry();
        comment.MarkProcessing(owner);
    }

    public bool ResumeRecoverableStageWait(Guid expectedExecutionId, string expectedSessionId)
    {
        if (!(CanRequestStageResult || CanChangeStageModel) || CurrentStageExecutionId != expectedExecutionId ||
            CurrentStageExecution!.OpenCodeChat!.SessionId != expectedSessionId) return false;
        RestoreCurrentCommentProcessing();
        Error = null;
        Status = ProcessRunStatus.Running;
        return true;
    }

    public IReadOnlyList<Guid> LatestMarkdownArtifactIds()
    {
        var replaced = artifacts.Where(item => item.Kind == ProcessArtifactKind.Markdown && item.SourceArtifactId.HasValue)
            .Select(item => item.SourceArtifactId!.Value).ToHashSet();
        return artifacts.Where(item => item.Kind == ProcessArtifactKind.Markdown && !replaced.Contains(item.Id))
            .Select(item => item.Id).Order().ToArray();
    }

    public StageInboxForm? CurrentInboxForm => IsWaitingForRoute ? null : StageInboxInteraction.For(this)?.Form;

    public void SubmitStageAction(Guid expectedExecutionId, Guid interactionId, string actionId,
        IReadOnlyDictionary<string, string> values, IReadOnlyList<Guid> artifactIds)
    {
        if (IsWaitingForRoute) throw new InvalidOperationException("Выберите связь через адресное обращение AInbox; обычное продолжение здесь недоступно.");
        if (Status != ProcessRunStatus.WaitingForUser || CurrentStageExecutionId != expectedExecutionId || PendingInteractionId != interactionId)
            throw new InvalidOperationException("The Stage interaction changed or was already submitted. Reload the task.");
        var interaction = StageInboxInteraction.For(this) ?? throw new InvalidOperationException("This Stage has no configured actions.");
        var workflow = interaction.Form;
        var action = workflow.Actions.SingleOrDefault(item => item.Id == actionId) ?? throw new ArgumentException("Unknown Stage action.");
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(artifactIds);
        if (values.Any(item => item.Value is null)) throw new ArgumentException("Stage field values must be strings.");
        if (values.Keys.Any(key => workflow.Fields.All(field => field.Id != key))) throw new ArgumentException("Unknown Stage input field.");
        foreach (var field in workflow.Fields)
        {
            var value = values.GetValueOrDefault(field.Id) ?? "";
            if (value.Length > 8000 || (field.Required && (string.IsNullOrWhiteSpace(value) || field.Kind == StageInputKind.Checkbox && value != "true")) ||
                field.Kind == StageInputKind.Checkbox && value is not ("" or "true" or "false"))
                throw new ArgumentException($"Invalid or missing value for field '{field.Label}'.");
        }
        if (artifactIds.Distinct().Count() != artifactIds.Count || !artifactIds.ToHashSet().SetEquals(LatestMarkdownArtifactIds()))
            throw new InvalidOperationException("The artifact versions changed. Review the current versions before continuing.");
        var submitted = new SubmittedStageAction(action.Id, action.IsApproval,
            new ReadOnlyDictionary<string, string>(values.ToDictionary(item => item.Key, item => item.Value.Trim())),
            Array.AsReadOnly(artifactIds.ToArray()));
        interaction.Submit(this, submitted);
    }

    internal void ApplyConfiguredInboxAction(SubmittedStageAction action)
    {
        var label = CurrentStageSnapshot!.Workflow!.Actions.Single(item => item.Id == action.ActionId).Label;
        SubmitUserResponse($"Действие пользователя: {label}\n" + JsonSerializer.Serialize(action));
        LastUserAction = action;
    }

    internal void ApplyVisualInboxAction(string label) => SaveUserResponse(label +
        " — только визуальная оценка показанного снимка. Это не закрывает OFF-проверку и не разрешает повторный ON-прогон или запуск стенда.");

    private string DescribeStageTransition(CurrentStage current, string? prompt, StageTransition? route, string? repeatReason)
    {
        string Name(Guid stageId)
        {
            var target = Snapshot.Blocks.SelectMany(block => block.Stages.Select(stage => (Block: block, Stage: stage)))
                .Single(item => item.Stage.StageId == stageId);
            return Snapshot.StageSnapshots.Single(stage => stage.Hash == target.Stage.StageHash).Title
                ?? $"Этап {target.Block.Position + 1}.{target.Stage.Position + 1}";
        }
        if (prompt is not null) return "ожидание ответа пользователя";
        if (route is not null) return route.TargetStageId is { } target
            ? $"{route.Id}: {route.Condition ?? route.Label ?? "Безусловный переход"} → «{Name(target)}»" : $"{route.Id}: завершение процесса";
        if (repeatReason is not null && current.Stage.BackwardLink is { } link) return $"запрошен повтор → «{Name(link.TargetStageId)}»";
        if (current.StageIndex + 1 < current.Block.Stages.Count) return $"следующий этап → «{Name(current.Block.Stages[current.StageIndex + 1].StageId)}»";
        if (current.BlockIndex + 1 < Snapshot.Blocks.Count) return $"следующий этап → «{Name(Snapshot.Blocks[current.BlockIndex + 1].Stages[0].StageId)}»";
        return "завершение процесса";
    }

    private StageTransition? ValidateStageDecision(ProcessStageSnapshot stage, ProcessStageResult result, string? prompt, string? repeatReason)
    {
        var decision = result.Decision;
        var after = PendingAfterTransition;
        if (after is not null && prompt is null && decision?.TransitionId != after.Id)
            throw new ArgumentException("В завершающей фазе нельзя менять уже выбранную связь или повторять основную работу.");
        if (stage.Workflow?.Routing is not null && decision?.Passed is not null)
            throw new ArgumentException("Independent route conditions do not accept a passed classification.");
        if (stage.Workflow?.Routing is null && decision is { Passed: null })
            throw new ArgumentException("A legacy Stage decision requires its passed assessment.");
        if (stage.CompletionCriteria is not null && (decision is null || string.IsNullOrWhiteSpace(decision.Reason)))
            throw new ArgumentException("This Stage must assess its completion criterion and explain the decision.");
        if (decision is not null && string.IsNullOrWhiteSpace(decision.Reason)) throw new ArgumentException("A Stage decision needs an explanation.");
        if (stage.Workflow is not { } workflow)
        {
            if (decision?.TransitionId is not null) throw new ArgumentException("This Stage has no configured transitions.");
            if (stage.CompletionCriteria is not null && prompt is null && repeatReason is null && decision?.Passed != true)
                throw new ArgumentException("An unmet completion criterion cannot advance this Stage.");
            return null;
        }
        if (repeatReason is not null) throw new ArgumentException("Use a configured transition instead of repeatReason.");
        if (prompt is not null)
        {
            if (decision?.TransitionId is not null) throw new ArgumentException("A waiting Stage cannot choose a transition yet.");
            return null;
        }
        if (workflow.Selection == StageRouteSelection.Manual && after is null)
        {
            if (decision?.TransitionId is not null) throw new ArgumentException("В ручном режиме следующую связь выбирает пользователь, не агент.");
            return null;
        }
        var route = workflow.Transitions.SingleOrDefault(item => item.Id == decision?.TransitionId)
            ?? throw new ArgumentException("Select an allowed Stage transition.");
        if (route.TargetStageId is { } target && Snapshot.Blocks.Single(block => block.BlockId == CurrentBlockId).Stages.All(item => item.StageId != target))
            throw new ArgumentException("The selected transition target is missing from this block snapshot.");
        if (workflow.Routing is not null)
        {
            if (route.RequiresApproval == true && (!HasCurrentRouteApproval(route) || result.Artifacts.Count > 0))
                throw new ArgumentException("This transition requires explicit human approval of this route and the current artifact versions.");
            return route;
        }
        if (route.RequiresCompletion == true && decision?.Passed != true)
            throw new ArgumentException("This transition requires a passed completion criterion.");
        if (route.RequiresCompletion == false && decision?.Passed == true)
            throw new ArgumentException("A revision transition requires an unmet completion criterion.");
        if (route.RequiresCompletion == true && workflow.RequiresApproval == true &&
            (LastUserAction?.IsApproval != true || !LastUserAction.ArtifactIds.ToHashSet().SetEquals(LatestMarkdownArtifactIds()) || result.Artifacts.Count > 0))
            throw new ArgumentException("This transition requires explicit human approval of the current artifact versions.");
        return route;
    }

    private bool HasCurrentRouteApproval(StageTransition route) => LastUserAction?.IsApproval == true &&
        CurrentStageSnapshot!.Workflow!.Actions.Any(action => action.Id == LastUserAction.ActionId && action.IsApproval && action.ApprovalTransitionId == route.Id) &&
        LastUserAction.ArtifactIds.ToHashSet().SetEquals(LatestMarkdownArtifactIds());
}
