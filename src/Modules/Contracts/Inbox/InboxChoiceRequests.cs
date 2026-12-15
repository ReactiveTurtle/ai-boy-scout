namespace ModuleContracts.Inbox;

/// <summary>AInbox owns addressed choices. Replies are not artifact approval; the workflow owner verifies that separately.</summary>
public interface IInboxChoiceRequests
{
    Task<InboxChoiceRequest> PublishAsync(PublishChoiceRequest request, CancellationToken token);
    Task<IReadOnlyList<InboxChoiceRequest>> ListAsync(string? status, CancellationToken token);
    Task<InboxChoiceRequest> ReplyAsync(long id, string optionId, CancellationToken token);
    Task ResolveAsync(long id, string optionId, string outcome, string? message, CancellationToken token);
    Task CancelAsync(long id, CancellationToken token);
}
public sealed record InboxChoiceOption(string Id, string Label, string? Description);
public sealed record PublishChoiceRequest(string ExternalId, string Title, string Message, string? SessionId, IReadOnlyList<InboxChoiceOption> Options);
public sealed record InboxChoiceReply(string OptionId, string? Comment, string Channel);
public sealed record InboxChoiceRequest(long Id, string ExternalId, string Status, InboxChoiceReply? Reply);
