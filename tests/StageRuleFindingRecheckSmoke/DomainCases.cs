using System.Text.Json.Nodes;
using TodoGraph.Api.RuleReviews;
using TodoGraph.Domain.RuleReviews;
using TodoGraph.Infrastructure.RuleReviews;
using static Flow;

static class DomainCases
{
    public static StageRuleFindingRecheckReport Report(StageRuleFindingRecheckAssignment assignment) => new(assignment.RecheckId, assignment.Inputs.Claim.Id,
        assignment.Inputs.Source.AttemptId, assignment.Inputs.Finding.Id, assignment.Inputs.InputsSha256, StageRuleFindingRecheckOutcome.Resolved,
        "Мнение о конкретной исходной находке; не подтверждение исправления", [new("target/materials/task-stage.json", 0, 1)]);
    public static void Run(StageRuleFindingRecheckAssignment assignment)
    {
        var input = assignment.Inputs; var report = Report(assignment); var files = OpenCodeStageRuleFindingRechecker.Files(assignment);
        StageRuleFindingRecheckReport Parse(string raw) => StageRuleFindingRecheckReports.Parse(raw, assignment.RecheckId, input.Claim.Id, input.Source.AttemptId,
            input.Finding.Id, input.InputsSha256, files);
        void Reject(string raw, string? code = null)
        {
            try { Parse(raw); throw new Exception("Invalid recheck report accepted."); }
            catch (StageRuleReportException error) { Check(code is null || error.Code == code, $"Expected {code}, got {error.Code}."); }
        }
        string Write(StageRuleFindingRecheckReport value) => RuleReviewJson.Write(value);
        string Change(string field, JsonNode? value) { var body = JsonNode.Parse(Write(report))!; body[field] = value; return body.ToJsonString(); }
        foreach (var outcome in Enum.GetValues<StageRuleFindingRecheckOutcome>())
            Check(Parse(Write(report with { Outcome = outcome, Evidence = outcome == StageRuleFindingRecheckOutcome.Blocked ? [] : report.Evidence })).Outcome == outcome, "Changed recheck opinion.");
        foreach (var field in new[] { "recheckId", "claimId", "sourceAttemptId", "findingId", "inputsSha256", "outcome", "summary", "evidence" })
        { var body = JsonNode.Parse(Write(report))!.AsObject(); body.Remove(field); Reject(body.ToJsonString(), "InvalidShape"); }
        foreach (var field in new[] { "path", "offset", "length" })
        { var body = JsonNode.Parse(Write(report))!; body["evidence"]![0]!.AsObject().Remove(field); Reject(body.ToJsonString(), "InvalidShape"); }
        foreach (var value in new JsonNode?[] { null, JsonValue.Create(0), JsonValue.Create("FixVerified"), JsonValue.Create("NoViolation"), JsonValue.Create("resolved"), JsonValue.Create("Resolved,StillPresent") })
            Reject(Change("outcome", value), "InvalidOutcome");
        foreach (var value in new[] { "", " ", new string('x', 16001) }) Reject(Write(report with { Summary = value }), "InvalidSummary");
        Reject(Change("summary", null), "InvalidSummary"); Reject(Change("approved", JsonValue.Create(true)), "InvalidShape");
        Reject(Change("findings", new JsonArray()), "InvalidShape"); Reject(Change("Summary", JsonValue.Create("duplicate")), "DuplicateField");
        Reject(Write(report)[..^1] + ",\"summary\":\"duplicate\"}", "DuplicateField");
        Reject(Write(report).Replace("\"offset\":0", "\"offset\":0,\"offset\":0", StringComparison.Ordinal), "DuplicateField");
        Reject(Change("evidence", null), "InvalidShape"); Reject(Change("evidence", new JsonArray((JsonNode?)null)), "InvalidShape");
        foreach (var wrong in new[] { report with { RecheckId = Guid.NewGuid() }, report with { ClaimId = Guid.NewGuid() }, report with { SourceAttemptId = Guid.NewGuid() },
            report with { FindingId = Guid.NewGuid() }, report with { FindingId = Guid.Empty }, report with { InputsSha256 = new string('0', 64) } }) Reject(Write(wrong), "ForeignIdentity");
        foreach (var evidence in new[] { Array.Empty<RuleReviewEvidence>(), new[] { new RuleReviewEvidence("source/materials/task-stage.json", 0, 1) }, new[] { new RuleReviewEvidence("recheck/context.json", 0, 1) } })
            Reject(Write(report with { Evidence = evidence }), "MissingTargetEvidence");
        foreach (var bad in new[] { new RuleReviewEvidence("target/materials/task-stage.json", -1, 1), new("target/materials/task-stage.json", 0, 0),
            new("target/materials/task-stage.json", int.MaxValue, int.MaxValue), new("target/files/not-selected", 0, 1), new("target/files/../fix-1.txt", 0, 1),
            new("TARGET/materials/task-stage.json", 0, 1), new("/live/file.cs", 0, 1), new(null!, 0, 1) }) Reject(Write(report with { Evidence = [bad] }), "InvalidEvidenceRange");
        var content = files.Single(file => file.Path == "target/files/fix-1.txt").Content;
        Check(Parse(Write(report with { Evidence = [new("target/files/fix-1.txt", content.Length - 2, 2)] })).Evidence[0].Length == 2, "UTF-16 range failed.");
        Reject(Write(report with { Evidence = [new("target/files/fix-1.txt", content.Length, 1)] }), "InvalidEvidenceRange");
        var nested = JsonNode.Parse(Write(report))!; nested["evidence"]![0]!["length"] = "1"; Reject(nested.ToJsonString(), "InvalidJson");
        nested = JsonNode.Parse(Write(report))!; nested["evidence"]![0]!["approved"] = true; Reject(nested.ToJsonString(), "InvalidShape");
        Reject(Write(report with { Evidence = Enumerable.Repeat(report.Evidence[0], 101).ToArray() }), "InvalidSize");
        foreach (var raw in new[] { "null", "[]", "{}", "```json\n" + Write(report) + "\n```", Write(report) + Write(report), new string('x', 100001), "{\"summary\":" + new string('[', 40) + "0" + new string(']', 40) + "}" }) Reject(raw);
        Console.WriteLine("PASS: exact finding recheck schema/identity/three opinions; required/duplicate/extra/size negatives; target evidence required; UTF-16 boundaries/overflow; no full-rule outcome or fix approval.");
    }
}
