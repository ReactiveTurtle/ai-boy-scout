using System.Text.Json.Nodes;
using TodoGraph.Domain.RuleReviews;
using TodoGraph.Infrastructure.RuleReviews;
using static Flow;

static class DomainCases
{
    public static void Run()
    {
        var attempt = Guid.NewGuid(); var check = Guid.NewGuid(); var hash = new string('a', 64); const string path = "files/code.cs";
        var file = new ReviewInputFile(path, "код😀\ntext", "fixture"); var range = new RuleReviewEvidence(path, 0, 3);
        var report = new StageRuleReport(attempt, check, "stage:A", hash, RuleCheckOutcome.NoViolation, "Мнение, не одобрение", [range], []);
        StageRuleReport Parse(string raw) => StageRuleReports.Parse(raw, attempt, check, "stage:A", hash, [file]);
        void Reject(string raw, string? code = null)
        {
            try { Parse(raw); throw new Exception("Invalid model report was accepted: " + raw[..Math.Min(raw.Length, 100)]); }
            catch (StageRuleReportException error) { Check(code is null || error.Code == code, $"Expected {code}, got {error.Code}."); }
        }
        string Write(StageRuleReport value) => RuleReviewJson.Write(value);
        string Change(string key, JsonNode? value) { var obj = JsonNode.Parse(Write(report))!.AsObject(); obj[key] = value; return obj.ToJsonString(); }
        var finding = new RuleReviewFinding(Guid.NewGuid(), "Проверяемое замечание", new(path, 3, 2));
        foreach (var outcome in Enum.GetValues<RuleCheckOutcome>())
        {
            var value = report with { Outcome = outcome, Evidence = outcome == RuleCheckOutcome.Blocked ? [] : [range], Findings = outcome == RuleCheckOutcome.Violation ? [finding] : [] };
            Check(Parse(Write(value)).Outcome == outcome, "Structural validation changed model outcome.");
        }
        Check(Parse(Write(report with { Evidence = [new(path, 3, 2), new(path, file.Content.Length - 1, 1)] })).Evidence.Count == 2, "UTF-16/boundary range rejected.");
        foreach (var field in new[] { "attemptId", "checkId", "requirementKey", "inputsSha256", "outcome", "summary", "evidence", "findings" })
        {
            var body = JsonNode.Parse(Write(report))!.AsObject(); body.Remove(field); Reject(body.ToJsonString(), "InvalidShape");
        }
        Reject(Change("approved", JsonValue.Create(true)), "InvalidShape"); Reject(Change("Summary", JsonValue.Create("alias")), "DuplicateField");
        Reject(Write(report)[..^1] + ",\"summary\":\"duplicate\"}", "DuplicateField");
        foreach (var kind in new JsonNode?[] { null, JsonValue.Create(0), JsonValue.Create("Unknown"), JsonValue.Create("noviolation"), JsonValue.Create("NoViolation,Violation") }) Reject(Change("outcome", kind), "InvalidOutcome");
        foreach (var value in new[] { "", " ", new string('x', 16001) }) Reject(Write(report with { Summary = value }), "InvalidSummary");
        Reject(Change("summary", null), "InvalidSummary"); Reject(Change("evidence", null), "InvalidShape"); Reject(Change("findings", null), "InvalidShape");
        Reject(Change("evidence", new JsonArray((JsonNode?)null)), "InvalidShape"); Reject(Change("findings", new JsonArray((JsonNode?)null)), "InvalidShape");
        foreach (var other in new[] { report with { AttemptId = Guid.NewGuid() }, report with { CheckId = Guid.NewGuid() }, report with { RequirementKey = "project:A" }, report with { InputsSha256 = new string('b', 64) } }) Reject(Write(other), "ForeignIdentity");
        Reject(Write(report with { Evidence = [] }), "MissingEvidence"); Reject(Write(report with { Outcome = RuleCheckOutcome.Violation }), "InvalidFindings");
        Reject(Write(report with { Findings = [finding] }), "InvalidFindings"); Reject(Write(report with { Outcome = RuleCheckOutcome.Blocked, Findings = [finding] }), "InvalidFindings");
        foreach (var bad in new[] { new RuleReviewEvidence(path, -1, 1), new(path, 0, 0), new(path, 0, -1), new(path, int.MaxValue, int.MaxValue), new(path, file.Content.Length, 1),
            new("/live/worktree/code.cs", 0, 1), new("files/../code.cs", 0, 1), new("FILES/code.cs", 0, 1), new("files/foreign.cs", 0, 1), new(null!, 0, 1) })
            Reject(Write(report with { Evidence = [bad] }), "InvalidEvidenceRange");
        foreach (var badFinding in new[] { finding with { Id = Guid.Empty }, finding with { Description = " " }, finding with { Description = new string('x', 16001) } })
            Reject(Write(report with { Outcome = RuleCheckOutcome.Violation, Findings = [badFinding] }), "InvalidFinding");
        Reject(Write(report with { Outcome = RuleCheckOutcome.Violation, Findings = [finding, finding] }), "InvalidFinding");
        Reject(Write(report with { Outcome = RuleCheckOutcome.Violation, Findings = [finding with { Location = new("foreign", 0, 1) }] }), "InvalidEvidenceRange");
        var violated = Write(report with { Outcome = RuleCheckOutcome.Violation, Findings = [finding] });
        Reject(violated.Replace("\"offset\":0", "\"offset\":0,\"offset\":0", StringComparison.Ordinal), "DuplicateField");
        var nested = JsonNode.Parse(violated)!; nested["findings"]![0]!["location"] = null; Reject(nested.ToJsonString(), "InvalidShape");
        nested = JsonNode.Parse(Write(report))!; nested["evidence"]![0]!["extra"] = "hidden"; Reject(nested.ToJsonString(), "InvalidShape");
        nested = JsonNode.Parse(Write(report))!; nested["evidence"]![0]!["length"] = "3"; Reject(nested.ToJsonString(), "InvalidJson");
        Reject(Write(report with { Evidence = Enumerable.Repeat(range, 101).ToArray() }), "InvalidSize");
        foreach (var raw in new[] { "null", "[]", "{}", "```json\n" + Write(report) + "\n```", Write(report) + Write(report), new string('x', 100001), "{\"summary\":" + new string('[', 40) + "0" + new string(']', 40) + "}" }) Reject(raw);
        Console.WriteLine("PASS: strict stage report shape/identity/outcome; required and duplicate fields; UTF-16 exact pinned ranges/overflow; findings/null/size negatives; all outcomes preserved as opinions.");
    }
}
