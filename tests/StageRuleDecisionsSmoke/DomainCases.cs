using TodoGraph.Domain.RuleReviews;
using static Flow;

static class DomainCases
{
    public static void Run()
    {
        var finding = new RuleReviewFinding(Guid.NewGuid(), "Finding", new("file", 0, 1));
        var template = new StageRuleReport(Guid.NewGuid(), Guid.NewGuid(), "stage:A", "hash", RuleCheckOutcome.Violation, "Opinion", [new("file", 0, 1)], [finding]);
        foreach (var outcome in Enum.GetValues<RuleCheckOutcome>())
        foreach (var kind in Enum.GetValues<StageRuleHumanDecisionKind>())
        foreach (var id in new Guid?[] { null, finding.Id, Guid.NewGuid(), Guid.Empty })
        {
            var report = template with { Outcome = outcome, Findings = outcome == RuleCheckOutcome.Violation ? [finding] : [] };
            var allowed = outcome == RuleCheckOutcome.NotApplicable && kind == StageRuleHumanDecisionKind.NotApplicableConfirmed && id is null ||
                outcome == RuleCheckOutcome.Violation && kind != StageRuleHumanDecisionKind.NotApplicableConfirmed && id == finding.Id;
            var actual = true;
            try { StageRuleHumanDecisions.Demand(report, id, kind, "Operator rationale"); } catch (ArgumentException) { actual = false; }
            Check(actual == allowed, $"Wrong action matrix: {outcome}/{kind}/{id}.");
        }
        foreach (var reason in new[] { "", " ", new string('x', 16001) })
        {
            var rejected = false; try { StageRuleHumanDecisions.Demand(template, finding.Id, StageRuleHumanDecisionKind.RiskAccepted, reason); } catch (ArgumentException) { rejected = true; }
            Check(rejected, "Missing/oversize reason accepted.");
        }
        foreach (var kind in new[] { "0", "riskaccepted", "NoViolationAccepted", "FixVerified", "Approved", "RiskAccepted,NeedsFix" })
        {
            var rejected = false; try { StageRuleHumanDecisions.Kind(kind); } catch (ArgumentException) { rejected = true; }
            Check(rejected, "Unknown/numeric/unsupported kind accepted.");
        }
        Console.WriteLine("PASS: exact operator action matrix; no approval for NoViolation/Blocked; applicability and exact finding ownership; explicit risk/rejection/NeedsFix; reason and unsupported fix-verification guards.");
    }
}
