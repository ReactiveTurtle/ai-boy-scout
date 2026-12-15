using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.RuleReviews;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.RuleReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.RuleReviews;
using static Flow;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
var root = Directory.CreateDirectory(Path.Combine("artifacts", "stage-rule-fix-claims", Guid.NewGuid().ToString("N"))).FullName;
var probe = new Probe(); var flow = new Flow(root, await Probe.StartAsync(Path.Combine(root, "test.db"), probe)); await flow.InitAsync(); var claims = new Claims(flow, probe);
var item = await claims.NewAsync(); var request = Claims.Request(item, 0); var beforeOther = await claims.OtherStateAsync(); var creates = probe.Creates; var sends = probe.Sends;
var empty = await claims.ReadAsync(item); Check(empty.History.Count == 0 && empty.Revision == 0 && empty.FindingId == item.FindingId, "Initial read omitted identity or wrote claim."); await claims.EmptyAsync(item);
await claims.EmptyAsync(item with { FindingId = item.Source.Receipt.Report!.Findings[1].Id });
foreach (var field in new[] { "requestId", "expectedRevision", "expectedDecisionRevision", "expectedSourceAnswerSha256", "targetRoundId", "expectedTargetInputsSha256", "description", "evidence" })
{
    var body = JsonNode.Parse(RuleReviewJson.Write(request))!.AsObject(); body.Remove(field); await StatusAsync(await flow.Fixture.Http.PostAsJsonAsync(item.Url, body), HttpStatusCode.BadRequest);
}
foreach (var field in new[] { "path", "offset", "length" })
{
    var body = JsonNode.Parse(RuleReviewJson.Write(request))!.AsObject(); body["evidence"]![0]!.AsObject().Remove(field);
    await StatusAsync(await flow.Fixture.Http.PostAsJsonAsync(item.Url, body), HttpStatusCode.BadRequest);
}
var extra = JsonNode.Parse(RuleReviewJson.Write(request))!.AsObject(); extra["fixVerified"] = true;
await StatusAsync(await flow.Fixture.Http.PostAsJsonAsync(item.Url, extra), HttpStatusCode.BadRequest);
extra = JsonNode.Parse(RuleReviewJson.Write(request))!.AsObject(); extra["evidence"]![0]!["approved"] = true;
await StatusAsync(await flow.Fixture.Http.PostAsJsonAsync(item.Url, extra), HttpStatusCode.BadRequest);
foreach (var invalid in new[] { request with { RequestId = Guid.Empty }, request with { ExpectedRevision = -1 }, request with { ExpectedDecisionRevision = 0 },
    request with { Description = " " }, request with { Description = new string('x', 16001) }, request with { Evidence = [] }, request with { Evidence = null! },
    request with { Evidence = [new("materials/task-stage.json", -1, 1)] }, request with { Evidence = [new("materials/task-stage.json", 0, 0)] },
    request with { Evidence = [new("materials/task-stage.json", 0, int.MaxValue)] }, request with { Evidence = [new("rules/assignment.json", 0, 1)] },
    request with { Evidence = [new("files/not-selected.txt", 0, 1)] }, request with { Evidence = [new("materials/task-stage.json", 0, 1), new("materials/task-stage.json", 0, 1)] },
    request with { TargetRoundId = Guid.Empty }, request with { ExpectedTargetInputsSha256 = "bad" } })
    await StatusAsync(await claims.PostAsync(item, invalid), HttpStatusCode.BadRequest);
foreach (var conflict in new[] { request with { ExpectedRevision = 1 }, request with { ExpectedDecisionRevision = 2 },
    request with { ExpectedSourceAnswerSha256 = new string('0', 64) }, request with { ExpectedTargetInputsSha256 = new string('0', 64) },
    request with { TargetRoundId = Guid.NewGuid() }, request with { TargetRoundId = item.Source.Round.Id, ExpectedTargetInputsSha256 = item.Source.Round.InputsSha256 } })
    await StatusAsync(await claims.PostAsync(item, conflict), HttpStatusCode.Conflict);
