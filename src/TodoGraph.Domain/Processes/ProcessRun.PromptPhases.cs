using System.Text.Json;

namespace TodoGraph.Domain.Processes;

public sealed record StageRouteArrival(Guid SourceExecutionId, string TransitionId);
internal sealed record StageAfterSelection(string TransitionId);

public sealed partial class ProcessRun
{
    public bool AfterInstructionsCompleted => taskLog.LastOrDefault(item => item.StageExecutionId == CurrentStageExecutionId &&
        item.Kind is ProcessRunLogEntryKind.StageAfterRequested or ProcessRunLogEntryKind.StageAfterCompleted)?.Kind == ProcessRunLogEntryKind.StageAfterCompleted;

    public StageTransition? PendingAfterTransition
    {
        get
        {
            var entry = taskLog.LastOrDefault(item => item.StageExecutionId == CurrentStageExecutionId &&
                item.Kind is ProcessRunLogEntryKind.StageAfterRequested or ProcessRunLogEntryKind.StageAfterCompleted);
            if (entry is null) return null;
            var selected = JsonSerializer.Deserialize<StageAfterSelection>(entry.Text) ?? throw new InvalidOperationException("Нет выбранной связи завершающей фазы.");
            return CurrentStageSnapshot?.Workflow?.Transitions.SingleOrDefault(route => route.Id == selected.TransitionId)
                ?? throw new InvalidOperationException("Выбранная связь завершающей фазы отсутствует в снимке.");
        }
    }

    public bool FinalizeAfterInstructions()
    {
        if (Status != ProcessRunStatus.Running || !AfterInstructionsCompleted || PendingAfterTransition is not { } route)
            throw new InvalidOperationException("Нет сохранённого завершения инструкций после работы.");
        if (route.RequiresApproval == true && !HasCurrentRouteApproval(route))
        {
            CurrentUserPrompt = "Инструкции после работы завершены и сохранены. Версии документов или одобрение изменились. Изучите актуальные документы и выберите адресную кнопку одобрения этой связи; повторять работу агента не требуется.";
            PendingInteractionId = Guid.NewGuid(); PendingUserResponse = null; LastUserAction = null;
            Status = ProcessRunStatus.WaitingForUser;
            return false;
        }
        var result = new ProcessStageResult(null, null, null, "Сохранённые инструкции после работы завершены", null)
            { Decision = new(null, "Применяется уже выбранная связь после сохранённой завершающей фазы", route.Id) };
        _ = ValidateStageDecision(CurrentStageSnapshot!, result, null, null);
        DemandRuleReview(route.TargetStageId, true);
        LastUserAction = null; PendingUserResponse = null; CurrentUserPrompt = null; PendingInteractionId = null;
        FollowConfiguredRoute(CurrentBlockId!.Value, route);
        return true;
    }

    public StageRouteArrival? CurrentStageArrival => taskLog.LastOrDefault(item => item.StageExecutionId == CurrentStageExecutionId &&
        item.Kind == ProcessRunLogEntryKind.StageArrived) is { } entry ? JsonSerializer.Deserialize<StageRouteArrival>(entry.Text) : null;

    public string? CurrentArrivalInstructions
    {
        get
        {
            if (CurrentStageArrival is not { } arrival) return null;
            var source = stageExecutions.Single(item => item.Id == arrival.SourceExecutionId);
            return SnapshotForStage(source.StageId).Workflow!.Transitions.Single(route => route.Id == arrival.TransitionId).BeforeTargetInstructions;
        }
    }

    private ProcessStageSnapshot SnapshotForStage(Guid id)
    {
        var reference = Snapshot.Blocks.SelectMany(block => block.Stages).Single(stage => stage.StageId == id);
        return Snapshot.StageSnapshots.Single(stage => stage.Hash == reference.StageHash);
    }

    private bool PrepareAfterInstructions(StageTransition route)
    {
        if (CurrentStageSnapshot!.AfterInstructions is null && route.AfterSourceInstructions is null) return false;
        AddTaskLog(CurrentStageExecution!, ProcessRunLogEntryKind.StageAfterRequested, JsonSerializer.Serialize(new StageAfterSelection(route.Id)));
        CurrentUserPrompt = null; PendingInteractionId = null; PendingUserResponse = null;
        Status = ProcessRunStatus.Running;
        return true;
    }

    private void FollowConfiguredRoute(Guid blockId, StageTransition route)
    {
        var sourceExecution = CurrentStageExecution!;
        if (route.TargetStageId is { } target)
        {
            SetCurrentStage(blockId, target);
            if (route.BeforeTargetInstructions is not null)
                AddTaskLog(CurrentStageExecution!, ProcessRunLogEntryKind.StageArrived,
                    JsonSerializer.Serialize(new StageRouteArrival(sourceExecution.Id, route.Id)));
        }
        else { Status = ProcessRunStatus.Completed; CurrentBlockId = null; CurrentStageId = null; CurrentStageExecutionId = null; }
    }

    private void ValidatePromptHistory()
    {
        foreach (var group in taskLog.Where(entry => entry.Kind is ProcessRunLogEntryKind.StageArrived or
            ProcessRunLogEntryKind.StageAfterRequested or ProcessRunLogEntryKind.StageAfterCompleted).GroupBy(entry => entry.StageExecutionId))
        {
            var execution = stageExecutions.Single(item => item.Id == group.Key);
            var stage = SnapshotForStage(execution.StageId);
            string? after = null; var arrived = false; var completed = false;
            foreach (var entry in group)
            {
                if (entry.Kind == ProcessRunLogEntryKind.StageArrived)
                {
                    var arrival = JsonSerializer.Deserialize<StageRouteArrival>(entry.Text) ?? throw new ArgumentException("Нет данных фактического входа.");
                    var source = stageExecutions.SingleOrDefault(item => item.Id == arrival.SourceExecutionId);
                    var route = source is null ? null : SnapshotForStage(source.StageId).Workflow?.Transitions.SingleOrDefault(item => item.Id == arrival.TransitionId);
                    if (arrived || source is null || source.Sequence >= execution.Sequence || route?.TargetStageId != execution.StageId || route.BeforeTargetInstructions is null)
                        throw new ArgumentException("Фактический вход не соответствует связи исходного выполнения.");
                    arrived = true;
                }
                else
                {
                    var selection = JsonSerializer.Deserialize<StageAfterSelection>(entry.Text) ?? throw new ArgumentException("Нет связи завершающей фазы.");
                    var route = stage.Workflow?.Transitions.SingleOrDefault(item => item.Id == selection.TransitionId);
                    if (stage.Workflow?.Routing != StageRouting.OutgoingCount || route is null ||
                        stage.AfterInstructions is null && route.AfterSourceInstructions is null)
                        throw new ArgumentException("Завершающая фаза не соответствует настройкам снимка.");
                    if (entry.Kind == ProcessRunLogEntryKind.StageAfterRequested)
                    {
                        if (after is not null) throw new ArgumentException("Завершающая фаза уже запрошена для этого выполнения.");
                        after = route.Id;
                    }
                    else
                    {
                        if (after != route.Id || completed) throw new ArgumentException("Завершение фазы не соответствует выбранной связи.");
                        completed = true;
                    }
                }
            }
        }
    }
}
