using System.Text.RegularExpressions;
using System.Text.Json.Serialization;

namespace TodoGraph.Domain.RuleReviews;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RuleVerificationKind { Source, Behavior, Execution }
public sealed record ProjectReviewRule(string Id, string Instruction, string SourcePath, string SourceQuote, RuleVerificationKind VerificationKind);
public sealed record RuleSource(string Path, string Content, string Sha256);
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RuleReviewBoundaryMode { ExplicitStages }
public sealed record RuleReviewBinding(Guid ProcessId, Guid EntryStageId, IReadOnlyList<Guid> ProtectedStageIds, string GraphFingerprint)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RuleReviewBoundaryMode? Mode { get; init; }
}
public sealed record ReviewInputFile(string Path, string Content, string Sha256);
public sealed record ReviewInputSnapshot(string Directory, string BaseCommit, string Fingerprint, IReadOnlyList<ReviewInputFile> Files, string Model, string? Variant, string ContractVersion);
public sealed record RuleReviewDecisionEvent(DateTimeOffset At, Guid? VerificationGenerationId, RuleReviewDecision Decision);

public static class ProjectReviewRules
{
    public const string CheckerContractVersion = "source-review-v1";
    public static void Validate(IReadOnlyList<ProjectReviewRule> rules, IReadOnlyList<RuleSource> sources, bool emptyApproved)
    {
        ArgumentNullException.ThrowIfNull(rules); ArgumentNullException.ThrowIfNull(sources);
        if (rules.Count > 100 || sources.Count is < 1 or > 50 || rules.Count == 0 && !emptyApproved)
            throw new ArgumentException("Утвердите 1–100 правил и 1–50 источников либо явно подтвердите пустой набор.");
        if (rules.Any(rule => rule is null || !Regex.IsMatch(rule.Id ?? "", "^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$") ||
                string.IsNullOrWhiteSpace(rule.Instruction) || rule.Instruction.Length > 16000 || string.IsNullOrWhiteSpace(rule.SourceQuote) || !Enum.IsDefined(rule.VerificationKind)) ||
            rules.Select(rule => rule.Id).Distinct(StringComparer.Ordinal).Count() != rules.Count)
            throw new ArgumentException("Нужны уникальные ID правил, инструкция и точная цитата источника.");
        if (sources.Any(source => source is null || string.IsNullOrWhiteSpace(source.Path) || string.IsNullOrWhiteSpace(source.Content) || string.IsNullOrWhiteSpace(source.Sha256)) ||
            sources.Select(source => source.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != sources.Count)
            throw new ArgumentException("Источники должны быть определены и не дублироваться.");
        foreach (var rule in rules)
            if (sources.SingleOrDefault(source => source.Path == rule.SourcePath)?.Content.Contains(rule.SourceQuote, StringComparison.Ordinal) != true)
                throw new ArgumentException($"Цитата правила {rule.Id} отсутствует в выбранной редакции источника.");
    }
}
