using System.Collections.ObjectModel;
using Common.Domain;
using TodoGraph.Domain.Projects;

namespace TodoGraph.Domain.Processes;

/// <summary>A single immutable-definition process run; its owner may be a worktree or a legacy task.</summary>
public sealed partial class ProcessRun : BaseEntity
{
    public const string OpenCodeStageRequestTimedOutError = "The OpenCode Stage request timed out.";
    public const string OpenCodeStagePromptIncompleteError = "OpenCode left an incomplete Stage prompt after restart; it was not retried.";
    public const string OpenCodeStageExecutionFailedError = "OpenCode could not complete the Stage execution.";
    public const string OpenCodeStageInvalidResultError = "OpenCode returned an invalid Stage result.";
    public const string OpenCodeStageModelUnavailableError = "Модель этапа недоступна в текущем подключении OpenCode.";
    public const string OpenCodeStageIdleWithoutResultError = "В чате OpenCode нет итогового ответа, активной работы или запроса пользователю. Ошибка чата не обнаружена; исходный чат автоматически проверяется повторно.";
    public const string OpenCodeStageAutoContinuationIdleError = "Автоматическое продолжение уже отправлено в исходный чат, но итог пока не получен. Чат проверяется повторно; можно запросить итог вручную.";
    public const string OpenCodeStageConnectionUnavailableError = "Нет связи с OpenCode; состояние чата неизвестно. Это не подтверждённая ошибка чата. Связь и ответ в исходном чате автоматически проверяются повторно.";
    public const string OpenCodeStageTransportRestartError = "Ошибка в чате OpenCode: provider.transport: WebSocket closed with code 1012";

    private readonly Dictionary<Guid, int> backwardLinkRepeatCounts = [];
    private readonly List<ProcessRunStageExecution> stageExecutions = [];
    private readonly List<ProcessRunLogEntry> taskLog = [];
    private readonly List<ProcessArtifact> artifacts = [];

    private ProcessRun(Guid id, ProcessSnapshot snapshot)
        : this(id, snapshot, snapshot.Blocks.Single(block => block.Stages.Any(stage => stage.StageId == snapshot.StartStageId)).BlockId, snapshot.StartStageId)
    {
    }

    private ProcessRun(Guid id, ProcessSnapshot snapshot, Guid initialBlockId, Guid initialStageId)
        : base(id)
    {
        Snapshot = snapshot;
        CurrentBlockId = initialBlockId;
        CurrentStageId = initialStageId;
        CurrentStageExecutionId = CreateStageExecution(CurrentBlockId.Value, CurrentStageId.Value).Id;
    }

    public ProcessSnapshot Snapshot { get; private set; }
    public ProcessRunStatus Status { get; private set; } = ProcessRunStatus.Running;
    public Guid? CurrentBlockId { get; private set; }
    public Guid? CurrentStageId { get; private set; }
    public Guid? CurrentStageExecutionId { get; private set; }
    public string? CurrentUserPrompt { get; private set; }
    public string? PendingUserResponse { get; private set; }
    public ProcessRunLogEntry? PendingUserPromptReformulation =>
        Status == ProcessRunStatus.Running && taskLog.LastOrDefault() is
            { Kind: ProcessRunLogEntryKind.UserPromptReformulationRequested } entry &&
        entry.StageExecutionId == CurrentStageExecutionId ? entry : null;
    public string? Error { get; private set; }
    public string? CurrentGitLabDiscussionId { get; private set; }
    public int? CurrentGitLabDiscussionThroughSequence { get; private set; }
    public Guid? CurrentArtifactId { get; private set; }
    public string? GitLabReviewDecisionText
    {
        get
        {
            if (CurrentGitLabDiscussionId is null) return null;
            var roleByHash = Snapshot.StageSnapshots.ToDictionary(stage => stage.Hash, stage => stage.Role, StringComparer.Ordinal);
            var stageIds = Snapshot.Blocks.SelectMany(block => block.Stages.Select(stage =>
                (stage.StageId, Role: roleByHash[stage.StageHash]))).ToArray();
            var fixStageId = stageIds.Single(stage => stage.Role == ProcessStageRole.GitLabReviewFix).StageId;
            var commitStageId = stageIds.Single(stage => stage.Role == ProcessStageRole.GitLabReviewCommit).StageId;
            var fixExecution = stageExecutions.Where(execution => execution.StageId == fixStageId)
                .OrderByDescending(execution => execution.Sequence).FirstOrDefault();
            var commitExecution = stageExecutions.Where(execution => execution.StageId == commitStageId)
                .OrderByDescending(execution => execution.Sequence).FirstOrDefault();
            var fixConclusion = fixExecution is null ? null : taskLog.LastOrDefault(entry =>
                entry.StageExecutionId == fixExecution.Id && entry.Kind == ProcessRunLogEntryKind.StageConclusion)?.Text;
            var commitConclusion = commitExecution is null ? null : taskLog.LastOrDefault(entry =>
                entry.StageExecutionId == commitExecution.Id && entry.Kind == ProcessRunLogEntryKind.StageConclusion)?.Text;
            return string.IsNullOrWhiteSpace(fixConclusion) || string.IsNullOrWhiteSpace(commitConclusion)
                ? null
                : $"Исправления OpenCode: {fixConclusion}\nЛокальный commit: {commitConclusion}";
        }
    }
    public IReadOnlyList<ProcessRunStageExecution> StageExecutions => Array.AsReadOnly(stageExecutions.ToArray());
    public IReadOnlyList<ProcessRunLogEntry> TaskLog => Array.AsReadOnly(taskLog.ToArray());
    public IReadOnlyList<ProcessArtifact> Artifacts => Array.AsReadOnly(artifacts.ToArray());
    private string? workspaceDirectory;
    public string? WorkingDirectory => DirectoryArtifacts().LastOrDefault() is { } artifact ? ArtifactDirectory(artifact) : workspaceDirectory;

