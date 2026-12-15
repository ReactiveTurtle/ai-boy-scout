using ModuleContracts.Inbox;
using TodoGraph.Application.Processes;
using TodoGraph.Domain.Processes;

namespace TodoGraph.Api.OpenCode;

/// <summary>Publishes plain workflow waits, then applies addressed replies as the workflow owner.</summary>
public sealed class AInboxWorkflowBridge(
    IInboxTextRequests inbox, IProcessRunRepository runs, ProcessRunHandler handler, ProcessRunCancellation changes)
{
    public async Task SynchronizeAsync(CancellationToken token)
    {
        // Apply answered requests before cancelling old pending ones. No native API writes here.
        foreach (var request in await inbox.ListAsync("answered", token))
        {
            if (!WorkflowWaitAddress.TryParse(request.ExternalId, out var address) || request.Reply is null) continue;
            var (outcome, message) = await changes.ChangeAsync(address.TaskId, async () =>
            {
                var run = await handler.GetAsync(address.ProjectId, address.TaskId, token);
                if (run is null || run.Id != address.RunId) return Rejected();
                // A previous attempt may have committed the response but lost its AInbox receipt.
                var proof = run.TaskLog.SingleOrDefault(log => log.Sequence == address.Sequence + 1);
                if (proof is { Kind: "UserComment" } && proof.StageExecutionId == address.ExecutionId &&
                    proof.Text == request.Reply.Text.Trim()) return ("applied", (string?)null);
                if (!CanReply(run) || OpenCodeInboxCoordinator.ProjectWaitRequest(run).CurrentWaitRequestId != address.WaitId)
                    return Rejected();
                var active = (await runs.ListInboxEntriesAsync(token)).SingleOrDefault(entry => entry.ProjectTaskId == address.TaskId &&
                    entry.ProjectId == address.ProjectId && entry.ProcessRunId == address.RunId &&
                    OpenCodeInboxCoordinator.ProcessEntryId(entry) == address.WaitId);
                var domain = await runs.GetForProjectTaskAsync(address.TaskId, token);
                if (active is null || domain is null) return Rejected();
                var updated = await handler.SubmitUserResponseAsync(address.ProjectId, address.TaskId, request.Reply.Text, token);
                return updated is null ? Rejected() : ("applied", (string?)null);
            }, token);
            await inbox.ResolveAsync(request.Id, outcome, message, token);
        }

        var current = new Dictionary<string, PublishTextRequest>(StringComparer.Ordinal);
        foreach (var entry in await runs.ListInboxEntriesAsync(token))
        {
            if (entry.Status != "WaitingForUser" || entry.StageExecutionId is null || string.IsNullOrWhiteSpace(entry.UserPrompt)) continue;
            var run = await handler.GetAsync(entry.ProjectId, entry.ProjectTaskId, token);
            var waitId = OpenCodeInboxCoordinator.ProcessEntryId(entry);
            if (run is null || !CanReply(run) || OpenCodeInboxCoordinator.ProjectWaitRequest(run).CurrentWaitRequestId != waitId) continue;
            var sourceId = WorkflowWaitAddress.Create(entry, waitId);
            var title = $"{entry.TaskNumber ?? "TodoGraph"} · Нужен ваш ответ";
            var owner = entry.WorkspaceId is null ? $"Задача: {entry.TaskTitle}" : $"Worktree: {entry.TaskTitle ?? entry.WorkspaceId.ToString()}";
            var body = $"{owner}\nПроцесс: {entry.ProcessName}\nПроект: {entry.ProjectDirectory}\nСессия: {entry.SessionId ?? "не назначена"}\n\n{entry.UserPrompt}";
            current.Add(sourceId, new(sourceId, title, body, string.IsNullOrWhiteSpace(entry.SessionId) ? null : entry.SessionId));
        }
        var pending = await inbox.ListAsync("pending", token);
        foreach (var request in pending)
            if (WorkflowWaitAddress.TryParse(request.ExternalId, out _) && !current.ContainsKey(request.ExternalId))
                await inbox.CancelAsync(request.Id, token);
        var alreadyPublished = pending.Select(request => request.ExternalId).ToHashSet(StringComparer.Ordinal);
        foreach (var request in current.Values.Where(request => !alreadyPublished.Contains(request.ExternalId)))
            await inbox.PublishAsync(request, token);
    }
    private static bool CanReply(ProcessRunDto run) => run.Status == ProcessRunStatus.WaitingForUser &&
        !run.IsWaitingForRoute && run.CurrentInboxForm?.Actions.Count is not > 0;
    private static (string Outcome, string? Message) Rejected() => ("rejected", "Исходный запрос уже обработан или изменился. Ответ не применён к другому этапу.");
}

/// <summary>Compact opaque publisher namespace; reconstructs the exact original wait, not the latest run.</summary>
public sealed record WorkflowWaitAddress(Guid ProjectId, Guid TaskId, Guid RunId, Guid ExecutionId, int Sequence, string Hash)
{
    public string WaitId => $"process_{RunId:N}_{ExecutionId:N}_{Sequence}_{Hash}";
    public static string Create(ProcessInboxEntry entry, string waitId)
    {
        var hash = Convert.ToBase64String(Convert.FromHexString(waitId.Split('_')[4])).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return $"wf:{entry.ProjectId:N}:{entry.ProjectTaskId:N}:{entry.ProcessRunId:N}:{entry.StageExecutionId:N}:{entry.LogSequence}:{hash}";
    }
    public static bool TryParse(string value, out WorkflowWaitAddress address)
    {
        address = null!;
        var p = value.Split(':');
        if (p.Length != 7 || p[0] != "wf" || !Guid.TryParseExact(p[1], "N", out var project) ||
            !Guid.TryParseExact(p[2], "N", out var task) || !Guid.TryParseExact(p[3], "N", out var run) ||
            !Guid.TryParseExact(p[4], "N", out var execution) || !int.TryParse(p[5], out var sequence) || sequence < 0 || p[6].Length != 43) return false;
        try
        {
            var bytes = Convert.FromBase64String(p[6].Replace('-', '+').Replace('_', '/') + "=");
            if (bytes.Length != 32) return false;
            address = new(project, task, run, execution, sequence, Convert.ToHexString(bytes).ToLowerInvariant());
            return true;
        }
        catch (FormatException) { return false; }
    }
}
