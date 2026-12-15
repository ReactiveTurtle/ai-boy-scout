namespace TodoGraph.Infrastructure.Persistence.Entities;

public sealed class StageRuleFindingRecheckDispatchRecord
{
    public Guid RecheckId { get; set; }
    public long CreatedAt { get; set; }
    public string ContractVersion { get; set; } = "";
    public string InputsSha256 { get; set; } = "";
    public string DispatchSha256 { get; set; } = "";
    public string Phase { get; set; } = "Queued";
    public Guid? ChatId { get; set; }
    public string? LeaseOwner { get; set; }
    public long LeaseUntil { get; set; }
    public long Epoch { get; set; }
    public string? Error { get; set; }
    public string? AnswerText { get; set; }
    public string? AnswerSha256 { get; set; }
}
