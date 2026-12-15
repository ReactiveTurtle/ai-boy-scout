namespace TodoGraph.Infrastructure.Persistence.Entities;

public sealed class StageRuleAttemptRoundRecord
{
    public Guid Id { get; set; }
    public Guid BatchId { get; set; }
    public Guid RequestId { get; set; }
    public long CreatedAt { get; set; }
    public string RequestJson { get; set; } = "";
    public string InputsJson { get; set; } = "";
    public string InputsSha256 { get; set; } = "";
    public string RoundSha256 { get; set; } = "";
}

public sealed class StageRuleCheckAttemptRecord
{
    public Guid Id { get; set; }
    public Guid RoundId { get; set; }
    public Guid CheckId { get; set; }
}
