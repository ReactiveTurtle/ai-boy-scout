namespace ModuleContracts.Sessions;

/// <summary>Read-only catalog of registered chats, never arbitrary native sessions.</summary>
public interface IChatSessionCatalog
{
    Task<RegisteredChatPage> ListAsync(int limit, int offset, CancellationToken token);
}

public sealed record RegisteredChatSummary(Guid ChatId, string? Title, string? Directory,
    string State, DateTimeOffset? UpdatedAt, string? Model, string? Error);
public sealed record RegisteredChatPage(IReadOnlyList<RegisteredChatSummary> Items, int? NextOffset,
    DateTimeOffset ObservedAt);
