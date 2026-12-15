using System.Text.Json.Serialization;

namespace TodoGraph.Domain.RuleReviews;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RuleCheckOutcome { NoViolation, Violation, NotApplicable, Blocked }
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum RuleReviewDecisionKind { NotApplicableConfirmed, FindingRejected, RiskAccepted, FixVerified }
public sealed record RuleCheckAssignment(string RuleId, Guid AttemptId);
public sealed record RuleReviewEvidence(string Path, int Offset, int Length);
public sealed record RuleReviewFinding(Guid Id, string Description, RuleReviewEvidence Location);
public sealed record RuleCheckReport(string RuleId, Guid AttemptId, RuleCheckOutcome Outcome, string Summary,
    IReadOnlyList<RuleReviewEvidence> Evidence, IReadOnlyList<RuleReviewFinding> Findings);
public sealed record RuleReviewDecision(string RuleId, Guid? FindingId, RuleReviewDecisionKind Kind, string Reason);
public sealed record RuleReviewCoverage(Guid GenerationId, string RuleSetRevision, string InputFingerprint,
    bool SourcesCurrent, bool InputsCurrent, IReadOnlyList<RuleCheckReport> Reports,
    IReadOnlyList<RuleReviewDecision> Decisions, IReadOnlyList<Guid> UnresolvedPriorFindingIds);
public sealed record RuleReviewBlocker(string Code, string? RuleId, string Message);
public sealed record RuleReviewGateResult(IReadOnlyList<RuleReviewBlocker> Blockers, bool AllowedWithExceptions)
{
    public bool Allowed => Blockers.Count == 0;
}

/// <summary>Host-owned expectations, never inferred from the subset returned by a model.</summary>
public sealed class RuleReviewPlan
{
    public RuleReviewPlan(Guid generationId, string ruleSetRevision, string inputFingerprint,
        IEnumerable<RuleCheckAssignment> checks, bool emptySetApproved)
    {
        if (generationId == Guid.Empty || string.IsNullOrWhiteSpace(ruleSetRevision) || string.IsNullOrWhiteSpace(inputFingerprint))
            throw new ArgumentException("A review needs generation, rule revision and input identity.");
        ArgumentNullException.ThrowIfNull(checks);
        var copy = checks.ToArray();
        if (copy.Any(item => item is null || string.IsNullOrWhiteSpace(item.RuleId) || item.AttemptId == Guid.Empty) ||
            copy.Select(item => item.RuleId).Distinct(StringComparer.Ordinal).Count() != copy.Length ||
            copy.Select(item => item.AttemptId).Distinct().Count() != copy.Length)
            throw new ArgumentException("Review assignments need unique nonempty rules and attempt IDs.");
        GenerationId = generationId; RuleSetRevision = ruleSetRevision; InputFingerprint = inputFingerprint;
        Checks = Array.AsReadOnly(copy); EmptySetApproved = emptySetApproved;
    }
    public Guid GenerationId { get; }
    public string RuleSetRevision { get; }
    public string InputFingerprint { get; }
    public IReadOnlyList<RuleCheckAssignment> Checks { get; }
    public bool EmptySetApproved { get; }
}

