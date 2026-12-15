using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.RuleReviews;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.RuleReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.RuleReviews;
using static Flow;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
DomainCases.Run(); var root = Directory.CreateDirectory(Path.Combine("artifacts", "stage-rule-decisions", Guid.NewGuid().ToString("N"))).FullName;
var probe = new Probe(); var flow = new Flow(root, await Probe.StartAsync(Path.Combine(root, "test.db"), probe)); await flow.InitAsync(); var context = new Context(flow, probe);
var source = await context.SourceAsync(await flow.NewAsync(), RuleCheckOutcome.Violation, false); var initial = await context.ReadAsync(source);
Check(initial.Revision == 0 && initial.History.Count == 0 && initial.Subjects.Count == 2 && initial.Subjects.All(item => item.CurrentDecision is null), "Read hid unresolved findings or created state."); await context.EmptyAsync(source);
var findings = source.Receipt.Report!.Findings; var request = Context.Request(source, 0, findings[0].Id, "RiskAccepted");
foreach (var field in new[] { "requestId", "expectedRevision", "expectedAnswerSha256", "findingId", "kind", "reason" })
{
    var body = JsonNode.Parse(RuleReviewJson.Write(request))!.AsObject(); body.Remove(field);
    await StatusAsync(await flow.Fixture.Http.PostAsJsonAsync(source.Url, body), HttpStatusCode.BadRequest);
}
var extra = JsonNode.Parse(RuleReviewJson.Write(request))!.AsObject(); extra["approved"] = true;
await StatusAsync(await flow.Fixture.Http.PostAsJsonAsync(source.Url, extra), HttpStatusCode.BadRequest);
extra = JsonNode.Parse(RuleReviewJson.Write(request))!.AsObject(); extra["kind"] = 0;
await StatusAsync(await flow.Fixture.Http.PostAsJsonAsync(source.Url, extra), HttpStatusCode.BadRequest);
foreach (var invalid in new[] { request with { RequestId = Guid.Empty }, request with { ExpectedRevision = -1 }, request with { FindingId = Guid.Empty },
    request with { FindingId = Guid.NewGuid() }, request with { FindingId = null }, request with { Kind = "FixVerified" }, request with { Kind = "riskaccepted" },
    request with { Reason = " " }, request with { Reason = new string('x', 16001) }, request with { Kind = "NotApplicableConfirmed" } })
    await StatusAsync(await context.PostAsync(source, invalid), HttpStatusCode.BadRequest);
await StatusAsync(await context.PostAsync(source, request with { ExpectedAnswerSha256 = new string('0', 64) }), HttpStatusCode.Conflict); await context.EmptyAsync(source);
var creates = probe.Creates; var sends = probe.Sends; string firstEvent;
await using (var other = await Probe.StartAsync(flow.Database, probe))
{
    var responses = await Task.WhenAll(context.PostAsync(source, request), other.Http.PostAsJsonAsync(source.Url, request, Json)); firstEvent = await BodyAsync(responses[0]);
    Check(firstEvent == await BodyAsync(responses[1]), "Same request produced two decision events.");
}
var afterFirst = await context.ReadAsync(source);
Check(afterFirst.Revision == 1 && afterFirst.Subjects[0].CurrentDecision?.Kind == StageRuleHumanDecisionKind.RiskAccepted && afterFirst.Subjects[1].CurrentDecision is null, "Partial operator action hid another finding.");
await StatusAsync(await context.PostAsync(source, request with { Reason = "Other rationale" }), HttpStatusCode.Conflict);
await StatusAsync(await context.PostAsync(source, request with { RequestId = Guid.NewGuid() }), HttpStatusCode.Conflict);
await BodyAsync(await context.PostAsync(source, Context.Request(source, 1, findings[1].Id, "FindingRejected")));
await BodyAsync(await context.PostAsync(source, Context.Request(source, 2, findings[0].Id, "NeedsFix")));
var revised = await context.ReadAsync(source); Check(revised.Revision == 3 && revised.History.Count == 3 && revised.Subjects[0].CurrentDecision?.Kind == StageRuleHumanDecisionKind.NeedsFix, "Revision did not preserve/revoke previous risk decision.");
Check(await BodyAsync(await context.PostAsync(source, request)) == firstEvent && (await context.ReadAsync(source)).Subjects[0].CurrentDecision?.Kind == StageRuleHumanDecisionKind.NeedsFix, "Old replay moved an old action back to current.");
await Integrity.RunAsync(context, source, request);
Check(probe.Creates == creates && probe.Sends == sends, "Recording/read/replay of operator actions called a model.");

