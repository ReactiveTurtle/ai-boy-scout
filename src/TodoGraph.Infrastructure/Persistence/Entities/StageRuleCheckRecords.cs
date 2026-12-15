namespace TodoGraph.Infrastructure.Persistence.Entities;

public sealed class StageRuleCheckBatchRecord
{
    public Guid Id { get; set; }
    public Guid RunId { get; set; }
    public Guid ExecutionId { get; set; }
    public string PlanHash { get; set; } = "";
    public string ContractVersion { get; set; } = "";
    public string AssignmentsSha256 { get; set; } = "";
    public long CreatedAt { get; set; }
}

public sealed class StageRuleCheckJobRecord
{
    public Guid Id { get; set; }
    public Guid BatchId { get; set; }
    public string RequirementKey { get; set; } = "";
}