/// <summary>Pure coverage evaluation. Inputs must be loaded and fenced by the trusted persistence boundary.</summary>
public static class RuleReviewGate
{
    public static RuleReviewGateResult Evaluate(RuleReviewPlan plan, RuleReviewCoverage coverage)
    {
        ArgumentNullException.ThrowIfNull(plan); ArgumentNullException.ThrowIfNull(coverage);
        var blockers = new List<RuleReviewBlocker>();
        void Block(string code, string? rule, string message) => blockers.Add(new(code, rule, message));
        if (coverage.GenerationId != plan.GenerationId) Block("StaleGeneration", null, "Поколение ревью изменилось.");
        if (coverage.RuleSetRevision != plan.RuleSetRevision) Block("StaleRuleSet", null, "Версия правил изменилась.");
        if (!coverage.InputsCurrent || coverage.InputFingerprint != plan.InputFingerprint) Block("StaleInputs", null, "Входы проверки устарели или недоступны.");
        if (!coverage.SourcesCurrent) Block("StaleSources", null, "Источники правил требуют сверки.");
        if (plan.Checks.Count == 0 && !plan.EmptySetApproved) Block("EmptyRuleSet", null, "Пустой набор правил явно не подтверждён.");
        if (coverage.Reports is null || coverage.Decisions is null || coverage.UnresolvedPriorFindingIds is null)
        { Block("InvalidCoverage", null, "Отсутствуют данные покрытия."); return new(blockers.AsReadOnly(), false); }
        foreach (var id in coverage.UnresolvedPriorFindingIds.Distinct()) Block("PriorFinding", null, $"Не разобрана прежняя находка {id}.");
        var decisions = coverage.Decisions;
        if (decisions.Any(item => item is null || string.IsNullOrWhiteSpace(item.RuleId) || !Enum.IsDefined(item.Kind) || string.IsNullOrWhiteSpace(item.Reason)) ||
            decisions.Where(item => item is not null).GroupBy(item => (item.RuleId, item.FindingId)).Any(group => group.Count() > 1))
            Block("InvalidDecision", null, "Решения должны быть определены, обоснованы и не дублироваться.");
        var validDecisions = decisions.Where(item => item is not null && Enum.IsDefined(item.Kind) && !string.IsNullOrWhiteSpace(item.Reason)).ToArray();
        var reports = coverage.Reports.Where(item => item is not null).ToArray();
        if (reports.Length != coverage.Reports.Count) Block("InvalidReport", null, "Пустой результат проверки.");
        foreach (var report in reports.Where(item => plan.Checks.All(check => check.RuleId != item.RuleId)))
            Block("UnexpectedCheck", report.RuleId, "Результат не относится к утверждённому набору правил.");
        var exceptions = false;
        var findingIds = new HashSet<Guid>();
        foreach (var check in plan.Checks)
        {
            var matches = reports.Where(item => item.RuleId == check.RuleId).ToArray();
            if (matches.Length == 0) { Block("MissingCheck", check.RuleId, "Правило ещё не проверено."); continue; }
            if (matches.Length != 1) { Block("DuplicateCheck", check.RuleId, "Правило имеет несколько результатов."); continue; }
            var report = matches[0];
            if (report.AttemptId != check.AttemptId) Block("StaleAttempt", check.RuleId, "Результат прежней попытки не закрывает текущее задание.");
            if (!Enum.IsDefined(report.Outcome) || string.IsNullOrWhiteSpace(report.Summary) || report.Findings is null)
            { Block("InvalidReport", check.RuleId, "Нужны известный исход, вывод и список находок."); continue; }
            if (report.Outcome == RuleCheckOutcome.Blocked) { Block("BlockedCheck", check.RuleId, report.Summary); continue; }
            if (report.Evidence is null || report.Evidence.Count == 0 || report.Evidence.Any(item => !ValidEvidence(item)))
                Block("InvalidEvidence", check.RuleId, "У проверки отсутствуют конкретные свидетельства.");
            if (report.Outcome == RuleCheckOutcome.NotApplicable && !validDecisions.Any(item => item.RuleId == check.RuleId &&
                    item.FindingId is null && item.Kind == RuleReviewDecisionKind.NotApplicableConfirmed))
                Block("UnconfirmedApplicability", check.RuleId, "Неприменимость требует явного подтверждения.");
            if ((report.Outcome == RuleCheckOutcome.Violation) != (report.Findings.Count > 0))
                Block("InvalidReport", check.RuleId, "Нарушение должно иметь находки; другие исходы не могут их скрывать.");
            foreach (var finding in report.Findings)
            {
                if (finding is null || finding.Id == Guid.Empty || !findingIds.Add(finding.Id) ||
                    string.IsNullOrWhiteSpace(finding.Description) || !ValidEvidence(finding.Location))
                { Block("InvalidFinding", check.RuleId, "Некорректная или повторяющаяся находка."); continue; }
                var decision = validDecisions.FirstOrDefault(item => item.RuleId == check.RuleId && item.FindingId == finding.Id &&
                    item.Kind is RuleReviewDecisionKind.FindingRejected or RuleReviewDecisionKind.RiskAccepted);
                if (decision is null) Block("UnresolvedFinding", check.RuleId, $"Требуется решение по находке {finding.Id}.");
                if (decision?.Kind == RuleReviewDecisionKind.RiskAccepted) exceptions = true;
            }
        }
        return new(blockers.AsReadOnly(), blockers.Count == 0 && exceptions);
    }

    private static bool ValidEvidence(RuleReviewEvidence? item) => item is not null &&
        !string.IsNullOrWhiteSpace(item.Path) && item.Offset >= 0 && item.Length > 0 && (long)item.Offset + item.Length <= int.MaxValue;
}
