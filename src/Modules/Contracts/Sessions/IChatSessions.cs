using System.Text.Json.Nodes;

namespace ModuleContracts.Sessions;

public sealed record CreateChatRequest(string Title, string Directory, Guid? ParentChatId);
public sealed record ChatInfo(Guid ChatId, string Title, string Directory);
public sealed record ChatMessages(Guid ChatId, JsonArray Messages, string? NextCursor);

public interface IChatSessions
{
    Task<ChatInfo> CreateAsync(CreateChatRequest request, CancellationToken token);
    Task<ChatInfo?> GetAsync(Guid chatId, CancellationToken token);
    Task<ChatMessages?> ReadMessagesAsync(Guid chatId, int limit, string? cursor, CancellationToken token);
}
