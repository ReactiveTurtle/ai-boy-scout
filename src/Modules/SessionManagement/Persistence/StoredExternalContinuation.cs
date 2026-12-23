namespace SessionManagement.Persistence;

// Operation journal, not a second session registry. Immutable tuple is never rebound or replayed.
internal sealed class StoredExternalContinuation
{
    public Guid RequestId { get; set; }
    public string Consumer { get; set; } = "";
    public Guid ProjectId { get; set; }
    public Guid LinkId { get; set; }
    public string SessionId { get; set; } = "";
    public string Directory { get; set; } = "";
    public string ExpectedIdleId { get; set; } = "";
    public string ExpectedAssistantId { get; set; } = "";
    public string Text { get; set; } = "";
    public string NativeMessageId { get; set; } = "";
    public string Version { get; set; } = "external-chat-conditional-continuation-v1";
    public string Fingerprint { get; set; } = "";
    // Historical original outcome; later observation must not rewrite Unknown to Sent.
    public string Phase { get; set; } = "Recorded";
    public string Code { get; set; } = "Recorded";
    public string? AckFingerprint { get; set; }
    public string? AckSource { get; set; }
    public long? AckAt { get; set; } // UTC Unix milliseconds; permits bounded indexed SQL witness-time checks.
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
