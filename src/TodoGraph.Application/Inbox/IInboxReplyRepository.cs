namespace TodoGraph.Application.Inbox;

public sealed record InboxRequestIdentity(string Id, string Kind, string SessionId, string ProjectDirectory, string Fingerprint);
public sealed record InboxRequestReply(InboxRequestIdentity Request, string Text, bool Rejected, IReadOnlyList<string[]> Answers);

public interface IInboxReplyRepository
{
    Task RecordAsync(InboxRequestReply reply, CancellationToken cancellationToken);
    Task<InboxRequestReply?> FindAsync(InboxRequestIdentity request, CancellationToken cancellationToken);
}
