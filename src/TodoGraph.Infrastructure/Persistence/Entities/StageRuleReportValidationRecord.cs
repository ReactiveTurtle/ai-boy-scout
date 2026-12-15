namespace TodoGraph.Infrastructure.Persistence.Entities;

public sealed class StageRuleReportValidationRecord
{
    public Guid AttemptId { get; set; }
    public Guid RoundId { get; set; }
    public Guid ChatId { get; set; }
    public long CreatedAt { get; set; }
    public string ContractVersion { get; set; } = "";
    public string InputsSha256 { get; set; } = "";
    public string AnswerSha256 { get; set; } = "";
    public string SourceAnswerSha256 { get; set; } = "";
    public string StructuralStatus { get; set; } = "";
    public string? ReportJson { get; set; }
    public string? ErrorCode { get; set; }
    public string ReceiptSha256 { get; set; } = "";
}
