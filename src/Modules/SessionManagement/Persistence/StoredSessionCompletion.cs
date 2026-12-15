namespace SessionManagement.Persistence;

internal sealed class StoredSessionCompletion
{
    public Guid Id { get; set; }
    public string SessionId { get; set; } = "";
    public string IdleMessageId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Directory { get; set; } = "";
    public string Outcome { get; set; } = "";
    public string Message { get; set; } = "";
    public long CompletedAt { get; set; }
    public Guid? NotificationId { get; set; }
    public string? ReplyText { get; set; }
    public string? ReplyMessageId { get; set; }
    public long? RepliedAt { get; set; }
}

internal sealed class SessionCompletionCheckpoint
{
    public int Id { get; set; }
    public long ScannedAt { get; set; }
    public long EnabledAt { get; set; }
}
