namespace SessionManagement.Persistence;

internal sealed class StoredCoordinatorChat
{
    public Guid OwnerId { get; set; }
    public string Consumer { get; set; } = "";
    public Guid ProjectId { get; set; }
    public Guid RequestId { get; set; }
    public Guid ChatId { get; set; }
    public Guid LinkId { get; set; }
    public string SessionId { get; set; } = "";
    public string Directory { get; set; } = "";
    public string Title { get; set; } = "";
    public string OriginalPermissions { get; set; } = "null";
    public string? HistoryThroughId { get; set; }
    public string InstructionKey { get; set; } = "";
    public string Instructions { get; set; } = "";
    public string State { get; set; } = "Preparing";
    public string? Error { get; set; }
    public long? DecisionId { get; set; }
    public int DecisionGeneration { get; set; }
    public bool DecisionUndelivered { get; set; }
}