await StatusAsync(await flow.Fixture.Http.PostAsJsonAsync(item.Url.Replace(item.FindingId.ToString(), Guid.NewGuid().ToString()), request), HttpStatusCode.BadRequest);
await claims.EmptyAsync(item);
string first;
await using (var other = await Probe.StartAsync(flow.Database, probe))
{
    var responses = await Task.WhenAll(claims.PostAsync(item, request), other.Http.PostAsJsonAsync(item.Url, request, Json));
    first = await BodyAsync(responses[0]); Check(first == await BodyAsync(responses[1]), "Same RequestId wrote two claims.");
}
var recorded = RuleReviewJson.Read<StageRuleFixClaimView>(first); var view = await claims.ReadAsync(item);
Check(view.Revision == 1 && view.History.Count == 1 && recorded.TargetAttemptId == item.Target.Attempts.Single(attempt => attempt.CheckId == item.Source.Receipt.Report!.CheckId).AttemptId &&
    view.SourceAttemptId == item.Source.Receipt.AttemptId && view.SourceAnswerSha256 == request.ExpectedSourceAnswerSha256, "Claim lost exact source/target binding.");
await claims.EmptyAsync(item with { FindingId = item.Source.Receipt.Report!.Findings[1].Id });
Check(beforeOther == await claims.OtherStateAsync() && probe.Creates == creates && probe.Sends == sends, "Claim wrote sources/lifecycle/dispatch or called model.");
await StatusAsync(await claims.PostAsync(item, request with { Description = "Different body" }), HttpStatusCode.Conflict);
await StatusAsync(await claims.PostAsync(item, request with { RequestId = Guid.NewGuid() }), HttpStatusCode.Conflict);
await using (var other = await Probe.StartAsync(flow.Database, probe))
{
    var responses = await Task.WhenAll(claims.PostAsync(item, Claims.Request(item, 1)), other.Http.PostAsJsonAsync(item.Url, Claims.Request(item, 1) with { Description = "Competing claim" }, Json));
    Check(responses.Count(response => response.StatusCode == HttpStatusCode.OK) == 1 && responses.Count(response => response.StatusCode == HttpStatusCode.Conflict) == 1, "CAS did not choose one writer.");
    foreach (var response in responses) response.Dispose();
}
Check((await claims.ReadAsync(item)).Revision == 2 && await BodyAsync(await claims.PostAsync(item, request)) == first, "Old replay moved current/history.");
await Integrity.RunAsync(claims, item);
await Faults.RunAsync(claims);

