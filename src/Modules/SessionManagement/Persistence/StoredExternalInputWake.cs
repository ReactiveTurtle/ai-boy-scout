namespace SessionManagement.Persistence;

// One immutable operation per ORIGINAL native input, shared across links/aliases. No replacement UUID.
internal sealed class StoredExternalInputWake : IInputWakeJournal
{
    public string SessionId { get; set; } = "";
    public string InputId { get; set; } = "";
    public string Consumer { get; set; } = "";
    public Guid ProjectId { get; set; }
    public Guid LinkId { get; set; }
    public string Directory { get; set; } = "";
    public string Revision { get; set; } = "";
    public string Fingerprint { get; set; } = "";
    public string Phase { get; set; } = "Recorded";
    public string Code { get; set; } = "Recorded";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
// Common owner pipeline, distinct EF entities/tables: a retry NEVER updates its original journal.
internal interface IInputWakeJournal
{
    string SessionId { get; set; }
    string InputId { get; set; }
    string Consumer { get; set; }
    Guid ProjectId { get; set; }
    Guid LinkId { get; set; }
    string Directory { get; set; }
    string Revision { get; set; }
    string Fingerprint { get; set; }
    string Phase { get; set; }
    string Code { get; set; }
    DateTimeOffset CreatedAt { get; set; }
    DateTimeOffset UpdatedAt { get; set; }
}