// Competing different requests against the same revision do not silently overwrite each other.
var cas = await context.SourceAsync(await flow.NewAsync(), RuleCheckOutcome.Violation, false); var casId = cas.Receipt.Report!.Findings[0].Id;
await using (var other = await Probe.StartAsync(flow.Database, probe))
{
    var responses = await Task.WhenAll(context.PostAsync(cas, Context.Request(cas, 0, casId, "RiskAccepted")),
        other.Http.PostAsJsonAsync(cas.Url, Context.Request(cas, 0, casId, "NeedsFix"), Json));
    Check(responses.Count(item => item.StatusCode == HttpStatusCode.OK) == 1 && responses.Count(item => item.StatusCode == HttpStatusCode.Conflict) == 1, "CAS race did not choose exactly one winner.");
    foreach (var response in responses) response.Dispose();
}
Check((await context.ReadAsync(cas)).History.Count == 1, "CAS loser wrote a second event.");
await StatusAsync(await context.PostAsync(cas, Context.Request(cas, 1, casId, "NeedsFix") with { RequestId = request.RequestId }), HttpStatusCode.Conflict);

// Applicability is a report subject, not a finding; other model outcomes have no positive operator action here.
var applicability = await context.SourceAsync(await flow.NewAsync(), RuleCheckOutcome.NotApplicable, false); var applicabilityRequest = Context.Request(applicability, 0, null, "NotApplicableConfirmed");
await StatusAsync(await context.PostAsync(applicability, applicabilityRequest with { FindingId = Guid.NewGuid() }), HttpStatusCode.BadRequest);
await BodyAsync(await context.PostAsync(applicability, applicabilityRequest)); Check((await context.ReadAsync(applicability)).Subjects.Single().CurrentDecision?.Kind == StageRuleHumanDecisionKind.NotApplicableConfirmed, "Missing explicit applicability decision.");
foreach (var outcome in new[] { RuleCheckOutcome.NoViolation, RuleCheckOutcome.Blocked })
{
    var unapprovable = await context.SourceAsync(await flow.NewAsync(), outcome, false);
    await StatusAsync(await context.PostAsync(unapprovable, Context.Request(unapprovable, 0, null, "NotApplicableConfirmed")), HttpStatusCode.BadRequest); await context.EmptyAsync(unapprovable);
}
var malformed = await context.SourceAsync(await flow.NewAsync(), RuleCheckOutcome.Violation, true);
await StatusAsync(await context.PostAsync(malformed, Context.Request(malformed, 0, Guid.NewGuid(), "RiskAccepted")), HttpStatusCode.Conflict); await context.EmptyAsync(malformed);

// Atomic event/head failure, including an existing head rollback.
var rollback = await context.SourceAsync(await flow.NewAsync(), RuleCheckOutcome.Violation, false); var rollbackRequest = Context.Request(rollback, 0, rollback.Receipt.Report!.Findings[0].Id, "NeedsFix");
foreach (var trigger in new[] {
    "CREATE TRIGGER fixture_decision_failure BEFORE INSERT ON stage_rule_decision_events BEGIN SELECT RAISE(ABORT, 'fixture decision failure'); END;",
    "CREATE TRIGGER fixture_decision_failure AFTER INSERT ON stage_rule_decision_events BEGIN DELETE FROM stage_rule_decision_events WHERE Id = NEW.Id; END;",
    "CREATE TRIGGER fixture_decision_failure AFTER INSERT ON stage_rule_decision_events BEGIN UPDATE stage_rule_decision_heads SET LastEventSha256 = 'corrupt' WHERE AttemptId = NEW.AttemptId; END;" })
{
    await flow.SqlAsync(trigger);
    try { await StatusAsync(await context.PostAsync(rollback, rollbackRequest), HttpStatusCode.Conflict); await context.EmptyAsync(rollback); }
    finally { await flow.SqlAsync("DROP TRIGGER fixture_decision_failure;"); }
}
await BodyAsync(await context.PostAsync(rollback, rollbackRequest));
await flow.SqlAsync("CREATE TRIGGER fixture_decision_failure BEFORE UPDATE ON stage_rule_decision_heads BEGIN SELECT RAISE(IGNORE); END;");
try
{
    await StatusAsync(await context.PostAsync(rollback, Context.Request(rollback, 1, rollbackRequest.FindingId, "RiskAccepted")), HttpStatusCode.Conflict);
    Check((await context.ReadAsync(rollback)).Revision == 1, "Ignored head update left a partial event.");
}
finally { await flow.SqlAsync("DROP TRIGGER fixture_decision_failure;"); }

