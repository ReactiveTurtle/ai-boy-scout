namespace TodoGraph.Infrastructure.Persistence.Entities;

// Durable admission and receipts only. Native handles and process ownership stay in TaskApplicationRuntime.
public sealed class ApplicationLaunchAttemptRecord
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid TaskId { get; set; }
    public string ComponentKey { get; set; } = string.Empty;
    public Guid RuntimeId { get; set; }
    public string PluginId { get; set; } = string.Empty;
    public long BindingRevision { get; set; }
    public string ProfileVersion { get; set; } = string.Empty;
    public string WorktreePath { get; set; } = string.Empty;
    public string IntentJson { get; set; } = string.Empty;
    public string State { get; set; } = "Reserved";
    public int ReceivedHandles { get; set; }
    public long Revision { get; set; }
    public string? Error { get; set; }
    public string? RecoveryJson { get; set; }
    public bool RecoveryPending { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
