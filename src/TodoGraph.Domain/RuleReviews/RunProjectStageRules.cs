using System.Text.RegularExpressions;
using TodoGraph.Domain.Processes;

namespace TodoGraph.Domain.RuleReviews;

public sealed record PublishedProjectStageRuleReference(Guid Id, int Number, Guid CollectionId, int CollectionRevision,
    int ProcessRevision, string InputFingerprint);
public sealed record RunRuleSourceEdition(string Path, string ScopePath, string Sha256, int Characters);
// Null snapshot means legacy unknown. A snapshot with Version=null explicitly pins "not published".
public sealed record RunProjectStageRules(Guid RunId, Guid ProjectId, Guid ProcessId, long CapturedAt,
    PublishedProjectStageRuleReference? Version, IReadOnlyList<RunRuleSourceEdition> Sources, IReadOnlyList<CollectedProjectRule> Rules)
{
    public RunProjectStageRules CopyFor(Guid runId, ProcessSnapshot process)
    {
        if (RunId != runId || ProjectId == Guid.Empty || ProcessId != process.ProcessId || CapturedAt <= 0 || Sources is null || Rules is null ||
            Sources.Count > 50 || Rules.Count > 100 || (Version is null && (Sources.Count != 0 || Rules.Count != 0)))
            throw new ArgumentException("Проектный снимок не принадлежит запуску или содержит некорректный набор.");
        if (Version is { } version && (version.Id == Guid.Empty || version.CollectionId == Guid.Empty || version.Number < 1 ||
                version.CollectionRevision < 0 || version.ProcessRevision != process.DefinitionRevision || !Hash(version.InputFingerprint) || Sources.Count == 0))
            throw new ArgumentException("Повреждено происхождение проектной версии запуска.");
        if (Sources.Any(source => source is null || source.Path == "." || !RuleCollection.Scope(source.Path) || !RuleCollection.Scope(source.ScopePath) || !Hash(source.Sha256) || source.Characters < 0) ||
            Sources.Select(source => source.Path).Distinct(StringComparer.Ordinal).Count() != Sources.Count)
            throw new ArgumentException("Некорректные редакции источников проектного снимка.");
        var stageIds = process.Blocks.SelectMany(block => block.Stages).Select(stage => stage.StageId).ToHashSet();
        if (Rules.Any(rule => rule is null || !Regex.IsMatch(rule.Id ?? "", "^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$") ||
                string.IsNullOrWhiteSpace(rule.Instruction) || rule.Instruction.Length > 16000 || !Enum.IsDefined(rule.VerificationKind) || !RuleCollection.Scope(rule.ScopePath) ||
                rule.UnassignedReason is not null || rule.Stages is null || rule.Stages.Count == 0 ||
                rule.Stages.Any(stage => stage is null || !stageIds.Contains(stage.StageId) || string.IsNullOrWhiteSpace(stage.Reason) || stage.Reason.Length > 4000) ||
                rule.Stages.Select(stage => stage.StageId).Distinct().Count() != rule.Stages.Count || rule.Citations is null || rule.Citations.Count is < 1 or > 20) ||
            Rules.Select(rule => rule.Id).Distinct(StringComparer.Ordinal).Count() != Rules.Count)
            throw new ArgumentException("Некорректные правила или чужие этапы проектного снимка.");
        foreach (var rule in Rules)
            foreach (var citation in rule.Citations)
            {
                var source = citation is null ? null : Sources.SingleOrDefault(source => source.Path == citation.Path);
                if (source is null || citation is null || citation.Offset < 0 || citation.Length is < 1 or > 16000 || citation.Quote is null ||
                    citation.Length != citation.Quote.Length || (long)citation.Offset + citation.Length > source.Characters ||
                    source.ScopePath != "." && rule.ScopePath != source.ScopePath && !rule.ScopePath.StartsWith(source.ScopePath + "/", StringComparison.Ordinal))
                    throw new ArgumentException("Цитата или область не соответствует источнику закреплённого правила.");
            }
        return this with { Sources = Array.AsReadOnly(Sources.ToArray()), Rules = Array.AsReadOnly(Rules.Select(rule => rule with
            { Citations = Array.AsReadOnly(rule.Citations.ToArray()), Stages = Array.AsReadOnly(rule.Stages.ToArray()) }).ToArray()) };
    }
    private static bool Hash(string? value) => value is { Length: 64 } && value.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');
}
