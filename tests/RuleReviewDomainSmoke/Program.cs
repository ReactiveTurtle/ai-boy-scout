using TodoGraph.Domain.RuleReviews;

var generation = Guid.NewGuid();
var a = Guid.NewGuid(); var b = Guid.NewGuid(); var c = Guid.NewGuid();
var mutable = new[] { new RuleCheckAssignment("A", a), new RuleCheckAssignment("B", b), new RuleCheckAssignment("C", c) };
var plan = new RuleReviewPlan(generation, "rules-v1", "inputs-v1", mutable, false);
mutable[0] = new("ATTACK", a);
Assert(plan.Checks[0].RuleId == "A", "Plan did not copy its assignments.");
RuleCheckReport Clean(string id, Guid attempt) => new(id, attempt, RuleCheckOutcome.NoViolation, "Inspected the assigned rule.", [new("after/example.cs", 0, 10)], []);
var reports = new[] { Clean("A", a), Clean("B", b), Clean("C", c) };
RuleReviewCoverage Coverage(IReadOnlyList<RuleCheckReport> items, IReadOnlyList<RuleReviewDecision>? decisions = null) =>
    new(generation, "rules-v1", "inputs-v1", true, true, items, decisions ?? [], []);
void Block(RuleReviewCoverage coverage, string expected) => Assert(RuleReviewGate.Evaluate(plan, coverage).Blockers.Any(item => item.Code == expected), "Missing blocker: " + expected);

Assert(RuleReviewGate.Evaluate(plan, Coverage(reports)).Allowed, "R20: Complete clean review was rejected.");
Block(Coverage(reports.Take(2).ToArray()), "MissingCheck");
Block(Coverage([reports[0], reports[0], reports[2]]), "DuplicateCheck");
Block(Coverage([.. reports, Clean("EXTRA", Guid.NewGuid())]), "UnexpectedCheck");
Block(Coverage([reports[0] with { AttemptId = Guid.NewGuid() }, reports[1], reports[2]]), "StaleAttempt");
Block(Coverage(reports) with { GenerationId = Guid.NewGuid() }, "StaleGeneration");
Block(Coverage(reports) with { RuleSetRevision = "new" }, "StaleRuleSet");
Block(Coverage(reports) with { InputFingerprint = "new" }, "StaleInputs");
Block(Coverage(reports) with { InputsCurrent = false }, "StaleInputs");
Block(Coverage(reports) with { SourcesCurrent = false }, "StaleSources");
Block(Coverage([reports[0] with { Evidence = [] }, reports[1], reports[2]]), "InvalidEvidence");
Block(Coverage([reports[0] with { Outcome = (RuleCheckOutcome)100 }, reports[1], reports[2]]), "InvalidReport");
Block(Coverage([reports[0] with { Outcome = RuleCheckOutcome.Blocked }, reports[1], reports[2]]), "BlockedCheck");
var na = new[] { reports[0] with { Outcome = RuleCheckOutcome.NotApplicable }, reports[1], reports[2] };
Block(Coverage(na), "UnconfirmedApplicability");
var confirm = new RuleReviewDecision("A", null, RuleReviewDecisionKind.NotApplicableConfirmed, "Human reviewed exact source and scope.");
Assert(RuleReviewGate.Evaluate(plan, Coverage(na, [confirm])).Allowed, "R07: explicit applicability decision was ignored.");
var finding = new RuleReviewFinding(Guid.NewGuid(), "Confirmed invariant violation.", new("after/example.cs", 0, 10));
var violated = new[] { reports[0] with { Outcome = RuleCheckOutcome.Violation, Findings = [finding] }, reports[1], reports[2] };
Block(Coverage(violated), "UnresolvedFinding");
var accepted = new RuleReviewDecision("A", finding.Id, RuleReviewDecisionKind.RiskAccepted, "Human accepted this precise risk.");
Assert(RuleReviewGate.Evaluate(plan, Coverage(violated, [accepted])).AllowedWithExceptions, "R10: risk acceptance was hidden as a clean pass.");
Block(Coverage(violated, [accepted with { FindingId = Guid.NewGuid() }]), "UnresolvedFinding");
Block(Coverage(reports) with { UnresolvedPriorFindingIds = [finding.Id] }, "PriorFinding");
var empty = new RuleReviewPlan(generation, "rules-v1", "inputs-v1", [], false);
Assert(!RuleReviewGate.Evaluate(empty, Coverage([])).Allowed, "Empty rules silently passed.");
Assert(RuleReviewGate.Evaluate(new(generation, "rules-v1", "inputs-v1", [], true), Coverage([])).Allowed, "Explicit empty-set decision was ignored.");
try { _ = new RuleReviewPlan(generation, "rules-v1", "inputs-v1", [new("A", a), new("A", b)], false); throw new Exception("Duplicate plan accepted."); }
catch (ArgumentException) { }
Console.WriteLine("PASS: immutable plan; exact coverage; current generation/attempt/inputs/sources; evidence; applicability; findings; explicit exceptions; prior findings; empty set.");

static void Assert(bool condition, string message) { if (!condition) throw new Exception(message); }
