namespace SessionManagement.Persistence;

internal sealed class StoredUserChatCreation
{
    public Guid RequestId { get; set; }
    public string Consumer { get; set; } = "";
    public Guid ProjectId { get; set; }
    public string Title { get; set; } = "";
    public string Directory { get; set; } = "";
    public string Model { get; set; } = "";
    public string? Variant { get; set; }
    public string NativeId { get; set; } = "";
    public Guid? ChatId { get; set; }
    public string State { get; set; } = "Pending";
    public string? Error { get; set; }
    public int DecisionGeneration { get; set; }
    public long? DecisionId { get; set; }
    public bool DecisionUndelivered { get; set; }
    public bool DecisionResolved { get; set; }
}
