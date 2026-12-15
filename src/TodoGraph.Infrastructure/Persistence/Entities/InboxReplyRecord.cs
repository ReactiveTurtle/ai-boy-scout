namespace TodoGraph.Infrastructure.Persistence.Entities;

public sealed class InboxReplyRecord
{
    public string Id { get; set; } = string.Empty;
    public string ReplyJson { get; set; } = string.Empty;
}
