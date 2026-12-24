namespace SessionManagement.Persistence;

// At most two immutable, original-address steps of ONE wake, never independent retry intents.
internal sealed class StoredExternalInputWakeStep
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
