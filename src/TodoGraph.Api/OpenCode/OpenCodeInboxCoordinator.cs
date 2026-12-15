using System.Security.Cryptography;
using System.Text.Json;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Application.Inbox;
using TodoGraph.Api.Applications;

namespace TodoGraph.Api.OpenCode;

public sealed class OpenCodeInboxCoordinator(
    IOpenCodeSessionClient openCode,
    IProjectRepository projects,
    IProcessRunRepository processRuns,
    OpenCodeInboxState state,
    IInboxReplyRepository replies,
    IEnumerable<IInboxQuestionSource> localQuestions)
{
    public async Task<IReadOnlyList<OpenCodeInboxItem>> GetPendingAsync(CancellationToken cancellationToken)
    {
        // Process states change without a native OpenCode event. Never cache them in native request state.
        var processEntries = await processRuns.ListInboxEntriesAsync(cancellationToken);
        var localItems = (await Task.WhenAll(localQuestions.Select(source => source.ListAsync(cancellationToken)))).SelectMany(items => items).ToArray();
        // A disconnected server must not hide durable errors/results behind a potentially long native refresh.
        // The event worker will reconcile native requests when it reconnects; don't expose its stale snapshot.
        IReadOnlyList<OpenCodeInboxItem> nativeItems = state.TryGetConnectedSnapshot(out var cached)
            ? cached
            : processEntries.Count > 0 || localItems.Length > 0 ? [] : await RefreshAsync(cancellationToken, fromEventStream: false);
        return nativeItems.Concat(processEntries.Select(ToProcessItem)).Concat(localItems).ToArray();
    }

    public async Task<OpenCodeInboxItem?> FindProcessWaitAsync(string requestId, CancellationToken cancellationToken) =>
        (await processRuns.ListInboxEntriesAsync(cancellationToken))
            .Where(entry => entry.Status == "WaitingForUser" && ProcessEntryId(entry) == requestId)
            .Select(ToProcessItem).SingleOrDefault();

    private static OpenCodeInboxItem ToProcessItem(ProcessInboxEntry entry) => new(
            ProcessEntryId(entry),
            "ProcessState",
            entry.SessionId ?? string.Empty,
            entry.ProcessName,
            entry.ProjectDirectory,
            null,
            null)
        {
            ProjectId = entry.ProjectId,
            ProjectTaskId = entry.WorkspaceId is null ? entry.ProjectTaskId : null,
            WorkspaceId = entry.WorkspaceId,
            ProcessRunId = entry.ProcessRunId,
            TaskTitle = entry.TaskTitle,
            TaskNumber = entry.TaskNumber,
            UserPrompt = entry.UserPrompt,
            ProcessStatus = entry.Status,
            ProcessError = entry.Error,
        };

    internal static string ProcessEntryId(ProcessInboxEntry entry) =>
        ProcessEntryId(entry.ProcessRunId, entry.StageExecutionId, entry.LogSequence, entry.Status, entry.UserPrompt, entry.Error);

    internal static ProcessRunDto ProjectWaitRequest(ProcessRunDto run) => run.Status == TodoGraph.Domain.Processes.ProcessRunStatus.WaitingForUser
        ? run with { CurrentWaitRequestId = ProcessEntryId(run.Id, run.CurrentStageExecutionId ?? run.StageExecutions.LastOrDefault()?.ExecutionId,
            run.TaskLog.LastOrDefault()?.Sequence ?? 0, run.Status.ToString(), run.CurrentUserPrompt, run.Error) }
        : run;

    private static string ProcessEntryId(Guid runId, Guid? executionId, int sequence, string status, string? userPrompt, string? error)
    {
        var content = JsonSerializer.SerializeToUtf8Bytes(new { Status = status, UserPrompt = userPrompt, Error = error });
        var hash = Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant();
        return $"process_{runId:N}_{executionId:N}_{sequence}_{hash}";
    }

    public async Task<IReadOnlyList<OpenCodeInboxItem>> RefreshAsync(
        CancellationToken cancellationToken,
        bool fromEventStream)
    {
        var directories = await projects.ListRepositoryAndWorktreeDirectoriesAsync(cancellationToken);
        var openCodeItems = await openCode.ListPendingInboxItemsAsync(directories, cancellationToken);
        var currentSessions = await processRuns.ListCurrentStageSessionTaskLinksAsync(cancellationToken);
        var linksBySession = currentSessions.ToDictionary(link => link.SessionId, StringComparer.Ordinal);
        var currentItems = openCodeItems
            .Select(item =>
            {
                if (!linksBySession.TryGetValue(item.SessionId, out var link))
                    return item;
                return item with
                {
                    ProjectId = link.ProjectId,
                    ProjectTaskId = link.WorkspaceId is null ? link.ProjectTaskId : null,
                    WorkspaceId = link.WorkspaceId,
                    ProcessRunId = link.ProcessRunId,
                    TaskTitle = link.TaskTitle,
                    TaskNumber = link.TaskNumber,
                };
            })
            .ToArray();

        foreach (var item in currentItems
                     .Where(item => item.WorkOwnerId.HasValue)
                     .DistinctBy(item => (item.WorkOwnerId, item.SessionId)))
        {
            await processRuns.ResumeBlockedStageForOpenCodeWaitAsync(
                item.WorkOwnerId!.Value,
                item.SessionId,
                cancellationToken);
        }

        var waitingSessions = currentItems.Select(item => item.SessionId).ToHashSet(StringComparer.Ordinal);
        foreach (var link in currentSessions)
            await processRuns.SetOpenCodeWaitingAsync(link.ProjectTaskId, link.SessionId,
                waitingSessions.Contains(link.SessionId), cancellationToken);

        if (fromEventStream) state.ReconcileFromEventStream(currentItems);
        else state.ReplaceFromApi(currentItems);
        return currentItems;
    }

    public async Task<OpenCodeInboxItem?> FindPendingRequestAsync(
        string requestId,
        string kind,
        CancellationToken cancellationToken)
    {
        var local = localQuestions.SingleOrDefault(source => source.Owns(requestId));
        if (local is not null) return kind == "Question" ? await local.FindAsync(requestId, cancellationToken) : null;
        var pending = await RefreshAsync(cancellationToken, fromEventStream: false);
        return pending.SingleOrDefault(item => item.Id == requestId && item.Kind == kind);
    }

    public async Task<bool> ReplyToPermissionAsync(
        string requestId,
        string reply,
        CancellationToken cancellationToken)
    {
        var item = await FindPendingRequestAsync(requestId, "Permission", cancellationToken);
        if (item is null) return false;
        await ReplyToPermissionAsync(item, reply, cancellationToken);
        return true;
    }

    public async Task<bool> ReplyToQuestionAsync(
        string requestId,
        IReadOnlyList<string[]> answers,
        CancellationToken cancellationToken)
    {
        var item = await FindPendingRequestAsync(requestId, "Question", cancellationToken);
        if (item is null) return false;
        await ReplyToQuestionAsync(item, answers, cancellationToken);
        return true;
    }

    public async Task<bool> RejectQuestionAsync(string requestId, CancellationToken cancellationToken)
    {
        var item = await FindPendingRequestAsync(requestId, "Question", cancellationToken);
        if (item is null) return false;
        await RejectQuestionAsync(item, cancellationToken);
        return true;
    }

    public async Task ReplyToPermissionAsync(
        OpenCodeInboxItem item,
        string reply,
        CancellationToken cancellationToken)
    {
        await openCode.ReplyToPermissionAsync(item.Id, item.ProjectDirectory, reply, cancellationToken);
        await replies.RecordAsync(new(OpenCodeInboxIdentity.For(item), reply switch
        {
            "once" => "Разрешено один раз", "always" => "Разрешать всегда", _ => "Отклонено",
        }, reply == "reject", []), cancellationToken);
        await ResolveAsync(item, cancellationToken);
    }

    public async Task ReplyToQuestionAsync(
        OpenCodeInboxItem item,
        IReadOnlyList<string[]> answers,
        CancellationToken cancellationToken)
    {
        if (answers.Count != item.Question?.Questions.Length)
            throw new ArgumentException("Передайте ответы на все вопросы в исходном порядке.");
        var reply = new InboxRequestReply(OpenCodeInboxIdentity.For(item), string.Join("\n\n", answers.Select((answer, index) =>
            $"{item.Question!.Questions[index].Question}\nОтвет: {string.Join("; ", answer)}")), false, answers);
        if (localQuestions.SingleOrDefault(source => source.Owns(item.Id)) is { } local)
        {
            if (!await local.ReplyAsync(reply, cancellationToken)) throw new HttpRequestException("Запрос больше не ожидает ответа.", null, System.Net.HttpStatusCode.Conflict);
            return;
        }
        await openCode.ReplyToQuestionAsync(item.Id, item.ProjectDirectory, answers, cancellationToken);
        await replies.RecordAsync(reply, cancellationToken);
        await ResolveAsync(item, cancellationToken);
    }

    public async Task RejectQuestionAsync(OpenCodeInboxItem item, CancellationToken cancellationToken)
    {
        if (localQuestions.SingleOrDefault(source => source.Owns(item.Id)) is { } local)
        {
            if (!await local.ReplyAsync(new(OpenCodeInboxIdentity.For(item), "Запрос отклонён", true, []), cancellationToken))
                throw new HttpRequestException("Запрос больше не ожидает ответа.", null, System.Net.HttpStatusCode.Conflict);
            return;
        }
        await openCode.RejectQuestionAsync(item.Id, item.ProjectDirectory, cancellationToken);
        await replies.RecordAsync(new(OpenCodeInboxIdentity.For(item), "Запрос отклонён", true, []), cancellationToken);
        await ResolveAsync(item, cancellationToken);
    }

    private async Task ResolveAsync(OpenCodeInboxItem item, CancellationToken cancellationToken)
    {
        state.Resolve(item.Id);
        state.TryGetConnectedSnapshot(out var pending);
        if (item.WorkOwnerId is { } taskId)
            await processRuns.SetOpenCodeWaitingAsync(taskId, item.SessionId,
                pending.Any(request => request.SessionId == item.SessionId), cancellationToken);
    }
}
