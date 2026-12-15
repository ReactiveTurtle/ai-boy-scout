namespace TodoGraph.Domain.Processes;

public sealed record TaskSupplementReturnTarget(Guid StageId, string Title, string Instructions, string? CompletionCriteria);

public sealed partial class ProcessRun
{
    // Rework only: a task coordinator cannot skip forward, approve a result or escape a protected wait.
    public IReadOnlyList<TaskSupplementReturnTarget> TaskSupplementReturnTargets()
    {
        if (Status is not (ProcessRunStatus.Running or ProcessRunStatus.WaitingForUser) || IsWaitingForRoute ||
            CurrentArtifactId is not null || CurrentGitLabDiscussionId is not null || CurrentStageSnapshot?.Role != ProcessStageRole.Standard ||
            CurrentStageSnapshot.Workflow is { } workflow && (StageInboxForm.FromWorkflow(workflow).RequiresApproval || workflow.Actions.Count > 0 || workflow.Fields.Count > 0))
            return [];
        return Snapshot.Blocks.OrderBy(block => block.Position).SelectMany(block => block.Stages.OrderBy(stage => stage.Position))
            .TakeWhile(reference => reference.StageId != CurrentStageId)
            .Select(reference => (reference.StageId, Stage: Snapshot.StageSnapshots.Single(stage => stage.Hash == reference.StageHash)))
            .Where(item => item.Stage.Role == ProcessStageRole.Standard)
            .Select(item => new TaskSupplementReturnTarget(item.StageId, item.Stage.Title ?? "Этап", item.Stage.Instructions, item.Stage.CompletionCriteria))
            .ToArray();
    }

    public void ReturnForTaskSupplement(long batchId, Guid targetStageId, string text)
    {
        if (batchId <= 0 || string.IsNullOrWhiteSpace(text)) throw new ArgumentException("Нужно сохранённое дополнение задачи.");
        var target = TaskSupplementReturnTargets().SingleOrDefault(item => item.StageId == targetStageId)
            ?? throw new InvalidOperationException("Возврат возможен только на допустимый предыдущий этап; ожидания действий и остановки сохраняются.");
        DemandRuleReview(targetStageId, false);
        var source = CurrentStageExecution!;
        AddTaskLog(source, ProcessRunLogEntryKind.TaskSupplementRecorded,
            $"Координатор изменил ход задачи по дополнению #{batchId}: «{CurrentStageSnapshot!.Title}» → «{target.Title}». " +
            "Прежний этап не объявлен завершённым. История и результаты сохранены; это не ответ, не одобрение и не новое разрешение." +
            (CurrentUserPrompt is { } prompt ? $"\nПрежний запрос отменён новым направлением работы, не отвечен:\n{prompt}" : ""));
        CurrentUserPrompt = null; PendingInteractionId = null; PendingUserResponse = null; LastUserAction = null;
        Status = ProcessRunStatus.Running;
        var block = Snapshot.Blocks.Single(item => item.Stages.Any(stage => stage.StageId == targetStageId));
        SetCurrentStage(block.BlockId, targetStageId);
        RecordTaskSupplement(batchId, text, true);
    }

    public void RecordTaskSupplement(long batchId, string text, bool interruptCurrentTurn)
    {
        if (batchId <= 0 || string.IsNullOrWhiteSpace(text)) throw new ArgumentException("Нужно сохранённое дополнение задачи.");
        if (Status is ProcessRunStatus.Completed or ProcessRunStatus.Superseded or ProcessRunStatus.Stopping)
            throw new InvalidOperationException("Завершённый или останавливаемый процесс не принимает дополнение.");
        if (interruptCurrentTurn && Status != ProcessRunStatus.Running)
            throw new InvalidOperationException("Дополнение не может возобновлять ожидание или ручную остановку.");
        var marker = $"Дополнение задачи #{batchId}\n";
        if (taskLog.Any(entry => entry.Text.StartsWith(marker, StringComparison.Ordinal) &&
            entry.Kind is ProcessRunLogEntryKind.TaskSupplementRecorded or ProcessRunLogEntryKind.TaskSupplementApplied)) return;
        AddTaskLog(CurrentStageExecution ?? stageExecutions.Last(), interruptCurrentTurn
            ? ProcessRunLogEntryKind.TaskSupplementApplied : ProcessRunLogEntryKind.TaskSupplementRecorded, marker + text);
        // No user answer, approval, pending interaction, artifact or status is changed.
    }
}
