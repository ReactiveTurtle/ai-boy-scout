using System.Text.Json;
using System.Text.Json.Serialization;
using TodoGraph.Domain.RuleReviews;

namespace TodoGraph.Api.RuleReviews;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record StageRuleSelectedFile([property: JsonRequired] string Path, [property: JsonRequired] string Sha256);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateStageRuleAttempts(
    [property: JsonRequired] Guid RequestId,
    [property: JsonRequired] string ExpectedPlanHash,
    [property: JsonRequired] string ExpectedStateHash,
    [property: JsonRequired] string Model,
    [property: JsonRequired] string? Variant,
    [property: JsonRequired] StageRuleSelectedFile[] Files);

public sealed record StageRuleAttemptInputs(string ContractVersion, string PlanHash, string StateHash, string WorkingDirectory,
    string Model, string? Variant, JsonElement Materials, RuleSource[] Files);
public sealed record StageRuleAttemptIdentity(Guid AttemptId, Guid CheckId, string RequirementKey);
public sealed record StageRuleAttemptRoundView(Guid Id, Guid RequestId, Guid BatchId, DateTimeOffset CreatedAt,
    string InputsSha256, StageRuleCheckPlan Plan, StageRuleAttemptInputs Inputs, IReadOnlyList<StageRuleAttemptIdentity> Attempts);
