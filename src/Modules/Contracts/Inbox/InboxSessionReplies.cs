using System.Text.Json.Serialization;

namespace ModuleContracts.Inbox;

// Described only by the trusted completion owner. Caller-supplied notification attribution is not a reply target.
public sealed record InboxSessionCompletion(string Outcome, DateTimeOffset CompletedAt, [property: JsonIgnore] string Directory,
    string? FullMessage, string? ReplyText, string ReplyStatus);
public sealed record ReplyToInboxSession(string Text);

public interface IInboxSessionReplies
{
    Task<IReadOnlyDictionary<Guid, InboxSessionCompletion>> DescribeAsync(IReadOnlyList<Guid> notificationIds, CancellationToken token);
    Task<bool> ReplyAsync(Guid notificationId, string text, CancellationToken token);
}
