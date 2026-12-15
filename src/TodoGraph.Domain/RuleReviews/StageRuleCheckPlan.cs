using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using TodoGraph.Domain.Processes;

namespace TodoGraph.Domain.RuleReviews;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum StageRuleOrigin { Stage, Project }
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ProjectRuleSelection { LegacyUnknown, NotPublished, Published }

public sealed record StageRuleRequirement(string Key, StageRuleOrigin Origin, string RuleId, string Instruction,
    RuleVerificationKind? VerificationKind, string? ScopePath, IReadOnlyList<RuleCollectionCitation> Citations, string? ApplicabilityReason);
public sealed record StageRuleCheckAssignment(string RequirementKey, Guid CheckId);

/// <summary>Host-derived requirements, not an LLM-selected subset. No outcome, approval or transition permission.</summary>
public sealed class StageRuleCheckPlan
{
    public const string CurrentContract = "stage-rule-plan-v1";
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private StageRuleCheckPlan(ProcessRun run, ProcessRunStageExecution execution, IReadOnlyList<StageRuleRequirement> requirements)
    {
        RunId = run.Id; ProcessId = run.Snapshot.ProcessId;
        StageId = execution.StageId; ExecutionId = execution.Id; ExecutionNumber = execution.ExecutionNumber;
        ProjectSelection = run.ProjectStageRules is null ? ProjectRuleSelection.LegacyUnknown : run.ProjectStageRules.Version is null
            ? ProjectRuleSelection.NotPublished : ProjectRuleSelection.Published;
        ProjectVersion = run.ProjectStageRules?.Version;
        ProjectSetExplicitlyEmpty = ProjectVersion is not null && run.ProjectStageRules!.Rules.Count == 0;
        Requirements = requirements;
        Hash = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        {
            ContractVersion, RunId, ProcessId, StageId, ExecutionId, ExecutionNumber,
            ProjectSelection, ProjectVersion, ProjectSetExplicitlyEmpty, Requirements,
        }, Json))).ToLowerInvariant();
    }
    public string ContractVersion => CurrentContract;
    public string Hash { get; }
    public Guid RunId { get; }
    public Guid ProcessId { get; }
    public Guid StageId { get; }
    public Guid ExecutionId { get; }
    public int ExecutionNumber { get; }
    public ProjectRuleSelection ProjectSelection { get; }
    public PublishedProjectStageRuleReference? ProjectVersion { get; }
    public bool ProjectSetExplicitlyEmpty { get; }
    public IReadOnlyList<StageRuleRequirement> Requirements { get; }

    public static StageRuleCheckPlan ForExecution(ProcessRun run, Guid executionId)
    {
        ArgumentNullException.ThrowIfNull(run);
        var execution = run.StageExecutions.SingleOrDefault(item => item.Id == executionId)
            ?? throw new ArgumentException("Исполнение не принадлежит запуску.");
        var reference = run.Snapshot.Blocks.Single(block => block.BlockId == execution.BlockId).Stages.Single(stage => stage.StageId == execution.StageId);
        var stage = run.Snapshot.StageSnapshots.Single(snapshot => snapshot.Hash == reference.StageHash);
        var requirements = new List<StageRuleRequirement>();
        foreach (var rule in stage.Rules)
            requirements.Add(new("stage:" + rule.Id, StageRuleOrigin.Stage, rule.Id, rule.Instruction, null, null, [], null));
        foreach (var rule in run.ProjectStageRules?.Rules ?? [])
        {
            var binding = rule.Stages.SingleOrDefault(item => item.StageId == execution.StageId);
            if (binding is null) continue;
            requirements.Add(new("project:" + rule.Id, StageRuleOrigin.Project, rule.Id, rule.Instruction, rule.VerificationKind,
                rule.ScopePath, Array.AsReadOnly(rule.Citations.ToArray()), binding.Reason));
        }
        // Never deduplicate by text or RuleId: source namespaces are separate obligations.
        return new(run, execution, requirements.AsReadOnly());
    }

    public void DemandExactAssignments(string expectedPlanHash, IReadOnlyList<StageRuleCheckAssignment> assignments)
    {
        if (expectedPlanHash != Hash) throw new InvalidOperationException("Назначения относятся к другому плану проверок.");
        if (assignments is null || assignments.Count != Requirements.Count || assignments.Any(item => item is null || item.CheckId == Guid.Empty ||
                Requirements.All(rule => rule.Key != item.RequirementKey)) ||
            assignments.Select(item => item.RequirementKey).Distinct(StringComparer.Ordinal).Count() != assignments.Count ||
            assignments.Select(item => item.CheckId).Distinct().Count() != assignments.Count)
            throw new ArgumentException("Каждому пункту плана нужна ровно одна отдельная проверка: пропуски, чужие ключи и дубли запрещены.");
    }
}