// Live file changed during the event write: preserve the preceding action, roll back the next one.
var filePath = Path.Combine(flow.DirectoryPath, "decision-evidence.txt"); await File.WriteAllTextAsync(filePath, "Pinned decision evidence");
var fileSource = await context.SourceAsync(await flow.NewAsync(), RuleCheckOutcome.Violation, false, new StageRuleSelectedFile("decision-evidence.txt", RuleReviewInputs.Hash("Pinned decision evidence")));
var fileRequest = Context.Request(fileSource, 0, fileSource.Receipt.Report!.Findings[0].Id, "NeedsFix"); var fileEvent = await BodyAsync(await context.PostAsync(fileSource, fileRequest));
var hold = flow.Fixture.Gate.ArmReportDecisions(); var racing = context.PostAsync(fileSource, Context.Request(fileSource, 1, fileSource.Receipt.Report.Findings[1].Id, "FindingRejected"));
try { await hold.Started.Task.WaitAsync(TimeSpan.FromSeconds(15)); File.Delete(filePath); } finally { hold.Release.TrySetResult(); }
await StatusAsync(await racing, HttpStatusCode.Conflict); Check((await context.ReadAsync(fileSource)).Revision == 1, "File-race decision was committed.");
Check(await BodyAsync(await context.PostAsync(fileSource, fileRequest)) == fileEvent, "Historical replay read live file.");

var stale = await context.SourceAsync(await flow.NewAsync(), RuleCheckOutcome.Violation, false); await flow.EditTaskAsync(stale.Target);
await StatusAsync(await context.PostAsync(stale, Context.Request(stale, 0, stale.Receipt.Report!.Findings[0].Id, "RiskAccepted")), HttpStatusCode.Conflict); await context.EmptyAsync(stale);
var archived = await context.SourceAsync(await flow.NewAsync(), RuleCheckOutcome.Violation, false);
await using (var scope = flow.Fixture.Services.CreateAsyncScope())
{
    var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>(); (await projects.GetByIdAsync(flow.ProjectId, default))!.Tasks.Single(task => task.Id == archived.Target.TaskId).Archive(); await projects.SaveChangesAsync(default);
}
await StatusAsync(await context.PostAsync(archived, Context.Request(archived, 0, archived.Receipt.Report!.Findings[0].Id, "RiskAccepted")), HttpStatusCode.Conflict); await context.EmptyAsync(archived);
var replacement = await context.SourceAsync(source.Target, RuleCheckOutcome.Violation, false);
await StatusAsync(await context.PostAsync(source, Context.Request(source, 3, findings[0].Id, "RiskAccepted")), HttpStatusCode.Conflict);
Check((await context.ReadAsync(replacement)).Revision == 0 && (await context.ReadAsync(replacement)).Subjects.All(item => item.CurrentDecision is null), "Old exception transferred to a new round.");
Check(await BodyAsync(await context.PostAsync(source, request)) == firstEvent, "Superseded replay changed old event.");
await flow.StopAsync(source.Target); await StatusAsync(await context.PostAsync(replacement, Context.Request(replacement, 0, replacement.Receipt.Report!.Findings[0].Id, "RiskAccepted")), HttpStatusCode.Conflict);
var before = await BodyAsync(await flow.Fixture.Http.GetAsync(source.Url)); await File.WriteAllTextAsync(Path.Combine(root, "before-restart.json"), before);
Check(await BodyAsync(await flow.Fixture.Http.GetAsync(source.Target.Route + "/attempts/" + source.Round.Id + "/dispatch/" + source.Receipt.AttemptId + "/validation")) == source.ValidationBody, "Operator decisions mutated typed report.");
await flow.Fixture.DisposeAsync(); flow.Fixture = await Probe.StartAsync(flow.Database, probe);
var after = await BodyAsync(await flow.Fixture.Http.GetAsync(source.Url)); Check(before == after && await BodyAsync(await context.PostAsync(source, request)) == firstEvent, "Restart changed history/current subjects or replay.");
await File.WriteAllTextAsync(Path.Combine(root, "after-restart.json"), after);
await using (var scope = flow.Fixture.Services.CreateAsyncScope()) Check(!await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().RuleReviewAttempts.AnyAsync(), "Operator action touched legacy gate.");
await flow.Fixture.DisposeAsync();
Console.WriteLine("PASS: stage operator decisions HTTP/SQLite; exact applicability/finding actions; all unresolved subjects retained; append-only CAS/RequestId/hash chain; two-host idempotency/race; rollback/file-race/tamper; no transferred risks; history/restart; raw and typed reports unchanged; no approval/gate/model side effects. Evidence: " + root);
