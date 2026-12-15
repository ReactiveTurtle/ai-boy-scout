namespace ModuleContracts.Inbox;

/// <summary>Addressed read/reply over the publisher's existing AInbox text request. Not an approval or workflow executor.</summary>
public interface IInboxTextRequestReplies
{
    Task<InboxTextRequestDetails> GetAsync(long id, CancellationToken token);
    Task<InboxTextRequestDetails> ReplyAsync(long id, string text, CancellationToken token);
}

public sealed record InboxTextRequestDetails(long Id, string ExternalId, string Title, string Message, string Status, InboxTextReply? Reply);