// Other sources/outcomes/decisions cannot be smuggled into a fix claim.
foreach (var outcome in new[] { RuleCheckOutcome.NoViolation, RuleCheckOutcome.NotApplicable, RuleCheckOutcome.Blocked })
{
    var source = await claims.Reports.SourceAsync(await flow.NewAsync(), outcome, false); var wrong = new ClaimCase(source, await claims.TargetAsync(source.Target), Guid.NewGuid());
    await StatusAsync(await claims.PostAsync(wrong, Claims.Request(wrong, 0)), HttpStatusCode.Conflict); await claims.EmptyAsync(wrong);
}
foreach (var kind in new[] { "None", "RiskAccepted", "FindingRejected" })
{
    var source = await claims.Reports.SourceAsync(await flow.NewAsync(), RuleCheckOutcome.Violation, false); var finding = source.Receipt.Report!.Findings[0].Id;
    if (kind != "None") await BodyAsync(await claims.Reports.PostAsync(source, Context.Request(source, 0, finding, kind)));
    var wrong = new ClaimCase(source, await claims.TargetAsync(source.Target), finding);
    await StatusAsync(await claims.PostAsync(wrong, Claims.Request(wrong, 0)), HttpStatusCode.Conflict); await claims.EmptyAsync(wrong);
}
var malformed = await claims.Reports.SourceAsync(await flow.NewAsync(), RuleCheckOutcome.Violation, true);
var bad = new ClaimCase(malformed, await claims.TargetAsync(malformed.Target), Guid.NewGuid());
await StatusAsync(await claims.PostAsync(bad, Claims.Request(bad, 0)), HttpStatusCode.Conflict); await claims.EmptyAsync(bad);
var rawTarget = await flow.NewAsync(); var rawRound = await claims.TargetAsync(rawTarget); var rawAttempt = rawRound.Attempts[0].AttemptId;
var rawUrl = rawTarget.Route + "/attempts/" + rawRound.Id + "/dispatch/" + rawAttempt + "/findings/" + Guid.NewGuid() + "/fix-claims";
await StatusAsync(await flow.Fixture.Http.PostAsJsonAsync(rawUrl, request, Json), HttpStatusCode.Conflict);
await flow.Fixture.Services.GetRequiredService<StageRuleCheckerRunner>().ProcessAsync(rawAttempt, default);
await StatusAsync(await flow.Fixture.Http.PostAsJsonAsync(rawUrl, request, Json), HttpStatusCode.NotFound);
var foreign = await claims.NewAsync();
await StatusAsync(await claims.PostAsync(item, request with { RequestId = Guid.NewGuid(), ExpectedRevision = 2, TargetRoundId = foreign.Target.Id, ExpectedTargetInputsSha256 = foreign.Target.InputsSha256 }), HttpStatusCode.Conflict);
await StatusAsync(await claims.PostAsync(foreign, Claims.Request(foreign, 0) with { RequestId = request.RequestId }), HttpStatusCode.Conflict);

// Prepared packages are not current dispatched packages.
var earlySource = await claims.Reports.SourceAsync(await flow.NewAsync(), RuleCheckOutcome.Violation, false);
var earlyBody = await flow.CreateAsync(earlySource.Target, await flow.RequestAsync(earlySource.Target)); StageRuleAttemptRoundView earlyRound;
await using (var scope = flow.Fixture.Services.CreateAsyncScope()) earlyRound = (await scope.ServiceProvider.GetRequiredService<StageRuleCheckAttempts>()
    .ReadAsync(flow.ProjectId, earlySource.Target.TaskId, earlySource.Target.Run.Id, earlySource.Target.Run.CurrentStageExecutionId!.Value, Id(earlyBody), default))!;
var earlyFinding = earlySource.Receipt.Report!.Findings[0].Id;
await BodyAsync(await claims.Reports.PostAsync(earlySource, Context.Request(earlySource, 0, earlyFinding, "NeedsFix")));
await BodyAsync(await flow.Fixture.Http.PostAsJsonAsync(earlySource.Target.Route + "/attempts/" + earlyRound.Id + "/dispatch", new DispatchStageRules(earlyRound.InputsSha256), Json));
var tooEarly = new ClaimCase(earlySource, earlyRound, earlyFinding);
await StatusAsync(await claims.PostAsync(tooEarly, Claims.Request(tooEarly, 0)), HttpStatusCode.Conflict); await claims.EmptyAsync(tooEarly);
var preparedRequest = await flow.RequestAsync(item.Source.Target); var prepared = Id(await flow.CreateAsync(item.Source.Target, preparedRequest));
await using (var scope = flow.Fixture.Services.CreateAsyncScope())
{
    var target = (await scope.ServiceProvider.GetRequiredService<StageRuleCheckAttempts>().ReadAsync(flow.ProjectId, item.Source.Target.TaskId, item.Source.Target.Run.Id,
        item.Source.Target.Run.CurrentStageExecutionId!.Value, prepared, default))!;
    await StatusAsync(await claims.PostAsync(item, request with { RequestId = Guid.NewGuid(), ExpectedRevision = 2, TargetRoundId = target.Id, ExpectedTargetInputsSha256 = target.InputsSha256 }), HttpStatusCode.Conflict);
}
var newer = item with { Target = await claims.TargetAsync(item.Source.Target) }; await BodyAsync(await claims.PostAsync(newer, Claims.Request(newer, 2)));
await StatusAsync(await claims.PostAsync(item, Claims.Request(item, 3)), HttpStatusCode.Conflict);
Check(await BodyAsync(await claims.PostAsync(item, request)) == first && (await claims.ReadAsync(item)).Revision == 3, "New target or historical replay lost chain.");
var assessment = await BodyAsync(await flow.Fixture.Http.GetAsync(item.Source.Target.Route + "/assessment"));
Check(assessment.Contains("PriorFindingRequiresReview", StringComparison.Ordinal), "Claim silently closed prior finding.");
await File.WriteAllTextAsync(Path.Combine(root, "assessment-after-claim.json"), assessment);

