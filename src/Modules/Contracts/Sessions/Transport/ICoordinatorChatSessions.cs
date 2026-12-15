using System.Text.Json.Nodes;

namespace ModuleContracts.Sessions.Transport;

/// <summary>Host-only coordinator adoption. Not imported into isolated plugin DI.
/// Caller must resolve the real product owner and serialize against its pending dialogue.</summary>
public interface ICoordinatorChatSessions
{
    Task<CoordinatorChat?> ReadAsync(string consumer, Guid projectId, Guid ownerId, string directory, CancellationToken token);
    Task<CoordinatorChat> AttachAsync(string consumer, Guid projectId, Guid ownerId, string directory, Guid requestId, string sessionId, CoordinatorChatRole role, CancellationToken token);
    Task<CoordinatorChat> DecideAsync(string consumer, Guid projectId, Guid ownerId, string directory, Guid requestId, long decisionId, string option, CancellationToken token);
    Task<CoordinatorChat> CheckAsync(string consumer, Guid projectId, Guid ownerId, string directory, Guid requestId, CancellationToken token);
    Task<JsonObject> MessagesAsync(string consumer, Guid projectId, Guid ownerId, string directory, string? cursor, CancellationToken token);
    Task DemandAsync(string consumer, Guid projectId, Guid ownerId, string directory, Guid chatId, CancellationToken token);
    Task<CoordinatorChat> RequestRepairAsync(string consumer, Guid projectId, Guid ownerId, string directory, CancellationToken token);
}

public sealed record CoordinatorChat(Guid RequestId, Guid OwnerId, Guid ChatId, string SessionId, string Title,
    string State, string? Error, long? DecisionId, bool DecisionUndelivered);
public sealed record CoordinatorChatRole(string InstructionKey, string Instructions);
