namespace ModuleContracts.Inbox;

public sealed record InboxNativePermission(long Id, string RequestId, string SessionId, string Action,
    IReadOnlyList<string> Resources, string? Reason, string State, string? Decision, bool TelegramDelivered,
    IReadOnlyDictionary<string, string>? Parameters = null, bool CanReconcile = false);

/// <summary>Native read-only requests and durable rejection receipts owned by AInbox. A read never approves on behalf of a user.</summary>
public interface IInboxNativePermissions
{
    Task<IReadOnlyList<InboxNativePermission>> ListAsync(string sessionId, CancellationToken token);
    Task<InboxNativePermission> ReplyAsync(string sessionId, long id, string decision, CancellationToken token);
}