    public void BindWorkspaceDirectory(string directory)
    {
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        bool Matches(string value) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(value)).Equals(root,
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        if (workspaceDirectory is not null && !Matches(workspaceDirectory) || DirectoryArtifacts().Any(artifact => !Matches(ArtifactDirectory(artifact))))
            throw new InvalidOperationException("Запуск worktree не может сменить принадлежащий ему каталог.");
        workspaceDirectory = root;
    }

    public string DirectoryForExecution(Guid executionId, string projectDirectory)
    {
        var sequence = stageExecutions.Single(execution => execution.Id == executionId).Sequence;
        var artifact = DirectoryArtifacts().LastOrDefault(item =>
            item.IsInherited || stageExecutions.Single(execution => execution.Id == item.StageExecutionId).Sequence < sequence);
        return artifact is null ? workspaceDirectory ?? projectDirectory : ArtifactDirectory(artifact);
    }

    private IEnumerable<ProcessArtifact> DirectoryArtifacts() => artifacts
        .Where(artifact => artifact.Kind is ProcessArtifactKind.WorkingDirectory or ProcessArtifactKind.Worktree)
        .OrderBy(artifact => artifact.IsInherited ? 0 : stageExecutions.Single(execution => execution.Id == artifact.StageExecutionId).Sequence)
        .ThenBy(artifact => artifact.CreatedAt);

    private static string ArtifactDirectory(ProcessArtifact artifact)
    {
        if (artifact.Kind == ProcessArtifactKind.WorkingDirectory) return artifact.Content;
        using var document = System.Text.Json.JsonDocument.Parse(artifact.Content);
        return document.RootElement.GetProperty("path").GetString()!;
    }
    public string? WorktreePath
    {
        get
        {
            var worktree = artifacts.LastOrDefault(artifact => artifact.Kind == ProcessArtifactKind.Worktree);
            if (worktree is null) return null;
            using var document = System.Text.Json.JsonDocument.Parse(worktree.Content);
            return document.RootElement.GetProperty("path").GetString();
        }
    }
    public ProcessArtifact? CurrentArtifact => CurrentArtifactId is { } artifactId
        ? artifacts.SingleOrDefault(artifact => artifact.Id == artifactId)
        : null;
    public ProcessRunStageExecution? CurrentStageExecution =>
        CurrentStageExecutionId is { } executionId
            ? stageExecutions.SingleOrDefault(execution => execution.Id == executionId)
            : null;
    public ProcessStageSnapshot? CurrentStageSnapshot =>
        CurrentBlockId is not null && CurrentStageId is not null
            ? ResolveCurrentStage(allowNoExecution: Status is ProcessRunStatus.WaitingForGitLabReview or ProcessRunStatus.Stopping or ProcessRunStatus.Stopped).Stage
            : null;
    public IReadOnlyDictionary<Guid, int> BackwardLinkRepeatCounts =>
        new ReadOnlyDictionary<Guid, int>(new Dictionary<Guid, int>(backwardLinkRepeatCounts));

    internal static ProcessRun Start(ProcessSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.Blocks.Count == 0 || snapshot.Blocks[0].Stages.Count == 0)
            throw new ArgumentException("A ProcessRun requires at least one block and stage.", nameof(snapshot));

