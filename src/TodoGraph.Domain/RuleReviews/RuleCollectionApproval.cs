using System.Text.Json.Serialization;

namespace TodoGraph.Domain.RuleReviews;

public sealed record CollectedRuleDecision(string RuleId, [property: JsonRequired] bool Accepted, string Reason, IReadOnlyList<RuleCollectionStageBinding> Stages);
public sealed record CollectedIssueDecision(int IssueIndex, string Resolution, string Reason);
public sealed record RuleCollectionApproval(Guid RequestId, [property: JsonRequired] int ExpectedCollectionRevision, [property: JsonRequired] int ExpectedBindingRevision,
    IReadOnlyList<CollectedRuleDecision> Rules, IReadOnlyList<CollectedIssueDecision> Issues, [property: JsonRequired] bool EmptySetApproved);

public static class RuleCollectionApprovals
{
    public static IReadOnlyList<CollectedProjectRule> Resolve(RuleCollectionInput input, IReadOnlySet<Guid> stageIds,
        RuleCollectionDraft draft, RuleCollectionApproval approval)
    {
        RuleCollection.Validate(draft.CollectionId, input, stageIds, draft);
        if (draft.Sources.Any(source => source.Status == "Blocked")) throw new ArgumentException("Заблокированный источник требует нового полноценного сбора, а не подтверждения частичного черновика.");
        if (approval is null || approval.RequestId == Guid.Empty || approval.ExpectedCollectionRevision < 0 || approval.ExpectedBindingRevision < 0 ||
            approval.Rules is null || approval.Issues is null || approval.Rules.Count != draft.Rules.Count || approval.Issues.Count != draft.Issues.Count)
            throw new ArgumentException("Нужны identity подтверждения и отдельное решение по каждому кандидату и замечанию.");
        if (approval.Rules.Any(rule => rule is null || string.IsNullOrWhiteSpace(rule.Reason) || rule.Reason.Length > 8000 ||
                draft.Rules.All(candidate => candidate.Id != rule.RuleId) || rule.Stages is null || rule.Stages.Count > stageIds.Count ||
                (rule.Accepted ? rule.Stages.Count == 0 : rule.Stages.Count != 0) ||
                rule.Stages.Any(stage => stage is null || !stageIds.Contains(stage.StageId) || string.IsNullOrWhiteSpace(stage.Reason) || stage.Reason.Length > 4000) ||
                rule.Stages.Select(stage => stage.StageId).Distinct().Count() != rule.Stages.Count) ||
            approval.Rules.Select(rule => rule.RuleId).Distinct(StringComparer.Ordinal).Count() != approval.Rules.Count)
            throw new ArgumentException("Принятому правилу нужны действительные этапы и основания; отклонённому — причина без привязок. Дубли и чужие кандидаты запрещены.");
        if (approval.Issues.Any(issue => issue is null || issue.IssueIndex < 0 || issue.IssueIndex >= draft.Issues.Count ||
                issue.Resolution is not ("Dismissed" or "ResolvedBySelection") || string.IsNullOrWhiteSpace(issue.Reason) || issue.Reason.Length > 8000) ||
            approval.Issues.Select(issue => issue.IssueIndex).Distinct().Count() != approval.Issues.Count)
            throw new ArgumentException("По каждому замечанию нужно уникальное явное решение с основанием.");
        foreach (var issue in approval.Issues.Where(issue => issue.Resolution == "ResolvedBySelection"))
            if (!draft.Issues[issue.IssueIndex].RuleIds.Any(id => approval.Rules.Any(rule => rule.RuleId == id && !rule.Accepted)))
                throw new ArgumentException("Разрешение замечания отбором требует отклонения хотя бы одного указанного кандидата; ошибочное замечание отклоняется отдельно с основанием.");
        var accepted = draft.Rules.Where(rule => approval.Rules.Single(decision => decision.RuleId == rule.Id).Accepted)
            .Select(rule => rule with { Stages = Array.AsReadOnly(approval.Rules.Single(decision => decision.RuleId == rule.Id).Stages.ToArray()), UnassignedReason = null }).ToArray();
        if ((accepted.Length == 0) != approval.EmptySetApproved) throw new ArgumentException("Пустой проектный набор требует отдельного подтверждения; оно не используется для непустого набора.");
        return Array.AsReadOnly(accepted);
    }
}
