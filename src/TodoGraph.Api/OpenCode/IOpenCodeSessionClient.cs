using TodoGraph.Domain.Processes;
using TodoGraph.Application.GitLab;

namespace TodoGraph.Api.OpenCode;

public interface IOpenCodeSessionClient
{
    Task<ProcessStageResult?> TryReadCompletedStageResultAsync(string sessionId, string projectDirectory,
        Guid executionId, int? resumedAfterLogSequence, CancellationToken cancellationToken);
    Task<bool> IsSessionWaitingAsync(string sessionId, string projectDirectory, CancellationToken cancellationToken);
    Task<bool> IsStageWorkCompletedAsync(string sessionId, string projectDirectory,
        Guid executionId, int? resumedAfterLogSequence, CancellationToken cancellationToken);
    Task<bool> HasStageResultRequestAsync(string sessionId, string projectDirectory,
        Guid executionId, int? resumedAfterLogSequence, CancellationToken cancellationToken);
    Task<IReadOnlyList<OpenCodeModelOption>> ListAvailableModelsAsync(CancellationToken cancellationToken);
    Task<OpenCodeSessionActivity> GetSessionActivityAsync(string sessionId, string projectDirectory, CancellationToken cancellationToken);
    Task<IReadOnlyList<OpenCodeInboxItem>> ListPendingInboxItemsAsync(IReadOnlyCollection<string> additionalDirectories, CancellationToken cancellationToken);
    IAsyncEnumerable<string> ListenForInboxEventsAsync(CancellationToken cancellationToken);
    Task ReplyToPermissionAsync(string requestId, string projectDirectory, string reply, CancellationToken cancellationToken);
    Task ReplyToQuestionAsync(string requestId, string projectDirectory, IReadOnlyList<string[]> answers, CancellationToken cancellationToken);
    Task AddInboxReplyImagesAsync(OpenCodeInboxItem item, IReadOnlyList<TodoGraph.Domain.Processes.InboxImage> images, CancellationToken cancellationToken);
    Task RejectQuestionAsync(string requestId, string projectDirectory, CancellationToken cancellationToken);
    Task UpdateSessionTitleAsync(string sessionId, string projectDirectory, string title, CancellationToken cancellationToken);
    Task AbortSessionAsync(string sessionId, string projectDirectory, CancellationToken cancellationToken);
    Task AbortReviewSessionsAsync(Guid projectTaskId, string projectDirectory, CancellationToken cancellationToken);
    Task DeleteSessionTreeAsync(string sessionId, string projectDirectory, CancellationToken cancellationToken);
    Task DeleteReviewSessionsAsync(Guid projectTaskId, string projectDirectory, CancellationToken cancellationToken);

    Task<OpenCodeChatReference> CreateStageExecutionSessionAsync(
        string projectDirectory,
        string title,
        string model,
        CancellationToken cancellationToken);

    Task<bool> AddTaskLogContextAsync(
        string sessionId,
        string projectDirectory,
        Guid executionId,
        OpenCodeStageInput input,
        CancellationToken cancellationToken);

    Task<bool> AddUserCommentAsync(
        string sessionId,
        string projectDirectory,
        Guid executionId,
        ProcessRunLogEntry comment,
        CancellationToken cancellationToken);

    Task<ProcessStageResult> RequestStageResultAsync(
        string sessionId,
        string projectDirectory,
        Guid executionId,
        string model,
        string? variant,
        string basePrompt,
        string resultInstructions,
        int? resumedAfterLogSequence,
        CancellationToken cancellationToken);

    Task<ProcessStageResult> PromptStageAsync(
        string sessionId,
        string projectDirectory,
        Guid executionId,
        string model,
        string? variant,
        string basePrompt,
        string stagePrompt,
        string resultInstructions,
        int? resumedAfterLogSequence,
        CancellationToken cancellationToken);

    Task<GitLabReviewSnapshot> PromptGitLabReviewSnapshotAsync(
        string projectName,
        string projectDirectory,
        Guid projectTaskId,
        string sessionTitle,
        string taskDescription,
        string mergeRequestUrl,
        string model,
        string? variant,
        string basePrompt,
        Action<OpenCodeChatReference> sessionCreated,
        CancellationToken cancellationToken);
}
