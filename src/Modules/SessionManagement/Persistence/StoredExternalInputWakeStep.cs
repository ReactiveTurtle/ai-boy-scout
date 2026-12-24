namespace SessionManagement.Persistence;

// At most two immutable, original-address steps of ONE wake, never independent retry intents.
internal sealed class StoredExternalInputWakeStep : IInputWakeStepJournal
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
internal interface IInputWakeStepJournal
{
    string SessionId { get; set; }
    string InputId { get; set; }
    int Step { get; set; }
    string Delivery { get; set; }
    string Revision { get; set; }
    string Fingerprint { get; set; }
    string Phase { get; set; }
    DateTimeOffset CreatedAt { get; set; }
    DateTimeOffset UpdatedAt { get; set; }
}
