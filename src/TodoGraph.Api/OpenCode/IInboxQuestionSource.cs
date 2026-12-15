using TodoGraph.Application.Inbox;

namespace TodoGraph.Api.OpenCode;

/// <summary>Durable local questions share Inbox presentation, reply routes and notification transports with native questions.</summary>
public interface IInboxQuestionSource
{
    bool Owns(string requestId);
    Task<IReadOnlyList<OpenCodeInboxItem>> ListAsync(CancellationToken token);
    Task<OpenCodeInboxItem?> FindAsync(string requestId, CancellationToken token);
    // Owns atomic persistence of the answer and the local continuation; false means a stale request.
    Task<bool> ReplyAsync(InboxRequestReply reply, CancellationToken token);
}
