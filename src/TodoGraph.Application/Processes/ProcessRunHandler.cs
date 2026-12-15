using TodoGraph.Application.Projects;
using TodoGraph.Application.GitLab;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;

namespace TodoGraph.Application.Processes;

public sealed class ProcessRunHandler(
    IProjectRepository projects,
    IProcessRepository processDefinitions,
    IProcessRunRepository processRuns,
    IGitLabReviewRepository gitLabReviews,
    IArtifactCommentRepository comments,
    IProcessRefreshRepository refreshes)
{
    public async Task<ProcessRunDto?> ContinueAsync(Guid projectId, Guid taskId, Guid expectedRunId,
        Guid executionId, Guid interactionId, string actionId, IReadOnlyDictionary<string, string> values,
        IReadOnlyList<Guid> artifactIds, CancellationToken cancellationToken)
    {
        var task = await GetProjectTaskAsync(projectId, taskId, cancellationToken);
        if (task is null) return null;
        var run = await AttachRunAsync(task, cancellationToken);
        if (run is null) return null;
        if (run.Id != expectedRunId) throw new InvalidOperationException("The ProcessRun changed. Reload the task.");
        var action = run.CurrentStageSnapshot?.Workflow?.Actions.SingleOrDefault(item => item.Id == actionId);
        var target = action?.FeedbackDocumentType is { } purpose
            ? run.Artifacts.SingleOrDefault(item => item.DocumentType == purpose && run.LatestMarkdownArtifactIds().Contains(item.Id)) : null;
        if (action?.FeedbackDocumentType is not null && target is null)
            throw new InvalidOperationException("Publish the action's target document before submitting review feedback.");
        run.SubmitStageAction(executionId, interactionId, actionId, values, artifactIds);
        if (target is not null)
        {
            var workflow = run.CurrentStageSnapshot!.Workflow!;
            var text = string.Join("\n", workflow.Fields.Where(field => field.Kind != StageInputKind.Checkbox &&
                !string.IsNullOrWhiteSpace(values.GetValueOrDefault(field.Id))).Select(field => field.Label + ": " + values[field.Id]));
            if (string.IsNullOrWhiteSpace(text)) text = "Пользователь запросил исправления без описания: " + action!.Label + ". Запроси конкретное замечание до изменения кода.";
            var comment = await comments.AddAsync(run.Id, target.Id, text, null, cancellationToken);
            run.RecordReviewFeedback(executionId, ReviewFeedbackFormatter.Format(run, [comment]), [comment.Id]);
        }
        await processRuns.SaveAsync(taskId, run, cancellationToken);
        return ProcessRunDto.From(taskId, task, run);
    }
    public async Task<ProcessRunDto?> StartAsync(
        Guid projectId,
        Guid projectTaskId,
        Guid processId,
        CancellationToken cancellationToken)
    {
        var task = await GetProjectTaskAsync(projectId, projectTaskId, cancellationToken);
        if (task is null) return null;

        var savedRun = await processRuns.GetForProjectTaskAsync(projectTaskId, cancellationToken);
        if (savedRun is not null)
        {
            task.RestoreProcessRun(savedRun);
            throw new InvalidOperationException("A ProjectTask can start only one ProcessRun.");
        }

        var process = await processDefinitions.GetByIdAsync(processId, cancellationToken);
        if (process is null) return null;

        task.StartProcess(process);
        var run = task.CurrentProcessRun!;
        await processRuns.SaveAsync(projectTaskId, run, cancellationToken);
        return ProcessRunDto.From(projectTaskId, task, run);
    }

    public async Task<ProcessRunDto?> GetAsync(Guid projectId, Guid projectTaskId, CancellationToken cancellationToken)
    {
        var task = await GetProjectTaskAsync(projectId, projectTaskId, cancellationToken);
        if (task is null) return null;

        var run = await AttachRunAsync(task, cancellationToken);
        if (run is null) return null;
        var definition = await GetRefreshDefinitionAsync(run.Snapshot.ProcessId, cancellationToken);
        var changed = definition is not null && (definition.OpenCodeModel is null || definition.OpenCodePrompt is null ||
            !run.Snapshot.HasSameDefinition(definition.CaptureSnapshot()));
        return ProcessRunDto.From(projectTaskId, task, run) with { HasProcessChanges = changed,
            RefreshTargetVersion = definition is null ? null : new(definition.Id, definition.Name, definition.DefinitionRevision),
            Refresh = await refreshes.GetLatestAsync(projectTaskId, cancellationToken) };
    }

    public async Task<ProcessSnapshot?> GetRefreshSnapshotAsync(Guid projectId, Guid projectTaskId, Guid expectedRunId, CancellationToken cancellationToken)
    {
        var task = await GetProjectTaskAsync(projectId, projectTaskId, cancellationToken);
        if (task is null) return null;
        var run = await AttachRunAsync(task, cancellationToken);
        if (run is null) return null;
        if (run.Id != expectedRunId) throw new InvalidOperationException("The current ProcessRun changed. Reload the task.");
        var definition = await GetRefreshDefinitionAsync(run.Snapshot.ProcessId, cancellationToken);
        if (definition is null) return null;
        var snapshot = definition.CaptureSnapshot();
        if (run.Snapshot.HasSameDefinition(snapshot))
            throw new InvalidOperationException("The task already uses the latest Process definition.");
        return snapshot;
    }

    public async Task<ProcessRunDto?> RefreshAsync(Guid projectId, Guid projectTaskId, Guid expectedRunId, int expectedLogSequence,
        ProcessSnapshot snapshot, Guid stageId, string explanation, CancellationToken cancellationToken)
    {
        var task = await GetProjectTaskAsync(projectId, projectTaskId, cancellationToken);
        if (task is null) return null;
        var previous = await AttachRunAsync(task, cancellationToken);
        if (previous is null) return null;
        if (previous.Id != expectedRunId) throw new InvalidOperationException("The current ProcessRun changed. Reload the task.");
        if (previous.TaskLog.Count != expectedLogSequence)
            throw new InvalidOperationException("Состояние задачи изменилось во время оценки ИИ. Повторите обновление.");
        var currentTarget = await GetRefreshSnapshotAsync(projectId, projectTaskId, expectedRunId, cancellationToken);
        if (currentTarget is null || !snapshot.HasSameDefinition(currentTarget))
            throw new InvalidOperationException("Процесс изменился во время оценки ИИ. Повторите обновление.");
        task.RestartProcess(currentTarget, stageId, explanation);
        var replacement = task.CurrentProcessRun!;
        await processRuns.ReplaceAsync(projectTaskId, previous.Id, replacement, cancellationToken);
        return ProcessRunDto.From(projectTaskId, task, replacement);
    }

    public async Task<IReadOnlyList<ProcessRunDto>?> ListHistoryAsync(Guid projectId, Guid projectTaskId, CancellationToken cancellationToken)
    {
        var task = await GetProjectTaskAsync(projectId, projectTaskId, cancellationToken);
        if (task is null) return null;
        var history = await processRuns.ListSupersededAsync(projectTaskId, cancellationToken);
        return history.Select(run => ProcessRunDto.From(projectTaskId, task, run)).ToArray();
    }

    public async Task<TodoGraph.Domain.RuleReviews.StageRuleCheckPlan?> GetStageRuleCheckPlanAsync(Guid projectId, Guid taskId,
        Guid runId, Guid executionId, CancellationToken token)
    {
        if (await GetProjectTaskAsync(projectId, taskId, token) is null) return null;
        var run = await processRuns.GetForProjectTaskAsync(taskId, token);
        if (run?.Id != runId) run = (await processRuns.ListSupersededAsync(taskId, token)).SingleOrDefault(item => item.Id == runId);
        if (run is null || run.StageExecutions.All(execution => execution.Id != executionId)) return null;
        return TodoGraph.Domain.RuleReviews.StageRuleCheckPlan.ForExecution(run, executionId);
    }

    public async Task<ProcessSnapshot?> GetSwitchSnapshotAsync(Guid projectId, Guid projectTaskId, Guid expectedRunId,
        Guid targetProcessId, CancellationToken cancellationToken)
    {
        var task = await GetProjectTaskAsync(projectId, projectTaskId, cancellationToken);
        if (task is null) return null;
        var run = await AttachRunAsync(task, cancellationToken);
        if (run is null) return null;
        if (run.Id != expectedRunId) throw new InvalidOperationException("The current ProcessRun changed. Reload the task.");
        if (run.Snapshot.ProcessId == targetProcessId)
            throw new InvalidOperationException("Select a different Process. Use Update Process to refresh the current definition.");
        var definition = await processDefinitions.GetByIdAsync(targetProcessId, cancellationToken);
        if (definition?.IsDeleted == true) throw new InvalidOperationException("Процесс удалён из каталога. Выберите другой процесс.");
        return definition?.CaptureSnapshot();
    }

    public async Task<ProcessRunDto?> SwitchAsync(Guid projectId, Guid projectTaskId, Guid expectedRunId,
        ProcessSnapshot snapshot, CancellationToken cancellationToken)
    {
        var target = await processDefinitions.GetByIdAsync(snapshot.ProcessId, cancellationToken);
        if (target is null || target.IsDeleted)
            throw new InvalidOperationException("Процесс удалён из каталога. Выберите другой процесс.");
        var task = await GetProjectTaskAsync(projectId, projectTaskId, cancellationToken);
        if (task is null) return null;
        var previous = await AttachRunAsync(task, cancellationToken);
        if (previous is null) return null;
        if (previous.Id != expectedRunId) throw new InvalidOperationException("The current ProcessRun changed. Reload the task.");
        task.ChangeProcess(snapshot);
        var replacement = task.CurrentProcessRun!;
        await processRuns.ReplaceAsync(projectTaskId, previous.Id, replacement, cancellationToken);
        return ProcessRunDto.From(projectTaskId, task, replacement);
    }

    public async Task<ProcessRunDto?> RetryBlockedStageAsync(Guid projectId, Guid projectTaskId, CancellationToken cancellationToken)
    {
        var task = await GetProjectTaskAsync(projectId, projectTaskId, cancellationToken);
        if (task is null) return null;

        var run = await AttachRunAsync(task, cancellationToken);
        if (run is null) return null;

        run.RetryBlockedStage();
        await processRuns.SaveAsync(projectTaskId, run, cancellationToken);
        return ProcessRunDto.From(projectTaskId, task, run);
    }

    public async Task<ProcessRunDto?> RequestStageResultAsync(Guid projectId, Guid projectTaskId, Guid expectedRunId,
        Guid expectedExecutionId, int? expectedResumeLogSequence, CancellationToken cancellationToken)
    {
        var task = await GetProjectTaskAsync(projectId, projectTaskId, cancellationToken);
        if (task is null) return null;
        var run = await AttachRunAsync(task, cancellationToken);
        if (run is null) return null;
        if (run.Id != expectedRunId) throw new InvalidOperationException("Запуск процесса изменился. Обновите задачу.");
        run.RequestStageResult(expectedExecutionId, expectedResumeLogSequence);
        await processRuns.SaveAsync(projectTaskId, run, cancellationToken);
        return ProcessRunDto.From(projectTaskId, task, run);
    }

    public async Task<ProcessRunDto?> ChangeStageModelAsync(Guid projectId, Guid taskId, Guid expectedRunId,
        Guid executionId, int? expectedResumeLogSequence, string model, string? variant, CancellationToken cancellationToken)
    {
        var task = await GetProjectTaskAsync(projectId, taskId, cancellationToken);
        if (task is null) return null;
        var run = await AttachRunAsync(task, cancellationToken);
        if (run is null) return null;
        if (run.Id != expectedRunId) throw new InvalidOperationException("Запуск процесса изменился. Обновите задачу.");
        run.ChangeStageModel(executionId, expectedResumeLogSequence, model, variant);
        await processRuns.SaveAsync(taskId, run, cancellationToken);
        return ProcessRunDto.From(taskId, task, run);
    }

    public async Task<ProcessRunDto?> ApplyAvailableStageResultAsync(Guid projectId, Guid projectTaskId, Guid expectedRunId,
        Guid expectedExecutionId, int? expectedResumeLogSequence, ProcessStageResult result, CancellationToken cancellationToken)
    {
        var project = await projects.GetByIdAsync(projectId, cancellationToken);
        var task = await projects.GetWorkContextAsync(projectId, projectTaskId, cancellationToken);
        if (task is null) return null;
        var run = await AttachRunAsync(task, cancellationToken);
        if (run is null) return null;
        if (run.Id != expectedRunId || run.CurrentStageResumeLogSequence != expectedResumeLogSequence ||
            run.CurrentStageExecution?.OpenCodeChat is not { } chat || !run.ResumeRecoverableStageWait(expectedExecutionId, chat.SessionId))
            throw new InvalidOperationException("Состояние этапа изменилось. Обновите задачу перед проверкой итога.");
        try
        {
            task.CompleteCurrentProcessStage(result.WithoutUnchangedWorkingDirectory(
                run.DirectoryForExecution(expectedExecutionId, project!.FullPath)));
        }
        catch (TodoGraph.Domain.RuleReviews.RuleReviewPendingException) { throw; }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            run.BlockCurrentStage($"{ProcessRun.OpenCodeStageInvalidResultError} {exception.Message}");
        }
        await processRuns.SaveAsync(projectTaskId, run, cancellationToken);
        return ProcessRunDto.From(projectTaskId, task, run);
    }

    public async Task<ProcessRunDto?> SubmitStageResultAsync(
        Guid projectId,
        Guid projectTaskId,
        ProcessStageResult result,
        CancellationToken cancellationToken)
    {
        var project = await projects.GetByIdAsync(projectId, cancellationToken);
        var task = await projects.GetWorkContextAsync(projectId, projectTaskId, cancellationToken);
        if (task is null) return null;

        var run = await AttachRunAsync(task, cancellationToken);
        if (run is null) return null;

        task.CompleteCurrentProcessStage(run.CurrentStageExecutionId is { } executionId
            ? result.WithoutUnchangedWorkingDirectory(run.DirectoryForExecution(executionId, project!.FullPath)) : result);
        await processRuns.SaveAsync(projectTaskId, run, cancellationToken);
        return ProcessRunDto.From(projectTaskId, task, run);
    }

    public async Task<ProcessRunDto?> SetOpenCodeStageExecutionChatAsync(
        Guid projectId,
        Guid projectTaskId,
        Guid executionId,
        string sessionId,
        string chatUrl,
        CancellationToken cancellationToken)
    {
        var task = await GetProjectTaskAsync(projectId, projectTaskId, cancellationToken);
        if (task is null) return null;

        var run = await AttachRunAsync(task, cancellationToken);
        if (run is null) return null;

        run.SetOpenCodeChat(executionId, sessionId, chatUrl);
        await processRuns.SaveAsync(projectTaskId, run, cancellationToken);
        return ProcessRunDto.From(projectTaskId, task, run);
    }

    public async Task<ProcessRunDto?> SubmitUserResponseAsync(
        Guid projectId,
        Guid projectTaskId,
        string response,
        CancellationToken cancellationToken)
    {
        var task = await GetProjectTaskAsync(projectId, projectTaskId, cancellationToken);
        if (task is null) return null;

        var run = await AttachRunAsync(task, cancellationToken);
        if (run is null) return null;

        task.SubmitProcessUserResponse(response);
        await processRuns.SaveAsync(projectTaskId, run, cancellationToken);
        return ProcessRunDto.From(projectTaskId, task, run);
    }

    public async Task<ProcessRunDto?> ResumeAsync(Guid projectId, Guid projectTaskId, Guid expectedRunId,
        int expectedStopLogSequence, CancellationToken cancellationToken)
    {
        var task = await GetProjectTaskAsync(projectId, projectTaskId, cancellationToken);
        if (task is null) return null;
        if (task.IsArchived) throw new InvalidOperationException("Перед возобновлением восстановите задачу из архива.");
        var run = await AttachRunAsync(task, cancellationToken);
        if (run is null) return null;
        if (run.Id != expectedRunId || run.TaskLog.Count != expectedStopLogSequence)
            throw new InvalidOperationException("Запуск процесса изменился. Обновите задачу перед возобновлением.");
        run.ResumeStopped();
        await processRuns.SaveResumedAsync(projectTaskId, run, expectedStopLogSequence, cancellationToken);
        return ProcessRunDto.From(projectTaskId, task, run);
    }

    public async Task<ProcessRunStopTarget?> RequestStopAsync(
        Guid projectId, Guid projectTaskId, CancellationToken cancellationToken)
    {
        var project = await projects.GetByIdAsync(projectId, cancellationToken);
        var task = await projects.GetWorkContextAsync(projectId, projectTaskId, cancellationToken);
        if (task is null) return null;
        var run = await AttachRunAsync(task, cancellationToken);
        if (run is null) return null;

        run.RequestStop();
        await processRuns.SaveAsync(projectTaskId, run, cancellationToken);
        return new ProcessRunStopTarget(ProcessRunDto.From(projectTaskId, task, run),
            run.CurrentStageExecution?.OpenCodeChat?.SessionId,
            run.CurrentStageExecutionId is { } executionId ? run.DirectoryForExecution(executionId, project!.FullPath) : run.WorkingDirectory ?? task.WorktreePath ?? project!.FullPath);
    }

    public async Task<ProcessRunDto?> RecordStopResultAsync(
        Guid projectId, Guid projectTaskId, string? error, CancellationToken cancellationToken)
    {
        var task = await GetProjectTaskAsync(projectId, projectTaskId, cancellationToken);
        if (task is null) return null;
        var run = await AttachRunAsync(task, cancellationToken);
        if (run is null) return null;
        run.RecordStopResult(error);
        await processRuns.SaveAsync(projectTaskId, run, cancellationToken);
        return ProcessRunDto.From(projectTaskId, task, run);
    }

    public async Task<ProcessRunDto?> RequestUserPromptReformulationAsync(
        Guid projectId,
        Guid projectTaskId,
        CancellationToken cancellationToken)
    {
        var task = await GetProjectTaskAsync(projectId, projectTaskId, cancellationToken);
        if (task is null) return null;

        var run = await AttachRunAsync(task, cancellationToken);
        if (run is null) return null;

        run.RequestUserPromptReformulation();
        await processRuns.SaveAsync(projectTaskId, run, cancellationToken);
        return ProcessRunDto.From(projectTaskId, task, run);
    }

    public async Task<ProcessRunDto?> ResumeGitLabReviewAsync(
        Guid projectId,
        Guid projectTaskId,
        string discussionId,
        int throughSequence,
        Guid commentArtifactId,
        IReadOnlyList<string> reviewerCommentContext,
        CancellationToken cancellationToken)
    {
        var task = await GetProjectTaskAsync(projectId, projectTaskId, cancellationToken);
        if (task is null) return null;

        var run = await AttachRunAsync(task, cancellationToken);
        if (run is null) return null;

        run.ResumeFromGitLabReview(discussionId, throughSequence, commentArtifactId, reviewerCommentContext);
        await processRuns.SaveAsync(projectTaskId, run, cancellationToken);
        return ProcessRunDto.From(projectTaskId, task, run);
    }

    public async Task SyncGitLabReviewCommentArtifactsAsync(
        Guid projectId,
        Guid projectTaskId,
        IReadOnlyList<GitLabReviewThreadDto> discussions,
        CancellationToken cancellationToken)
    {
        var task = await GetProjectTaskAsync(projectId, projectTaskId, cancellationToken);
        if (task is null) throw new KeyNotFoundException("The ProjectTask was not found.");
        var run = await AttachRunAsync(task, cancellationToken)
            ?? throw new InvalidOperationException("A GitLab review comment requires an active ProcessRun.");
        var initialCount = run.Artifacts.Count;
        foreach (var comment in discussions
                     .SelectMany(discussion => discussion.Log.Select(entry => (discussion.DiscussionId, Entry: entry)))
                     .Where(item => item.Entry.Kind == GitLabReviewEntryKind.ReviewerComment && item.Entry.GitLabNoteId is not null))
        {
            run.AddGitLabReviewCommentArtifact(
                comment.DiscussionId,
                comment.Entry.GitLabNoteId!,
                comment.Entry.AuthorUserId,
                comment.Entry.Text,
                comment.Entry.OccurredAt);
        }
        if (run.Artifacts.Count != initialCount)
            await processRuns.SaveAsync(projectTaskId, run, cancellationToken);
    }

    public async Task<Guid> GetGitLabReviewCommentArtifactIdAsync(
        Guid projectTaskId,
        string noteId,
        CancellationToken cancellationToken)
    {
        var run = await processRuns.GetForProjectTaskAsync(projectTaskId, cancellationToken)
            ?? throw new InvalidOperationException("A GitLab review comment requires an active ProcessRun.");
        return run.GetGitLabReviewCommentArtifact(noteId)?.Id
            ?? throw new InvalidOperationException("The GitLab review comment has no ProcessArtifact.");
    }

    public async Task CompleteCurrentGitLabReviewCommentAsync(
        Guid projectTaskId,
        string decision,
        CancellationToken cancellationToken)
    {
        var run = await processRuns.GetForProjectTaskAsync(projectTaskId, cancellationToken)
            ?? throw new InvalidOperationException("The ProjectTask has no ProcessRun.");
        if (run.CurrentArtifactId is null) return;
        run.CompleteCurrentGitLabReviewComment(decision, DateTimeOffset.UtcNow);
        await processRuns.SaveAsync(projectTaskId, run, cancellationToken);
    }

    public async Task ClearCurrentGitLabReviewCommentAsync(
        Guid projectTaskId,
        CancellationToken cancellationToken)
    {
        var run = await processRuns.GetForProjectTaskAsync(projectTaskId, cancellationToken)
            ?? throw new InvalidOperationException("The ProjectTask has no ProcessRun.");
        if (run.CurrentArtifactId is null) return;
        run.ClearCurrentArtifactAfterGitLabUpdate();
        await processRuns.SaveAsync(projectTaskId, run, cancellationToken);
    }

    public async Task<ProcessRunDto?> CompleteGitLabReviewAsync(
        Guid projectId,
        Guid projectTaskId,
        CancellationToken cancellationToken)
    {
        var task = await GetProjectTaskAsync(projectId, projectTaskId, cancellationToken);
        if (task is null) return null;

        var run = await AttachRunAsync(task, cancellationToken);
        if (run is null) return null;
        var review = await gitLabReviews.GetAsync(projectTaskId, cancellationToken);
        if (review?.IsComplete != true)
            throw new InvalidOperationException("The GitLab review completion conditions are not met.");

        run.CompleteGitLabReview();
        await processRuns.SaveAsync(projectTaskId, run, cancellationToken);
        return ProcessRunDto.From(projectTaskId, task, run);
    }

    private async Task<Process?> GetRefreshDefinitionAsync(Guid processId, CancellationToken cancellationToken)
    {
        // Read untracked catalog state: an AI assessment may outlive concurrent catalog edits.
        var catalog = await processDefinitions.ListAsync(cancellationToken);
        return catalog.SingleOrDefault(process => process.Id == processId)
            ?? catalog.SingleOrDefault(process => process.IsBuiltInDefault);
    }

    private Task<IProcessWorkContext?> GetProjectTaskAsync(Guid projectId, Guid projectTaskId, CancellationToken cancellationToken) =>
        projects.GetWorkContextAsync(projectId, projectTaskId, cancellationToken);

    private async Task<ProcessRun?> AttachRunAsync(IProcessWorkContext task, CancellationToken cancellationToken)
    {
        var run = await processRuns.GetForProjectTaskAsync(task.Id, cancellationToken);
        if (run is not null) task.RestoreProcessRun(run);
        return run;
    }
}

public sealed record ProcessRunStopTarget(ProcessRunDto Run, string? SessionId, string ProjectDirectory);
