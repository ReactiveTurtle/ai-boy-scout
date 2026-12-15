using System.Text.Json;
using ModuleContracts.Inbox;

namespace TodoGraph.Api.OpenCode;

public sealed class TodoGraphInboxFeedSource(OpenCodeInboxCoordinator inbox) : IInboxFeedSource, IInboxRequestResponder
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<IReadOnlyList<InboxFeedItem>> ListAsync(CancellationToken token) =>
        (await inbox.GetPendingAsync(token)).Select(item => new InboxFeedItem(item.Id, item.Kind, item.SessionId,
            item.SessionTitle, item.ProjectDirectory,
            item.Permission is null ? null : JsonSerializer.SerializeToElement(item.Permission, Json),
            item.Question is null ? null : JsonSerializer.SerializeToElement(item.Question, Json))
        { IsDurable = item.IsDurable, ProjectId = item.ProjectId, ProjectTaskId = item.ProjectTaskId, WorkspaceId = item.WorkspaceId,
            ProcessRunId = item.ProcessRunId, TaskTitle = item.TaskTitle, TaskNumber = item.TaskNumber,
            UserPrompt = item.UserPrompt, ProcessStatus = item.ProcessStatus, ProcessError = item.ProcessError }).ToArray();

    public Task<bool> ReplyToPermissionAsync(string requestId, string reply, CancellationToken token) => inbox.ReplyToPermissionAsync(requestId, reply, token);
    public Task<bool> ReplyToQuestionAsync(string requestId, string[][] answers, CancellationToken token) => inbox.ReplyToQuestionAsync(requestId, answers, token);
    public Task<bool> RejectQuestionAsync(string requestId, CancellationToken token) => inbox.RejectQuestionAsync(requestId, token);
}
