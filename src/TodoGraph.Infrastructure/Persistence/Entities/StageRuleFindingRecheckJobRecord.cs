namespace TodoGraph.Infrastructure.Persistence.Entities;

public sealed class StageRuleFindingRecheckJobRecord
{
    public Guid Id { get; set; }
    public Guid ClaimId { get; set; }
    public Guid RequestId { get; set; }
    public long CreatedAt { get; set; }
    public string ContractVersion { get; set; } = "";
    public string InputContractVersion { get; set; } = "";
    public string ReportContractVersion { get; set; } = "";
    public string InputsSha256 { get; set; } = "";
    public string RequestJson { get; set; } = "";
    public string JobSha256 { get; set; } = "";
}
