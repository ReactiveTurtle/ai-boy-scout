using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TodoGraph.Api.OpenCode;

public sealed class ProcessRunRefresher(ProcessRunHandler handler, ProcessRunStopper stopper, IProcessRunRepository runs,
    IProjectRepository projects, IProcessRepository definitions, ITaskTimelineReader timeline,
    IProcessRefreshClient assessor, ProcessRunCancellation cancellation, IProcessRefreshRepository refreshes)
{
    private const string NoMatchingStage = "В новой версии не найдено совпадений по описанию или названию текущего и предыдущих этапов. Прежний процесс не обновлён. Выберите «Обновить с ИИ».";

    public async Task<ProcessRunDto?> QueueAsync(Guid projectId, Guid taskId, Guid expectedRunId, ProcessRefreshMode mode, CancellationToken token)
    {
        if (!Enum.IsDefined(mode)) throw new ArgumentException("Неизвестный режим обновления процесса.", nameof(mode));
        var current = await handler.GetAsync(projectId, taskId, token);
        if (current is null) return null;
        if (current.Id != expectedRunId) throw new InvalidOperationException("Запуск процесса изменился. Обновите задачу.");
        if (current.Refresh is { IsActive: true })
        {
            if (current.Refresh.Mode != mode) throw new InvalidOperationException("Уже выполняется обновление в другом режиме. Дождитесь его завершения.");
            return current;
        }
        if (current.Refresh is { CanContinue: true } interrupted && interrupted.Mode == mode)
            return await ContinueAsync(projectId, taskId, expectedRunId, interrupted.Id, token);
        return await cancellation.ChangeAsync(taskId, async () =>
        {
            var target = await handler.GetRefreshSnapshotAsync(projectId, taskId, expectedRunId, token);
            if (target is null) return null;
            if (await refreshes.GetLatestAsync(taskId, token) is { IsActive: true } active)
            {
                if (active.Mode != mode) throw new InvalidOperationException("Уже выполняется обновление в другом режиме. Дождитесь его завершения.");
            }
            else
            {
                if (mode == ProcessRefreshMode.MatchingStage)
                {
                    var previous = await runs.GetForProjectTaskAsync(taskId, token);
                    if (previous is null || previous.Id != expectedRunId) throw new InvalidOperationException("Запуск процесса изменился.");
                    _ = MatchStage(previous, target) ?? throw new InvalidOperationException(NoMatchingStage);
                }
                await refreshes.EnqueueAsync(projectId, taskId, expectedRunId, mode, token);
            }
            return await handler.GetAsync(projectId, taskId, token);
        }, token);
    }

    public async Task<ProcessRunDto?> ContinueAsync(Guid projectId, Guid taskId, Guid expectedRunId, long expectedRefreshId, CancellationToken token)
    {
        var current = await handler.GetAsync(projectId, taskId, token);
        if (current is null) return null;
        if (current.Id != expectedRunId || current.Refresh?.Id != expectedRefreshId)
            throw new InvalidOperationException("Состояние обновления изменилось. Обновите страницу.");
        if (current.Refresh.IsActive) return current;
        return await cancellation.ChangeAsync(taskId, async () =>
        {
            var latest = await refreshes.GetLatestAsync(taskId, token);
            if (latest?.Id == expectedRefreshId && latest.RunId == expectedRunId && latest.IsActive)
                return await handler.GetAsync(projectId, taskId, token);
            if (latest?.Id != expectedRefreshId || latest.RunId != expectedRunId || !latest.CanContinue)
                throw new InvalidOperationException("Это обновление нельзя продолжить в текущем состоянии. Обновите страницу.");
            await refreshes.ContinueAsync(latest.Id, taskId, expectedRunId, token);
            return await handler.GetAsync(projectId, taskId, token);
        }, token);
    }

    public Task<ProcessRunDto?> RestartAsync(Guid projectId, Guid taskId, Guid expectedRunId, long expectedRefreshId, CancellationToken token) =>
        cancellation.ChangeIfAvailableAsync<ProcessRunDto?>(taskId, async () =>
        {
            var current = await handler.GetAsync(projectId, taskId, token);
            if (current is null) return null;
            if (current.Id != expectedRunId || current.Refresh is not { } previous || previous.Id != expectedRefreshId || previous.RunId != expectedRunId)
                throw new InvalidOperationException("Состояние обновления изменилось. Обновите страницу перед новой оценкой.");
            if (previous.Status is not ("Failed" or "Interrupted") || current.Status is not (ProcessRunStatus.Stopped or ProcessRunStatus.Completed))
                throw new InvalidOperationException("Начать оценку заново можно только после неудачной или прерванной попытки для остановленного либо завершённого процесса.");
            if (previous.Mode != ProcessRefreshMode.Ai)
                throw new InvalidOperationException("Для новой оценки выберите «Обновить с ИИ».");
            if (await handler.GetRefreshSnapshotAsync(projectId, taskId, expectedRunId, token) is null) return null;
            await refreshes.EnqueueAsync(projectId, taskId, expectedRunId, ProcessRefreshMode.Ai, token);
            return await handler.GetAsync(projectId, taskId, token);
        }, token);

    public async Task<ProcessRunDto?> RefreshAsync(ProcessRefreshOperationDto operation, CancellationToken token)
    {
        var projectId = operation.ProjectId;
        var taskId = operation.ProjectTaskId;
        var expectedRunId = operation.RunId;
        var target = await handler.GetRefreshSnapshotAsync(projectId, taskId, expectedRunId, token);
        if (target is null) return null;
        if (operation.Mode == ProcessRefreshMode.MatchingStage)
            return await RefreshMatchingStageAsync(projectId, taskId, expectedRunId, target, token);
        var project = await projects.GetByIdAsync(projectId, token);
        var task = await projects.GetWorkContextAsync(projectId, taskId, token);
        if (task is null) return null;
        var state = await refreshes.GetAssessmentAsync(operation.Id, token);
        var inputJson = state.InputJson;
        if (operation.SessionId is { } sessionId && (inputJson is null || state.MessageId is null))
        {
            var original = await assessor.ReadOriginalInputAsync(sessionId, token);
            if (original is not null)
            {
                if (inputJson is not null && inputJson != original.InputJson)
                    throw new InvalidOperationException("Сохранённый чат содержит другой контекст оценки. Продолжение не отправлено.");
                inputJson = original.InputJson;
                await refreshes.SaveInputAsync(operation.Id, inputJson, token);
                await refreshes.SetMessageAsync(operation.Id, original.MessageId, token);
                state = state with { InputJson = inputJson, MessageId = original.MessageId };
            }
        }
        if (inputJson is null)
        {
            var beforeStop = await handler.GetAsync(projectId, taskId, token);
            if (beforeStop?.Status != ProcessRunStatus.Completed)
            {
                var stopped = await stopper.StopAsync(projectId, taskId, token);
                if (stopped?.Status != ProcessRunStatus.Stopped)
                    throw new InvalidOperationException("Сначала дождитесь подтверждения остановки прежнего процесса.");
            }
            var stoppedRun = await runs.GetForProjectTaskAsync(taskId, token);
            if (stoppedRun is null || stoppedRun.Id != expectedRunId) throw new InvalidOperationException("Запуск процесса изменился.");
            var definition = (await definitions.ListAsync(token)).SingleOrDefault(item => item.Id == target.ProcessId);
            if (definition?.OpenCodeModel is not { } model || !target.HasSameDefinition(definition.CaptureSnapshot()))
                throw new InvalidOperationException("Актуальный процесс изменился или его модель не настроена. Повторите обновление.");
            var history = await timeline.ReadContextAsync(taskId, token);
            var workspace = task is TodoGraph.Domain.Projects.RepositoryWorkspace;
            var input = new ProcessRefreshInput(project!.Name, workspace ? task.WorktreePath! : project.FullPath, workspace ? Guid.Empty : taskId, task.TaskNumber, task.InitialDescription,
                task.ParentBranch, task.WorktreePath, task.WorktreeBranch, beforeStop!, stoppedRun.Snapshot, target,
                history, model, definition.OpenCodeVariant) { WorkspaceId = workspace ? taskId : null };
            inputJson = OpenCodeProcessRefreshClient.SerializeInput(input);
            await refreshes.SaveInputAsync(operation.Id, inputJson, token);
        }
        using var saved = JsonDocument.Parse(inputJson);
        var evidence = saved.RootElement;
        var savedOwner = evidence.TryGetProperty("workspaceId", out var savedWorkspace) ? savedWorkspace.GetGuid() : evidence.GetProperty("projectTaskId").GetGuid();
        if (savedOwner != taskId || evidence.GetProperty("previousState").GetProperty("id").GetGuid() != expectedRunId ||
            !HasSameTarget(evidence.GetProperty("updatedDefinition"), target))
            throw new InvalidOperationException("Процесс или контекст задачи изменились после начала оценки. Сохранённый итог не применён; требуется новое обновление.");
        var expectedLogSequence = evidence.GetProperty("history").GetProperty("events").EnumerateArray()
            .Where(item => item.GetProperty("runId").GetGuid() == expectedRunId)
            .SelectMany(item => item.GetProperty("decisions").EnumerateArray()).Select(item => item.GetProperty("sequence").GetInt32()).DefaultIfEmpty(0).Max();
        var commentIds = evidence.GetProperty("history").GetProperty("comments").EnumerateArray()
            .Select(item => item.GetProperty("comment").GetProperty("id").GetGuid()).Order().ToArray();
        var previous = await runs.GetForProjectTaskAsync(taskId, token);
        if (previous is null || previous.Id != expectedRunId || previous.Status is not (ProcessRunStatus.Stopped or ProcessRunStatus.Completed))
            throw new InvalidOperationException("Запуск процесса изменился. Обновите задачу перед переносом.");
        if (previous.TaskLog.Count != expectedLogSequence || !commentIds.SequenceEqual((await timeline.ReadContextAsync(taskId, token)).Comments.Select(item => item.Comment.Id).Order()))
            throw new InvalidOperationException("Состояние задачи или замечания изменились после начала оценки. Сохранённый итог не применён; требуется новое обновление.");
        var assessedProgress = state.Progress;
        var decision = await assessor.EvaluateAsync(new ProcessRefreshAssessment(operation.Id, taskId, expectedRunId, inputJson,
            target, operation.SessionId, state.MessageId, state.ResumeCount) { Progress = state.Progress }, chat => refreshes.SetChatAsync(operation.Id, chat, token),
            messageId => refreshes.SetMessageAsync(operation.Id, messageId, token),
            async progress =>
            {
                await refreshes.SaveProgressAsync(operation.Id, progress, token);
                assessedProgress = progress;
            }, token);
        decision.Validate(target);
        if (assessedProgress is { } progress)
            await refreshes.SaveProgressAsync(operation.Id, progress with { Phase = "Applying" }, token);
        var latestHistory = await timeline.ReadContextAsync(taskId, token);
        if (!commentIds.SequenceEqual(latestHistory.Comments.Select(item => item.Comment.Id).Order()))
            throw new InvalidOperationException("Во время оценки появились новые замечания. Повторите обновление с новым контекстом.");
        var explanation = $"ИИ определил этап продолжения после обновления процесса. Прежний запуск: {previous.Id}. " +
            $"Этап новой версии: {decision.StageId}. Сессия оценки: {decision.SessionId}.\n\n{decision.Explanation}" +
            (evidence.GetProperty("previousState").GetProperty("pendingUserResponse").GetString() is { } response ? $"\n\nОтвет пользователя перед остановкой:\n{response}" : "");
        var replacement = await handler.RefreshAsync(projectId, taskId, expectedRunId, expectedLogSequence,
            target, decision.StageId, explanation, token);
        if (replacement is not null) cancellation.Resume(taskId);
        return replacement;
    }

    private async Task<ProcessRunDto?> RefreshMatchingStageAsync(Guid projectId, Guid taskId, Guid expectedRunId,
        ProcessSnapshot target, CancellationToken token)
    {
        var previous = await runs.GetForProjectTaskAsync(taskId, token);
        if (previous is null || previous.Id != expectedRunId) throw new InvalidOperationException("Запуск процесса изменился.");
        // The task may have advanced since enqueue. Reject a missing match before interrupting any work.
        _ = MatchStage(previous, target) ?? throw new InvalidOperationException(NoMatchingStage);
        var pendingResponse = previous.PendingUserResponse;
        if (previous.Status != ProcessRunStatus.Completed)
        {
            var stopped = await stopper.StopAsync(projectId, taskId, token);
            if (stopped?.Status != ProcessRunStatus.Stopped)
                throw new InvalidOperationException("Сначала дождитесь подтверждения остановки прежнего процесса.");
        }
        var stoppedRun = await runs.GetForProjectTaskAsync(taskId, token);
        if (stoppedRun is null || stoppedRun.Id != expectedRunId) throw new InvalidOperationException("Запуск процесса изменился.");
        var match = MatchStage(stoppedRun, target) ?? throw new InvalidOperationException(NoMatchingStage);
        var explanation = $"Этап продолжения выбран программно без ИИ: совпал SHA-256 {match.Criterion}. " +
            $"Прежний запуск: {stoppedRun.Id}. Исходный этап: {match.SourceStageId}. Откат назад по этапам: {match.StepsBack}. " +
            $"Этап новой версии: {match.StageId}. Этап запущен заново." +
            (pendingResponse is not null ? $"\n\nОтвет пользователя перед остановкой:\n{pendingResponse}" : "");
        var replacement = await handler.RefreshAsync(projectId, taskId, expectedRunId, stoppedRun.TaskLog.Count,
            target, match.StageId, explanation, token);
        if (replacement is not null) cancellation.Resume(taskId);
        return replacement;
    }

    private static (Guid StageId, Guid SourceStageId, string Criterion, int StepsBack)? MatchStage(ProcessRun previous, ProcessSnapshot target)
    {
        var oldStages = previous.Snapshot.Blocks.OrderBy(block => block.Position)
            .SelectMany(block => block.Stages.OrderBy(stage => stage.Position)).ToArray();
        var currentId = previous.CurrentStageId ?? previous.StageExecutions.LastOrDefault()?.StageId;
        var currentIndex = Array.FindIndex(oldStages, stage => stage.StageId == currentId);
        if (currentIndex < 0) return null;
        var oldContent = previous.Snapshot.StageSnapshots.ToDictionary(stage => stage.Hash, StringComparer.Ordinal);
        var content = target.StageSnapshots.ToDictionary(stage => stage.Hash, StringComparer.Ordinal);
        var stages = target.Blocks.OrderBy(block => block.Position)
            .SelectMany(block => block.Stages.OrderBy(stage => stage.Position)).ToArray();
        for (var index = currentIndex; index >= 0; index--)
        {
            var source = oldStages[index];
            var current = oldContent[source.StageHash];
            var candidates = stages.OrderBy(stage => stage.StageId == source.StageId ? 0 : 1).ToArray();
            var descriptionHash = Hash(current.Instructions);
            var descriptionMatch = candidates.FirstOrDefault(stage => Hash(content[stage.StageHash].Instructions) == descriptionHash);
            if (descriptionMatch is not null) return (descriptionMatch.StageId, source.StageId, "описания", currentIndex - index);
            if (string.IsNullOrWhiteSpace(current.Title)) continue;
            var titleHash = Hash(current.Title);
            var titleMatch = candidates.FirstOrDefault(stage => content[stage.StageHash].Title is { } title && Hash(title) == titleHash);
            if (titleMatch is not null) return (titleMatch.StageId, source.StageId, "названия", currentIndex - index);
        }
        return null;
    }

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));

    private static bool HasSameTarget(JsonElement saved, ProcessSnapshot current)
    {
        if (saved.GetProperty("processId").GetGuid() != current.ProcessId || saved.GetProperty("name").GetString() != current.Name) return false;
        var oldBlocks = saved.GetProperty("blocks").EnumerateArray().OrderBy(block => block.GetProperty("position").GetInt32()).ToArray();
        var blocks = current.Blocks.OrderBy(block => block.Position).ToArray();
        if (oldBlocks.Length != blocks.Length) return false;
        return oldBlocks.Zip(blocks).All(pair => pair.First.GetProperty("blockId").GetGuid() == pair.Second.BlockId &&
            pair.First.GetProperty("position").GetInt32() == pair.Second.Position &&
            pair.First.GetProperty("stages").EnumerateArray().OrderBy(stage => stage.GetProperty("position").GetInt32())
                .Select(stage => (stage.GetProperty("stageId").GetGuid(), stage.GetProperty("stageHash").GetString(), stage.GetProperty("position").GetInt32()))
                .SequenceEqual(pair.Second.Stages.OrderBy(stage => stage.Position).Select(stage => (stage.StageId, (string?)stage.StageHash, stage.Position))));
    }
}
