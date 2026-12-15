using System.Text.RegularExpressions;

namespace TodoGraph.Domain.RuleReviews;

public sealed record RuleCollectionSource(string Path, string ScopePath, string Content, string Sha256);
public sealed record RuleCollectionInput(string Directory, Guid ProcessId, int ProcessRevision, string ProcessSourceText,
    IReadOnlyList<RuleCollectionSource> Sources, string Model, string? Variant, string ContractVersion, string Fingerprint);
public sealed record RuleCollectionCitation(string Path, int Offset, int Length, string Quote);
public sealed record RuleCollectionStageBinding(Guid StageId, string Reason);
public sealed record CollectedProjectRule(string Id, string Instruction, RuleVerificationKind VerificationKind, string ScopePath,
    IReadOnlyList<RuleCollectionCitation> Citations, IReadOnlyList<RuleCollectionStageBinding> Stages, string? UnassignedReason);
public sealed record RuleCollectionSourceReview(string Path, string Status, string Summary);
public sealed record RuleCollectionIssue(string Kind, IReadOnlyList<string> RuleIds, string Description);
public sealed record RuleCollectionDraft(Guid CollectionId, IReadOnlyList<CollectedProjectRule> Rules,
    IReadOnlyList<RuleCollectionSourceReview> Sources, IReadOnlyList<RuleCollectionIssue> Issues);

/// <summary>Structural validation only. Real citations do not prove complete/correct semantic extraction.</summary>
public static class RuleCollection
{
    public const string ContractVersion = "rule-collection-v1";

    public static void Validate(Guid collectionId, RuleCollectionInput input, IReadOnlySet<Guid> stageIds, RuleCollectionDraft draft)
    {
        if (draft is null || draft.CollectionId != collectionId || draft.Rules is null || draft.Sources is null || draft.Issues is null ||
            draft.Rules.Count > 100 || draft.Issues.Count > 100 || draft.Sources.Count != input.Sources.Count)
            throw new ArgumentException("Черновик не принадлежит сбору либо содержит неполный/чрезмерный набор данных.");
        if (draft.Rules.Any(rule => rule is null || !Regex.IsMatch(rule.Id ?? "", "^[A-Za-z0-9][A-Za-z0-9_.-]{0,63}$")) ||
            draft.Rules.Select(rule => rule.Id).Distinct(StringComparer.Ordinal).Count() != draft.Rules.Count)
            throw new ArgumentException("Кандидатам правил нужны уникальные постоянные ID.");
        foreach (var rule in draft.Rules)
        {
            if (!Text(rule.Instruction, 16000) || !Enum.IsDefined(rule.VerificationKind) || !Scope(rule.ScopePath) ||
                rule.Citations is null || rule.Citations.Count is < 1 or > 20 || rule.Stages is null || rule.Stages.Count > stageIds.Count)
                throw new ArgumentException($"Некорректное правило {rule.Id} или отсутствует его источник.");
            foreach (var citation in rule.Citations)
            {
                if (citation is null) throw new ArgumentException("Пустая цитата правила.");
                var source = input.Sources.SingleOrDefault(source => source.Path == citation.Path);
                if (source is null || citation.Offset < 0 || citation.Length is < 1 or > 16000 ||
                    (long)citation.Offset + citation.Length > source.Content.Length ||
                    source.Content.Substring(citation.Offset, citation.Length) != citation.Quote)
                    throw new ArgumentException($"Цитата правила {rule.Id} отсутствует в закреплённом источнике.");
                if (source.ScopePath != "." && rule.ScopePath != source.ScopePath && !rule.ScopePath.StartsWith(source.ScopePath + "/", StringComparison.Ordinal))
                    throw new ArgumentException($"Правило {rule.Id} расширяет область вложенного источника.");
            }
            if (rule.Stages.Any(stage => stage is null || !stageIds.Contains(stage.StageId) || !Text(stage.Reason, 4000)) ||
                rule.Stages.Select(stage => stage.StageId).Distinct().Count() != rule.Stages.Count ||
                (rule.Stages.Count == 0 ? !Text(rule.UnassignedReason, 4000) : rule.UnassignedReason is not null))
                throw new ArgumentException($"У правила {rule.Id} чужой этап, нет основания привязки или причины её отсутствия.");
        }
        if (draft.Sources.Any(source => source is null || !Text(source.Summary, 4000) ||
                source.Status is not ("RulesExtracted" or "NoRules" or "Blocked") || input.Sources.All(item => item.Path != source.Path)) ||
            draft.Sources.Select(source => source.Path).Distinct(StringComparer.Ordinal).Count() != draft.Sources.Count)
            throw new ArgumentException("Каждый выбранный источник должен иметь ровно один явный исход разбора.");
        foreach (var source in draft.Sources)
        {
            var referenced = draft.Rules.Any(rule => rule.Citations.Any(citation => citation.Path == source.Path));
            if (source.Status == "RulesExtracted" && !referenced || source.Status == "NoRules" && referenced)
                throw new ArgumentException("Исход разбора источника противоречит извлечённым правилам.");
        }
        foreach (var issue in draft.Issues)
            if (issue is null || issue.Kind is not ("Conflict" or "DuplicateCandidate" or "Unclear") || !Text(issue.Description, 8000) ||
                issue.RuleIds is null || issue.RuleIds.Count > 100 || issue.RuleIds.Distinct(StringComparer.Ordinal).Count() != issue.RuleIds.Count ||
                issue.RuleIds.Any(id => draft.Rules.All(rule => rule.Id != id)))
                throw new ArgumentException("Неоднозначность или конфликт ссылается на неизвестное правило либо не содержит пояснения.");
    }

    private static bool Text(string? text, int maximum) => !string.IsNullOrWhiteSpace(text) && text.Length <= maximum;
    internal static bool Scope(string? path) => path == "." || !string.IsNullOrWhiteSpace(path) && path.Length <= 512 &&
        !path.Any(char.IsControl) && path.IndexOfAny([':', '\\', '*', '?', '<', '>', '|', '"']) < 0 &&
        path.Split('/').All(part => part is not ("" or "." or "..") && !part.Equals(".git", StringComparison.OrdinalIgnoreCase));
}
