namespace TodoGraph.Infrastructure.Persistence.Entities;

public sealed class VkSettingsRecord
{
    public int Id { get; set; }
    public string ProtectedToken { get; set; } = string.Empty;
    public long GroupId { get; set; }
    public string GroupName { get; set; } = string.Empty;
    public long? PeerId { get; set; }
    public string? BindingCode { get; set; }
    public DateTimeOffset? BindingExpiresAt { get; set; }
    public string? LongPollTs { get; set; }
    public string? AppUrl { get; set; }
    public string? LastError { get; set; }
    public string ConnectionId { get; set; } = string.Empty;
}

public sealed class VkDeliveryRecord
{
    public string Id { get; set; } = string.Empty;
    public DateTimeOffset SentAt { get; set; }
}

public sealed class VkInteractionRecord
{
    public string Id { get; set; } = string.Empty;
    public string ConnectionId { get; set; } = string.Empty;
    public long PeerId { get; set; }
    public long MessageId { get; set; }
    public string RequestJson { get; set; } = string.Empty;
    public string StateJson { get; set; } = string.Empty;
    public long? LastMessageId { get; set; }
    public bool Completed { get; set; }
    public bool NeedsPrompt { get; set; }
    public bool NeedsEdit { get; set; }
    public bool ResolutionSynced { get; set; }
}