foreach (var id in new[] { flow.ProjectId, item.Source.Target.TaskId, item.Source.Target.Run.Id, item.Source.Target.Run.CurrentStageExecutionId!.Value, item.Source.Round.Id, item.Source.Receipt.AttemptId })
{
    var route = item.Url.Replace(id.ToString(), Guid.NewGuid().ToString());
    await StatusAsync(await flow.Fixture.Http.GetAsync(route), HttpStatusCode.NotFound);
    await StatusAsync(await flow.Fixture.Http.PostAsJsonAsync(route, request, Json), HttpStatusCode.NotFound);
}
var stale = await claims.NewAsync(); await flow.EditTaskAsync(stale.Source.Target);
await StatusAsync(await claims.PostAsync(stale, Claims.Request(stale, 0)), HttpStatusCode.Conflict); await claims.EmptyAsync(stale);
var archived = await claims.NewAsync();
await using (var scope = flow.Fixture.Services.CreateAsyncScope())
{
    var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>(); (await projects.GetByIdAsync(flow.ProjectId, default))!.Tasks.Single(task => task.Id == archived.Source.Target.TaskId).Archive(); await projects.SaveChangesAsync(default);
}
await StatusAsync(await claims.PostAsync(archived, Claims.Request(archived, 0)), HttpStatusCode.Conflict); await claims.EmptyAsync(archived);
await flow.StopAsync(item.Source.Target);
await StatusAsync(await claims.PostAsync(newer, Claims.Request(newer, 3)), HttpStatusCode.Conflict);
Check(await BodyAsync(await claims.PostAsync(item, request)) == first, "Stopped replay required live/new state.");
(await flow.Fixture.Http.PostAsJsonAsync(flow.RunUrl(item.Source.Target.TaskId) + "/switch", new SwitchProcessRunRequest(item.Source.Target.Run.Id, flow.OtherProcessId), Json)).EnsureSuccessStatusCode();
await StatusAsync(await claims.PostAsync(newer, Claims.Request(newer, 3)), HttpStatusCode.Conflict);
var before = await BodyAsync(await flow.Fixture.Http.GetAsync(item.Url)); beforeOther = await claims.OtherStateAsync();
await File.WriteAllTextAsync(Path.Combine(root, "before-restart.json"), before);
await flow.Fixture.DisposeAsync(); flow.Fixture = await Probe.StartAsync(flow.Database, probe);
var after = await BodyAsync(await flow.Fixture.Http.GetAsync(item.Url)); Check(before == after && await BodyAsync(await claims.PostAsync(item, request)) == first && beforeOther == await claims.OtherStateAsync(), "Restart/history/replay changed persisted state.");
await File.WriteAllTextAsync(Path.Combine(root, "after-restart.json"), after);
await using (var scope = flow.Fixture.Services.CreateAsyncScope()) Check(!await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().RuleReviewAttempts.AnyAsync(), "Claim enrolled legacy review.");
await flow.Fixture.DisposeAsync();
Console.WriteLine("PASS: durable exact finding/fix-claim/fresh-round links HTTP/SQLite; claim-only semantics; required schema/ranges; NeedsFix/current guards; two-host RequestId/CAS; immutable history/rollback/tamper/file race; stale/archive/stop/switch/ownership/restart; no recheck/closure/dispatch/model/gate. Evidence: " + root);
