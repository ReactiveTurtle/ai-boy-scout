namespace SessionManagement.Persistence;

// Unique child of ONE immutable NotSent; no caller-selected attempt UUID or replacement of history.
internal sealed class StoredExternalInputWakeRetry : IInputWakeJournal
{
    public string SessionId { get; set; } = "";
    public string InputId { get; set; } = "";
    public string Consumer { get; set; } = "";
    public Guid ProjectId { get; set; }
    public Guid LinkId { get; set; }
    public string Directory { get; set; } = "";
    public string Revision { get; set; } = "";
    public string OriginalFingerprint { get; set; } = "";
    public string ApprovalReference { get; set; } = "";
    public string Fingerprint { get; set; } = "";
    public string Phase { get; set; } = "Recorded";
    public string Code { get; set; } = "Recorded";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
internal sealed class StoredExternalInputWakeRetryStep : IInputWakeStepJournal
{
    public string SessionId { get; set; } = "";
    public string InputId { get; set; } = "";
    public int Step { get; set; }
    public string Delivery { get; set; } = "";
    public string Revision { get; set; } = "";
    public string Fingerprint { get; set; } = "";
    public string Phase { get; set; } = "Submitting";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
