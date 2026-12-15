namespace ModuleContracts.Inbox;

/// <summary>AInbox owns storage/delivery; the publishing application owns applying a reply.</summary>
public interface IInboxTextRequests
{
    Task<InboxTextRequest?> GetAsync(long id, CancellationToken token) => Task.FromException<InboxTextRequest?>(new NotSupportedException("Адресное чтение AInbox text request не поддерживается этим адаптером."));
    Task<InboxTextRequest> ReplyAsync(long id, string text, CancellationToken token) => Task.FromException<InboxTextRequest>(new NotSupportedException("Адресный ответ AInbox text request не поддерживается этим адаптером."));
    Task<InboxTextRequest> PublishAsync(PublishTextRequest request, CancellationToken token);
    Task<IReadOnlyList<InboxTextRequest>> ListAsync(string status, CancellationToken token);
    Task ResolveAsync(long id, string outcome, string? message, CancellationToken token);
    Task CancelAsync(long id, CancellationToken token);
}
public sealed record PublishTextRequest(string ExternalId, string Title, string Message, string? SessionId);
public sealed record InboxTextReply(string Text, string Channel);
public sealed record InboxTextRequest(long Id, string ExternalId, string Status, InboxTextReply? Reply);