        return new ProcessRun(Guid.NewGuid(), snapshot);
    }

    internal ProcessRun Refresh(ProcessSnapshot snapshot, Guid stageId, string explanation)
    {
        var block = snapshot.Blocks.SingleOrDefault(item => item.Stages.Any(stage => stage.StageId == stageId))
            ?? throw new ArgumentException("The selected continuation Stage does not belong to the new Process.", nameof(stageId));
        explanation = RequiredLogText(explanation, nameof(explanation));
        var replacement = new ProcessRun(Guid.NewGuid(), snapshot, block.BlockId, stageId);
        var ids = artifacts.ToDictionary(item => item.Id, _ => Guid.NewGuid());
        foreach (var artifact in artifacts)
            replacement.artifacts.Add(artifact.CopyForRefresh(ids[artifact.Id], Id, replacement.CurrentStageExecutionId!.Value,
                artifact.SourceArtifactId is { } source ? ids[source] : null));
        replacement.AddTaskLog(replacement.CurrentStageExecution!, ProcessRunLogEntryKind.ProcessRefreshed,
            explanation + "\n\nПрежние документы и рабочая директория перенесены. Обновление не является одобрением результата " +
            "или ответом на неотвеченный вопрос. Используй актуальные ID документов нового запуска; не повторяй выполненную работу.");
        return replacement;
    }

    public static ProcessRun Rehydrate(
        Guid id,
        ProcessSnapshot snapshot,
        ProcessRunStatus status,
        Guid? currentBlockId,
        Guid? currentStageId,
        string? currentUserPrompt,
        string? pendingUserResponse,
        string? error,
        IReadOnlyDictionary<Guid, int> repeatCounts,
        IReadOnlyList<ProcessRunLogEntry> taskLog,
        IReadOnlyList<ProcessRunStageExecution> stageExecutions,
        Guid? currentStageExecutionId,
        string? currentGitLabDiscussionId = null,
        int? currentGitLabDiscussionThroughSequence = null,
        IReadOnlyList<ProcessArtifact>? artifacts = null,
        Guid? currentArtifactId = null,
        Guid? pendingInteractionId = null,
        SubmittedStageAction? lastUserAction = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(repeatCounts);
        ArgumentNullException.ThrowIfNull(stageExecutions);
        ArgumentNullException.ThrowIfNull(taskLog);
        if (!Enum.IsDefined(status))
            throw new ArgumentOutOfRangeException(nameof(status));
        if (status is ProcessRunStatus.Running or ProcessRunStatus.WaitingForUser or ProcessRunStatus.WaitingForGitLabReview)
        {
            if (!currentBlockId.HasValue || !currentStageId.HasValue)
                throw new ArgumentException("An active ProcessRun must have a current block and stage.");
        }
        if (status is ProcessRunStatus.WaitingForUser && string.IsNullOrWhiteSpace(currentUserPrompt))
            throw new ArgumentException("A waiting ProcessRun must have a user prompt.", nameof(currentUserPrompt));
        // Superseded keeps the former question as historical evidence, not an active Inbox request.
        if (status is not (ProcessRunStatus.WaitingForUser or ProcessRunStatus.Superseded) && currentUserPrompt is not null)
            throw new ArgumentException("Only a waiting or historical superseded ProcessRun may retain a user prompt.", nameof(currentUserPrompt));
        if (status == ProcessRunStatus.Blocked && string.IsNullOrWhiteSpace(error))
            throw new ArgumentException("A blocked ProcessRun must have an error.", nameof(error));

        var run = new ProcessRun(id, snapshot)
        {
            Status = status,
            CurrentBlockId = currentBlockId,
            CurrentStageId = currentStageId,
            CurrentUserPrompt = currentUserPrompt,
            PendingUserResponse = pendingUserResponse,
            Error = error,
            CurrentGitLabDiscussionId = currentGitLabDiscussionId,
            CurrentGitLabDiscussionThroughSequence = currentGitLabDiscussionThroughSequence,
            CurrentArtifactId = currentArtifactId,
            PendingInteractionId = pendingInteractionId,
            LastUserAction = lastUserAction,
        };
        run.stageExecutions.Clear();
        run.taskLog.Clear();
        foreach (var (stageId, count) in repeatCounts)
        {
            if (count <= 0) throw new ArgumentException("Repeat counts must be positive.", nameof(repeatCounts));
            var stageReference = snapshot.Blocks
                .SelectMany(block => block.Stages)
                .SingleOrDefault(reference => reference.StageId == stageId)
                ?? throw new ArgumentException("A repeat counter references a stage outside the snapshot.", nameof(repeatCounts));
            var stageSnapshot = snapshot.StageSnapshots.Single(item => item.Hash == stageReference.StageHash);
            if (stageSnapshot.BackwardLink is null || count > stageSnapshot.BackwardLink.MaxRepeats)
                throw new ArgumentException("A repeat counter exceeds its backward-link limit.", nameof(repeatCounts));
            run.backwardLinkRepeatCounts.Add(stageId, count);
        }

        var stageReferences = snapshot.Blocks
            .SelectMany(block => block.Stages.Select(stage => (block.BlockId, stage.StageId)))
            .ToDictionary(item => item.StageId, item => item.BlockId);
        var executionIds = new HashSet<Guid>();
        var executionSequences = new HashSet<int>();
        var executionsByStage = new HashSet<(Guid StageId, int ExecutionNumber)>();
        var sessionIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var execution in stageExecutions.OrderBy(item => item.Sequence))
        {
            if (!stageReferences.TryGetValue(execution.StageId, out var blockId) || blockId != execution.BlockId)
                throw new ArgumentException("A Stage execution references a Stage outside the ProcessRun snapshot.", nameof(stageExecutions));
            if (execution.Id == Guid.Empty || execution.Sequence <= 0 || execution.ExecutionNumber <= 0 ||
                !executionIds.Add(execution.Id) || !executionSequences.Add(execution.Sequence) ||
                !executionsByStage.Add((execution.StageId, execution.ExecutionNumber)))
                throw new ArgumentException("Stage execution IDs, sequences, and per-Stage execution numbers must be unique and positive.", nameof(stageExecutions));
            if (execution.OpenCodeChat is { } chat && !sessionIds.Add(chat.SessionId))
                throw new ArgumentException("OpenCode session IDs must be unique within a ProcessRun.", nameof(stageExecutions));
            run.stageExecutions.Add(execution);
        }
        if (executionSequences.Order().Where((sequence, index) => sequence != index + 1).Any())
            throw new ArgumentException("Stage execution sequences must be contiguous and start at 1.", nameof(stageExecutions));

        foreach (var group in stageExecutions.GroupBy(execution => execution.StageId))
        {
            var numbers = group.Select(execution => execution.ExecutionNumber).Order().ToArray();
            if (numbers.Where((number, index) => number != index + 1).Any())
                throw new ArgumentException("Per-Stage execution numbers must be contiguous and start at 1.", nameof(stageExecutions));
        }

        if (status != ProcessRunStatus.WaitingForGitLabReview && stageExecutions.Count == 0 &&
            currentBlockId is { } legacyBlockId && currentStageId is { } legacyStageId)
        {
            run.CurrentStageExecutionId = run.CreateStageExecution(legacyBlockId, legacyStageId).Id;
        }
        else
        {
            run.CurrentStageExecutionId = currentStageExecutionId;
        }

        var expectedSequence = 1;
        foreach (var entry in taskLog.OrderBy(item => item.Sequence))
        {
            if (entry.Sequence != expectedSequence++ || !Enum.IsDefined(entry.Kind) || string.IsNullOrWhiteSpace(entry.Text) ||
                !run.stageExecutions.Any(execution => execution.Id == entry.StageExecutionId &&
                    execution.StageId == entry.StageId && execution.ExecutionNumber == entry.ExecutionNumber))
                throw new ArgumentException("The ProcessRun task log is invalid or references a missing Stage execution.", nameof(taskLog));
            run.taskLog.Add(entry);
        }

        var artifactIds = new HashSet<Guid>();
        var artifactSourceIds = new HashSet<(ProcessArtifactKind Kind, string? SourceSystem, string? SourceId)>();
        foreach (var artifact in artifacts ?? Array.Empty<ProcessArtifact>())
        {
            if (artifact.Id == Guid.Empty || !artifactIds.Add(artifact.Id) || !Enum.IsDefined(artifact.Kind) || !Enum.IsDefined(artifact.Status))
                throw new ArgumentException("ProcessArtifact IDs and values must be valid and unique.", nameof(artifacts));
            if (artifact.StageExecutionId is { } executionId && !executionIds.Contains(executionId))
                throw new ArgumentException("A ProcessArtifact references a missing Stage execution.", nameof(artifacts));
            if (artifact.SourceArtifactId is { } sourceArtifactId && !artifactIds.Contains(sourceArtifactId))
                throw new ArgumentException("A ProcessArtifact references a missing or later source artifact.", nameof(artifacts));
            if (artifact.SourceId is not null && !artifactSourceIds.Add((artifact.Kind, artifact.SourceSystem, artifact.SourceId)))
                throw new ArgumentException("External source artifacts must be unique within a ProcessRun.", nameof(artifacts));
            run.artifacts.Add(artifact);
        }
        run.ValidateDocumentPurposes();
        foreach (var artifact in run.artifacts.Where(item => item.Kind == ProcessArtifactKind.GitLabReviewDecision))
        {
            if (run.artifacts.SingleOrDefault(item => item.Id == artifact.SourceArtifactId)?.Kind != ProcessArtifactKind.GitLabReviewComment)
                throw new ArgumentException("A GitLab review decision must reference a comment artifact in the same ProcessRun.", nameof(artifacts));
        }
        foreach (var artifact in run.artifacts.Where(item => item.Kind == ProcessArtifactKind.Markdown && item.SourceArtifactId is not null))
            if (run.artifacts.Single(item => item.Id == artifact.SourceArtifactId).Kind != ProcessArtifactKind.Markdown)
                throw new ArgumentException("A Markdown revision must reference another Markdown artifact.", nameof(artifacts));
        if (currentArtifactId is { } activeArtifactId &&
            run.artifacts.SingleOrDefault(item => item.Id == activeArtifactId) is not { Kind: ProcessArtifactKind.GitLabReviewComment, Status: ProcessArtifactStatus.Processing or ProcessArtifactStatus.Processed or ProcessArtifactStatus.Error })
            throw new ArgumentException("The current artifact must be a processing GitLab comment.", nameof(currentArtifactId));
        if (currentArtifactId is not null && currentGitLabDiscussionId is null)
            throw new ArgumentException("A current GitLab comment artifact requires its discussion ID.", nameof(currentArtifactId));

        if (run.CurrentStageExecutionId is { } activeExecutionId)
        {
            var activeExecution = run.stageExecutions.SingleOrDefault(execution => execution.Id == activeExecutionId)
                ?? throw new ArgumentException("The current Stage execution is missing.", nameof(currentStageExecutionId));
            if (activeExecution.BlockId != currentBlockId || activeExecution.StageId != currentStageId)
                throw new ArgumentException("The current Stage execution does not match the current Stage.", nameof(currentStageExecutionId));
        }
        else if (status is ProcessRunStatus.Running or ProcessRunStatus.WaitingForUser)
        {
            throw new ArgumentException("An active ProcessRun must have a current Stage execution.", nameof(currentStageExecutionId));
        }

        if (status == ProcessRunStatus.WaitingForGitLabReview)
        {
            if (currentStageExecutionId is not null || run.ResolveCurrentStage(allowNoExecution: true).Stage.Role != ProcessStageRole.GitLabReviewFix)
                throw new ArgumentException("A GitLab-review wait must point to the review-fix Stage without an active execution.", nameof(currentStageExecutionId));
            if (pendingUserResponse is not null)
                throw new ArgumentException("A GitLab-review wait cannot contain a pending user response.", nameof(pendingUserResponse));
        }
        if ((currentGitLabDiscussionId is null) != (currentGitLabDiscussionThroughSequence is null) ||
            currentGitLabDiscussionThroughSequence is <= 0)
            throw new ArgumentException("A current GitLab discussion requires a positive processed-through sequence.", nameof(currentGitLabDiscussionThroughSequence));

        run.ValidatePromptHistory();
        return run;
    }

    public ProcessRunStageExecution SetOpenCodeChat(Guid stageExecutionId, string sessionId, string chatUrl)
    {
        var chat = OpenCodeChatReference.Create(sessionId, chatUrl);
        var index = stageExecutions.FindIndex(execution => execution.Id == stageExecutionId);
        if (index < 0) throw new ArgumentException("The Stage execution does not belong to this ProcessRun.", nameof(stageExecutionId));
        var existing = stageExecutions[index];
        if (existing.OpenCodeChat is not null && existing.OpenCodeChat != chat)
            throw new InvalidOperationException("The Stage execution already has a different OpenCode chat.");
        if (stageExecutions.Any(execution => execution.Id != stageExecutionId && execution.OpenCodeChat?.SessionId == chat.SessionId))
            throw new ArgumentException("The OpenCode session ID is already used by another Stage execution.", nameof(sessionId));

        stageExecutions[index] = existing with { OpenCodeChat = chat };
        return stageExecutions[index];
    }

    /// <summary>Refresh independently persisted timing without changing execution state.</summary>
    public void RestoreStageTiming(Guid executionId, ProcessStageTiming? timing)
    {
        var index = stageExecutions.FindIndex(execution => execution.Id == executionId);
        if (index < 0) throw new ArgumentException("The Stage execution does not belong to this ProcessRun.", nameof(executionId));
        stageExecutions[index] = stageExecutions[index] with { Timing = timing };
    }

    public ProcessArtifact AddGitLabReviewCommentArtifact(
        string discussionId,
        string noteId,
        long? authorUserId,
        string text,
        DateTimeOffset occurredAt)
    {
        var existing = artifacts.SingleOrDefault(artifact =>
            artifact.Kind == ProcessArtifactKind.GitLabReviewComment &&
            artifact.SourceSystem == "GitLab" && artifact.SourceId == noteId);
        if (existing is not null)
        {
            if (existing.SourceGroupId != discussionId)
                throw new InvalidOperationException("The GitLab note ID is already associated with a different discussion.");
            return existing;
        }

        var artifact = ProcessArtifact.CreateGitLabReviewComment(discussionId, noteId, authorUserId, text, occurredAt);
        artifacts.Add(artifact);
        return artifact;
    }

    public ProcessArtifact? GetGitLabReviewCommentArtifact(string noteId) => artifacts.SingleOrDefault(artifact =>
        artifact.Kind == ProcessArtifactKind.GitLabReviewComment &&
        artifact.SourceSystem == "GitLab" && artifact.SourceId == noteId);

    public ProcessArtifact AddWorktreeArtifact(string worktreePath, string branchName, string parentBranch)
    {
        if (CurrentStageSnapshot?.Role != ProcessStageRole.WorktreeSetup || CurrentStageExecutionId is not { } executionId)
            throw new InvalidOperationException("A Worktree artifact can only be added by the Worktree setup Stage.");
        if (artifacts.Any(artifact => artifact.Kind == ProcessArtifactKind.Worktree))
            throw new InvalidOperationException("This ProcessRun already has a Worktree artifact.");
        var artifact = ProcessArtifact.CreateWorktree(executionId, worktreePath, branchName, parentBranch, DateTimeOffset.UtcNow);
        artifacts.Add(artifact);
        return artifact;
    }

    public ProcessArtifact? CompleteCurrentGitLabReviewComment(string decision, DateTimeOffset completedAt)
    {
        if (CurrentArtifactId is not { } artifactId) return null;
        var comment = artifacts.Single(artifact => artifact.Id == artifactId);
        if (comment.Status == ProcessArtifactStatus.Processed)
        {
            if (!artifacts.Any(artifact => artifact.Kind == ProcessArtifactKind.GitLabReviewDecision && artifact.SourceArtifactId == comment.Id))
                throw new InvalidOperationException("A processed GitLab comment has no decision artifact.");
            return comment;
        }
        if (comment.Status != ProcessArtifactStatus.Processing)
            throw new InvalidOperationException("The current GitLab comment is not being processed.");

        var execution = stageExecutions.OrderByDescending(item => item.Sequence).FirstOrDefault()
            ?? throw new InvalidOperationException("The GitLab comment has no Stage execution to record its decision.");
        if (string.IsNullOrWhiteSpace(decision))
            throw new ArgumentException("A decision for the GitLab comment is required.", nameof(decision));

        comment.MarkProcessed(completedAt);
        artifacts.Add(ProcessArtifact.CreateDecision(comment.Id, execution.Id, decision.Trim(), completedAt));
        return comment;
    }

    public void ClearCurrentArtifactAfterGitLabUpdate()
    {
        if (CurrentArtifactId is { } artifactId &&
            artifacts.Single(artifact => artifact.Id == artifactId).Status != ProcessArtifactStatus.Processed)
            throw new InvalidOperationException("The current GitLab comment must be processed before it can be cleared.");
        CurrentArtifactId = null;
    }

    public void MarkCurrentArtifactError(DateTimeOffset occurredAt)
    {
        if (CurrentArtifactId is not { } artifactId) return;
        artifacts.Single(artifact => artifact.Id == artifactId).MarkError(occurredAt);
    }

    public void BlockCurrentStage(string error)
    {
        if (Status != ProcessRunStatus.Running)
            throw new InvalidOperationException("Only a running ProcessRun can be blocked by a Stage error.");

        Error = RequiredLogText(error, nameof(error));
        CurrentUserPrompt = null;
        PendingUserResponse = null;
        Status = ProcessRunStatus.Blocked;
    }

    public ProcessRunStageExecution RetryBlockedStage()
    {
        if (Status != ProcessRunStatus.Blocked)
            throw new InvalidOperationException("Only a blocked ProcessRun can retry its current Stage.");
        if (CurrentBlockId is not { } blockId || CurrentStageId is not { } stageId)
            throw new InvalidOperationException("The blocked ProcessRun has no current Stage to retry.");

        if (PendingAfterTransition is not null)
        {
            Error = null; Status = ProcessRunStatus.Running;
            AddTaskLog(CurrentStageExecution!, ProcessRunLogEntryKind.ProcessResumed,
                "Продолжить только оставшиеся инструкции после работы в исходном чате. Основная работа уже сохранена; маршрут не менять. Новых разрешений или одобрения не выдано.");
            return CurrentStageExecution!;
        }

        if (CurrentArtifactId is { } artifactId)
        {
            var artifact = artifacts.Single(item => item.Id == artifactId);
            if (artifact.Status == ProcessArtifactStatus.Error) artifact.PrepareForRetry();
        }

        Error = null;
        LastUserAction = null;
        PendingInteractionId = null;
        CurrentUserPrompt = null;
        PendingUserResponse = null;
        Status = ProcessRunStatus.Running;
        var arrival = CurrentStageArrival;
        var execution = CreateStageExecution(blockId, stageId);
        CurrentStageExecutionId = execution.Id;
        if (arrival is not null)
            AddTaskLog(execution, ProcessRunLogEntryKind.StageArrived, System.Text.Json.JsonSerializer.Serialize(arrival));
        if (CurrentArtifactId is { } currentArtifactId)
            artifacts.Single(item => item.Id == currentArtifactId).MarkProcessing(execution.Id);
        return execution;
    }

    public bool ResumeBlockedStageForOpenCodeWait(string sessionId) => CurrentStageExecutionId is { } executionId &&
        ResumeRecoverableStageWait(executionId, sessionId);

    public ProcessRunStageExecution ResumeFromGitLabReview(
        string discussionId,
        int throughSequence,
        Guid commentArtifactId,
        IReadOnlyList<string> reviewerCommentContext)
    {
        if (Status != ProcessRunStatus.WaitingForGitLabReview)
            throw new InvalidOperationException("The ProcessRun is not waiting for GitLab review.");
        if (string.IsNullOrWhiteSpace(discussionId))
            throw new ArgumentException("A GitLab discussion ID is required.", nameof(discussionId));
        if (throughSequence <= 0)
            throw new ArgumentOutOfRangeException(nameof(throughSequence));
        if (commentArtifactId == Guid.Empty || CurrentArtifactId is not null)
            throw new ArgumentException("A valid GitLab comment artifact is required to resume review.", nameof(commentArtifactId));
        ArgumentNullException.ThrowIfNull(reviewerCommentContext);
        if (reviewerCommentContext.Count != 1 || reviewerCommentContext.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("Exactly one non-empty reviewer comment is required to resume GitLab review.", nameof(reviewerCommentContext));
        var commentArtifact = artifacts.SingleOrDefault(artifact => artifact.Id == commentArtifactId)
            ?? throw new ArgumentException("The GitLab comment artifact does not belong to this ProcessRun.", nameof(commentArtifactId));
        if (commentArtifact.Kind != ProcessArtifactKind.GitLabReviewComment ||
            commentArtifact.SourceGroupId != discussionId || commentArtifact.Status != ProcessArtifactStatus.Pending)
            throw new InvalidOperationException("Only a pending comment from the current GitLab discussion can be processed.");

        var stage = ResolveCurrentStage(allowNoExecution: true);
        if (stage.Stage.Role != ProcessStageRole.GitLabReviewFix)
            throw new InvalidOperationException("The GitLab-review wait is not positioned at the review-fix Stage.");

        Status = ProcessRunStatus.Running;
        CurrentStageExecutionId = CreateStageExecution(stage.Block.BlockId, stage.StageReference.StageId).Id;
        CurrentGitLabDiscussionId = discussionId;
        CurrentGitLabDiscussionThroughSequence = throughSequence;
        CurrentArtifactId = commentArtifactId;
        commentArtifact.MarkProcessing(CurrentStageExecutionId.Value);
        var execution = GetCurrentStageExecution();
        foreach (var comment in reviewerCommentContext)
            AddTaskLog(execution, ProcessRunLogEntryKind.GitLabComment, comment.Trim());
        return execution;
    }

    public void CompleteGitLabReview()
    {
        if (Status != ProcessRunStatus.WaitingForGitLabReview)
            throw new InvalidOperationException("Only a ProcessRun waiting for GitLab review can be completed externally.");
        DemandRuleReview(null, true);
        Status = ProcessRunStatus.Completed;
        CurrentBlockId = null;
        CurrentStageId = null;
        CurrentStageExecutionId = null;
        CurrentGitLabDiscussionId = null;
        CurrentGitLabDiscussionThroughSequence = null;
        CurrentArtifactId = null;
    }

    public ProcessRunLogEntry EnsurePendingUserCommentLogged()
    {
        if (PendingUserResponse is null)
            throw new InvalidOperationException("The ProcessRun has no pending user response.");

        var execution = GetCurrentStageExecution();
        var existing = taskLog.LastOrDefault(entry => entry.StageExecutionId == execution.Id &&
            entry.Kind == ProcessRunLogEntryKind.UserComment && entry.Text == PendingUserResponse);
        if (existing is not null) return existing;

        AddTaskLog(execution, ProcessRunLogEntryKind.UserComment, PendingUserResponse);
        return taskLog[^1];
    }

    internal void CompleteCurrentStage(IProcessWorkContext task, ProcessStageResult result)
    {
        if (Status != ProcessRunStatus.Running)
            throw new InvalidOperationException("Only a running ProcessRun can complete a stage.");
        if (AfterInstructionsCompleted)
            throw new InvalidOperationException("Инструкции после работы уже сохранены. Переход завершает host без повторного вызова агента.");

        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(result.Artifacts);
        var current = ResolveCurrentStage();
        var prompt = result.UserPrompt is null ? null : RequiredPrompt(result.UserPrompt);
        var conclusion = RequiredLogText(result.Conclusion, nameof(result.Conclusion));
        var repeatReason = string.IsNullOrWhiteSpace(result.RepeatReason) ? null : RequiredLogText(result.RepeatReason, nameof(result.RepeatReason));
        var afterTransition = PendingAfterTransition;
        var manualReady = current.Stage.Workflow?.Selection == StageRouteSelection.Manual && prompt is null && afterTransition is null;
        var selectedTransition = ValidateStageDecision(current.Stage, result, prompt, repeatReason);
        if (!manualReady && prompt is null && repeatReason is null)
            DemandRuleReview(selectedTransition is null ? SequentialTarget(current.BlockIndex, current.StageIndex) : selectedTransition.TargetStageId,
                selectedTransition?.RequiresCompletion ?? true);
        if (repeatReason is not null && current.Stage.BackwardLink is null)
            throw new ArgumentException("A repeat reason requires a configured backward link.", nameof(result));
        if (repeatReason is not null && prompt is not null)
            throw new ArgumentException("A Stage cannot request user input and repeat simultaneously.", nameof(result));
        var hasTaskUpdate = result.Title is not null || result.Description is not null ||
            result.TaskNumber is not null || result.ParentBranch is not null || result.GitLabMergeRequestUrl is not null;
        var directoryArtifact = result.WorkingDirectory is null ? null
            : ProcessArtifact.CreateWorkingDirectory(current.Execution!.Id, result.WorkingDirectory, DateTimeOffset.UtcNow);
        if (directoryArtifact is not null && (prompt is not null || repeatReason is not null || result.Decision?.Passed == false))
            throw new ArgumentException("A working-directory handoff requires successful Stage completion without a user prompt or repeat.", nameof(result));
        ArgumentNullException.ThrowIfNull(result.Artifacts);
        var interactionId = prompt is null && !manualReady ? (Guid?)null : Guid.NewGuid();
        var publishedArtifacts = PrepareDocuments(current.Execution!.Id, result.Artifacts, interactionId);

        if (hasTaskUpdate)
            task.ApplyProcessUpdate(result.Title, result.Description, result.TaskNumber, result.ParentBranch, result.GitLabMergeRequestUrl);
        if (directoryArtifact is not null) artifacts.Add(directoryArtifact);
        artifacts.AddRange(publishedArtifacts);

        AddTaskLog(current.Execution!, ProcessRunLogEntryKind.StageConclusion, conclusion);
        if (result.Decision is { } assessment)
            AddTaskLog(current.Execution!, ProcessRunLogEntryKind.StageAssessment,
                current.Stage.Workflow?.Routing is not null
                    ? $"Условие связи: {(selectedTransition is null ? "выбор отложен до ответа пользователя" : selectedTransition.Condition ?? "безусловная связь")}\nРешение: {assessment.Reason}\nПереход: {DescribeStageTransition(current, prompt, selectedTransition, repeatReason)}"
                    : $"Условие: {current.Stage.CompletionCriteria ?? "отдельный критерий не задан"}\nПройдено: {assessment.Passed}\nРешение: {assessment.Reason}\nПереход: {DescribeStageTransition(current, prompt, selectedTransition, repeatReason)}");
        if (repeatReason is not null)
            AddTaskLog(current.Execution!, ProcessRunLogEntryKind.RepeatReason, repeatReason);

        CurrentUserPrompt = null;
        PendingUserResponse = null;
        if (manualReady) { BeginManualRouteWait(interactionId); return; }
        if (prompt is not null)
        {
            CurrentUserPrompt = prompt;
            PendingInteractionId = interactionId;
            LastUserAction = null;
            Status = ProcessRunStatus.WaitingForUser;
            return;
        }

        PendingInteractionId = null;
        if (selectedTransition is not null)
        {
            if (afterTransition is null && PrepareAfterInstructions(selectedTransition)) return;
            if (afterTransition is not null)
            {
                AddTaskLog(current.Execution!, ProcessRunLogEntryKind.StageAfterCompleted,
                    System.Text.Json.JsonSerializer.Serialize(new StageAfterSelection(selectedTransition.Id)));
                return; // Durable agent-completion receipt precedes host exit hooks; a failed hook must not replay agent work.
            }
            LastUserAction = null;
            FollowConfiguredRoute(current.Block.BlockId, selectedTransition);
            return;
        }
        LastUserAction = null;
        if (current.Stage.BackwardLink is { } backwardLink && repeatReason is not null)
        {
            var repeats = backwardLinkRepeatCounts.GetValueOrDefault(current.StageReference.StageId);
            if (repeats >= backwardLink.MaxRepeats)
            {
                Status = ProcessRunStatus.Blocked;
                Error = $"Stage {current.StageReference.StageId} exceeded its backward-link repeat limit of {backwardLink.MaxRepeats}.";
                return;
            }

            backwardLinkRepeatCounts[current.StageReference.StageId] = repeats + 1;
            CurrentBlockId = current.Block.BlockId;
            CurrentStageId = backwardLink.TargetStageId;
            CurrentStageExecutionId = CreateStageExecution(CurrentBlockId.Value, CurrentStageId.Value).Id;
            return;
        }

        AdvanceSequentially(current.BlockIndex, current.StageIndex);
    }

    public void RequestStop()
    {
        if (Status is ProcessRunStatus.Stopping or ProcessRunStatus.Stopped) return;
        if (Status is ProcessRunStatus.Completed or ProcessRunStatus.Superseded)
            throw new InvalidOperationException("A finished ProcessRun cannot be stopped.");

        AddTaskLog(CurrentStageExecution ?? stageExecutions.Last(), ProcessRunLogEntryKind.ProcessStopRequested,
            "Пользователь остановил процесс. Новые этапы и ответы агента больше не принимаются; текущая работа прерывается." +
            (CurrentUserPrompt is { } prompt ? $"\nНеотвеченный запрос перед остановкой:\n{prompt}" : ""));
        CurrentUserPrompt = null;
        PendingInteractionId = null;
        LastUserAction = null;
        PendingUserResponse = null;
        Error = null;
        Status = ProcessRunStatus.Stopping;
    }

    public void RecordStopResult(string? error)
    {
        if (Status == ProcessRunStatus.Stopped) return;
        if (Status != ProcessRunStatus.Stopping)
            throw new InvalidOperationException("Only a stopping ProcessRun can finish its stop request.");
        Error = error is null ? null : RequiredLogText(error, nameof(error));
        if (error is not null) return;

        AddTaskLog(CurrentStageExecution ?? stageExecutions.Last(), ProcessRunLogEntryKind.ProcessStopped,
            "Процесс остановлен. История, чаты и уже внесённые изменения сохранены.");
        Status = ProcessRunStatus.Stopped;
    }

    public void ResumeStopped()
    {
        if (Status != ProcessRunStatus.Stopped)
            throw new InvalidOperationException("Возобновить можно только остановленный процесс.");
        var current = ResolveCurrentStage(allowNoExecution: true);
        if (current.Execution is null && current.Stage.Role != ProcessStageRole.GitLabReviewFix)
            throw new InvalidOperationException("У остановленного процесса отсутствует текущее выполнение этапа.");

        if (current.Stage.Workflow?.Selection == StageRouteSelection.Manual && ManualRouteRequest is { } choice &&
            !taskLog.Any(entry => entry.StageExecutionId == CurrentStageExecutionId && entry.Sequence > choice.Sequence && entry.Kind == ProcessRunLogEntryKind.ManualRouteSelected))
        {
            AddTaskLog(current.Execution!, ProcessRunLogEntryKind.ProcessResumed, "Возобновлён выбор связи по сохранённой работе. Повторный вызов агента не требуется; прежнее обращение и одобрение не переиспользуются.");
            Error = null; BeginManualRouteWait(); return;
        }

        AddTaskLog(current.Execution ?? stageExecutions.Last(), ProcessRunLogEntryKind.ProcessResumed,
            "Пользователь возобновил остановленный процесс. Продолжить текущий этап в исходном чате, сохранив выполненную работу. " +
            "Возобновление не является ответом на неотвеченный вопрос, разрешением новых действий или принятием результата. " +
            "Если для продолжения нужны данные или согласование, снова задать конкретный вопрос.");
        Error = null;
        Status = current.Execution is null ? ProcessRunStatus.WaitingForGitLabReview : ProcessRunStatus.Running;
    }

    public void RequestUserPromptReformulation()
    {
        if (IsWaitingForRoute) throw new InvalidOperationException("Работа завершена: выберите связь, а не перезапускайте агента.");
        if (Status != ProcessRunStatus.WaitingForUser || CurrentUserPrompt is null)
            throw new InvalidOperationException("The ProcessRun is not waiting for user input.");

        AddTaskLog(GetCurrentStageExecution(), ProcessRunLogEntryKind.UserPromptReformulationRequested,
            $"Запрос непонятен. Пользователь просит переформулировать запрос; это не ответ на него и не согласие продолжать реализацию.\nПредыдущий запрос:\n{CurrentUserPrompt}");
        CurrentUserPrompt = null;
        PendingInteractionId = null;
        LastUserAction = null;
        PendingUserResponse = null;
        Status = ProcessRunStatus.Running;
    }

    internal void SubmitUserResponse(string response)
    {
        if (IsWaitingForRoute) throw new InvalidOperationException("Работа завершена. Выберите следующую связь через AInbox.");
        if (Status != ProcessRunStatus.WaitingForUser || CurrentUserPrompt is null)
            throw new InvalidOperationException("The ProcessRun is not waiting for user input.");

        SaveUserResponse(RequiredPrompt(response, nameof(response)));
    }

    private void SaveUserResponse(string normalizedResponse)
    {
        var execution = GetCurrentStageExecution();
        AddTaskLog(execution, ProcessRunLogEntryKind.UserComment, normalizedResponse);
        PendingUserResponse = normalizedResponse;
        CurrentUserPrompt = null;
        PendingInteractionId = null;
        LastUserAction = null;
        Status = ProcessRunStatus.Running;
    }

    private void AdvanceSequentially(int blockIndex, int stageIndex)
    {
        var currentBlock = Snapshot.Blocks[blockIndex];
        if (stageIndex + 1 < currentBlock.Stages.Count)
        {
            SetCurrentStage(currentBlock.BlockId, currentBlock.Stages[stageIndex + 1].StageId);
            return;
        }

        if (blockIndex + 1 < Snapshot.Blocks.Count)
        {
            var nextBlock = Snapshot.Blocks[blockIndex + 1];
            SetCurrentStage(nextBlock.BlockId, nextBlock.Stages[0].StageId);
            return;
        }

        Status = ProcessRunStatus.Completed;
        CurrentBlockId = null;
        CurrentStageId = null;
        CurrentStageExecutionId = null;
    }

    private CurrentStage ResolveCurrentStage(bool allowNoExecution = false)
    {
        if (CurrentBlockId is not { } blockId || CurrentStageId is not { } stageId)
            throw new InvalidOperationException("The running ProcessRun has no current stage.");

        for (var blockIndex = 0; blockIndex < Snapshot.Blocks.Count; blockIndex++)
        {
            var block = Snapshot.Blocks[blockIndex];
            if (block.BlockId != blockId) continue;

            for (var stageIndex = 0; stageIndex < block.Stages.Count; stageIndex++)
            {
                var stageReference = block.Stages[stageIndex];
                if (stageReference.StageId != stageId) continue;

                var stage = Snapshot.StageSnapshots.SingleOrDefault(snapshot => snapshot.Hash == stageReference.StageHash)
                    ?? throw new InvalidOperationException("The current stage snapshot is missing.");
                var execution = CurrentStageExecution;
                if (execution is null && !allowNoExecution)
                    throw new InvalidOperationException("The current Stage execution is missing.");
                if (execution is null)
                    return new CurrentStage(block, blockIndex, stageReference, stageIndex, stage, null);
                if (execution.BlockId != block.BlockId || execution.StageId != stageId)
                    throw new InvalidOperationException("The current Stage execution does not match the current Stage.");
                return new CurrentStage(block, blockIndex, stageReference, stageIndex, stage, execution);
            }
        }

        throw new InvalidOperationException("The current stage is not present in the ProcessRun snapshot.");
    }

    private ProcessRunStageExecution CreateStageExecution(Guid blockId, Guid stageId)
    {
        var stageExists = Snapshot.Blocks
            .Any(block => block.BlockId == blockId && block.Stages.Any(stage => stage.StageId == stageId));
        if (!stageExists)
            throw new ArgumentException("The Stage does not belong to this ProcessRun snapshot.", nameof(stageId));

        var executionNumber = stageExecutions
            .Where(execution => execution.StageId == stageId)
            .Select(execution => execution.ExecutionNumber)
            .DefaultIfEmpty(0)
            .Max() + 1;
        var execution = new ProcessRunStageExecution(
            Guid.NewGuid(),
            blockId,
            stageId,
            stageExecutions.Count + 1,
            executionNumber,
            null);
        stageExecutions.Add(execution);
        return execution;
    }

    private void SetCurrentStage(Guid blockId, Guid stageId)
    {
        CurrentBlockId = blockId;
        CurrentStageId = stageId;
        CurrentStageExecutionId = CreateStageExecution(blockId, stageId).Id;
    }

    private ProcessRunStageExecution GetCurrentStageExecution()
    {
        if (CurrentStageExecutionId is not { } executionId)
            throw new InvalidOperationException("The ProcessRun has no current Stage execution.");
        return stageExecutions.SingleOrDefault(execution => execution.Id == executionId)
            ?? throw new InvalidOperationException("The current Stage execution is missing.");
    }

    private void AddTaskLog(ProcessRunStageExecution execution, ProcessRunLogEntryKind kind, string text) =>
        taskLog.Add(new ProcessRunLogEntry(
            taskLog.Count + 1,
            execution.Id,
            execution.StageId,
            execution.ExecutionNumber,
            kind,
            text));

    private static string RequiredLogText(string? text, string parameterName)
    {
        var normalized = text?.Trim();
        if (string.IsNullOrWhiteSpace(normalized))
            throw new ArgumentException("Stage conclusions and repeat reasons must not be empty.", parameterName);
        return normalized;
    }

    private static string RequiredPrompt(string? prompt, string parameterName = "prompt")
    {
        var normalized = prompt?.Trim();
        if (string.IsNullOrWhiteSpace(normalized))
            throw new ArgumentException("User prompts and responses must not be empty.", parameterName);
        return normalized;
    }

    private sealed record CurrentStage(
        ProcessBlockSnapshot Block,
        int BlockIndex,
        ProcessStageSnapshotReference StageReference,
        int StageIndex,
        ProcessStageSnapshot Stage,
        ProcessRunStageExecution? Execution);
}
