using System.Text.Json.Serialization;

namespace TodoGraph.Domain.RuleReviews;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum StageRuleHumanDecisionKind { NotApplicableConfirmed, FindingRejected, RiskAccepted, NeedsFix }

public static class StageRuleHumanDecisions
{
    public static StageRuleHumanDecisionKind Kind(string value) => Enum.GetNames<StageRuleHumanDecisionKind>().Contains(value, StringComparer.Ordinal)
        ? Enum.Parse<StageRuleHumanDecisionKind>(value) : throw new ArgumentException("Неизвестное решение оператора.");

    public static void Demand(StageRuleReport report, Guid? findingId, StageRuleHumanDecisionKind kind, string reason)
    {
        if (!Enum.IsDefined(kind) || string.IsNullOrWhiteSpace(reason) || reason.Length > 16000 || findingId == Guid.Empty)
            throw new ArgumentException("Нужны допустимый вид решения, точный subject и непустое ограниченное основание.");
        if (report.Outcome == RuleCheckOutcome.NotApplicable && kind == StageRuleHumanDecisionKind.NotApplicableConfirmed && findingId is null) return;
        if (report.Outcome == RuleCheckOutcome.Violation && kind is StageRuleHumanDecisionKind.FindingRejected or StageRuleHumanDecisionKind.RiskAccepted or StageRuleHumanDecisionKind.NeedsFix &&
            findingId is { } id && report.Findings.Any(item => item.Id == id)) return;
        throw new ArgumentException("Решение не соответствует исходу отчёта или его точной находке.");
    }
}
