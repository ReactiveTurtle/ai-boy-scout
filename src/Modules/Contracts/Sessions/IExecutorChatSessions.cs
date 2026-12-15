namespace ModuleContracts.Sessions;

/// <summary>Trusted host admission only; not exposed by POST /api/chats. Inherits project/agent permissions, never grants allow overrides.</summary>
public interface IExecutorChatSessions
{
    Task<ChatInfo> CreateExecutorAsync(string title, string directory, CancellationToken token);
}
