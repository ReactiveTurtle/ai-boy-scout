namespace ModuleContracts.Inbox;

// Source/SessionId are caller-supplied attribution, never authentication or permission grants.
public sealed record PublishInboxNotification(string Source, string ExternalId, string Title, string Message, string? SessionId);
public sealed record InboxNotification(long Sequence, Guid Id, string Source, string ExternalId, string Title,
    string Message, string? SessionId, DateTimeOffset CreatedAt, DateTimeOffset? ReadAt);
public sealed record PublishInboxNotificationResult(InboxNotification Notification, bool Created);
public sealed record InboxNotificationPage(IReadOnlyList<InboxNotification> Items, long? NextBefore);

public interface IInboxNotifications
{
    Task<PublishInboxNotificationResult> PublishAsync(PublishInboxNotification request, CancellationToken token);
    Task<InboxNotification?> GetAsync(Guid id, CancellationToken token);
    Task<InboxNotificationPage> ListAsync(bool unreadOnly, int limit, long? before, CancellationToken token);
    Task<InboxNotification?> MarkReadAsync(Guid id, CancellationToken token);
}
