namespace SessionManagement.Persistence;

// External references are deliberately separate from managed `chats`: attaching must not
// claim TodoGraph creation/ownership or suppress external completion handling.
internal sealed class StoredExternalChat
{
    public Guid Id { get; set; }
    public string Consumer { get; set; } = "";
    public Guid ProjectId { get; set; }
    public string Directory { get; set; } = "";
    public string DirectoryKey { get; set; } = "";
    public string SessionId { get; set; } = "";
}
internal sealed class StoredExternalChatSend
{
    public Guid RequestId { get; set; }
    public Guid LinkId { get; set; }
    public string Text { get; set; } = "";
    public string State { get; set; } = "Recorded";
    public string? Error { get; set; }
    public int DecisionGeneration { get; set; }
    public long? DecisionId { get; set; }
    public bool DecisionUndelivered { get; set; }
}
