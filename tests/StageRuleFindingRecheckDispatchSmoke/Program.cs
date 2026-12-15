using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.RuleReviews;
using TodoGraph.Domain.RuleReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.RuleReviews;
using static Flow;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
var root = Directory.CreateDirectory(Path.Combine("artifacts", "stage-rule-finding-recheck-dispatch", Guid.NewGuid().ToString("N"))).FullName;
var probe = new RecheckProbe(); var flow = new Flow(root, await RecheckProbe.StartAsync(Path.Combine(root, "test.db"), probe), args.Contains("--workspace")); await flow.InitAsync(); var dispatch = new DispatchFlow(flow, probe);
var item = await dispatch.NewAsync(); var id = item.Job.RecheckId;
await StatusAsync(await flow.Fixture.Http.GetAsync(item.Url), HttpStatusCode.NotFound); await dispatch.AbsentAsync(item);
await flow.Fixture.Services.GetRequiredService<StageRuleFindingRecheckWorker>().ProcessPendingAsync(default);
Check(probe.Creates == 0 && probe.Sends == 0, "Prepared job was auto-dispatched.");
foreach (var field in new[] { "expectedRecheckId", "expectedInputsSha256" })
{
    var body = JsonNode.Parse(RuleReviewJson.Write(DispatchFlow.Request(item)))!.AsObject(); body.Remove(field);
    await StatusAsync(await flow.Fixture.Http.PostAsJsonAsync(item.Url, body), HttpStatusCode.BadRequest);
}
var extra = JsonNode.Parse(RuleReviewJson.Write(DispatchFlow.Request(item)))!.AsObject(); extra["allowNewTurn"] = true;
await StatusAsync(await flow.Fixture.Http.PostAsJsonAsync(item.Url, extra), HttpStatusCode.BadRequest);
await StatusAsync(await flow.Fixture.Http.PostAsJsonAsync(item.Url, DispatchFlow.Request(item) with { ExpectedRecheckId = Guid.Empty }, Json), HttpStatusCode.BadRequest);
await StatusAsync(await flow.Fixture.Http.PostAsJsonAsync(item.Url, DispatchFlow.Request(item) with { ExpectedRecheckId = Guid.NewGuid() }, Json), HttpStatusCode.Conflict);
await StatusAsync(await flow.Fixture.Http.PostAsJsonAsync(item.Url, DispatchFlow.Request(item) with { ExpectedInputsSha256 = new string('0', 64) }, Json), HttpStatusCode.Conflict);
await dispatch.AbsentAsync(item);
var sourceState = await dispatch.Jobs.Claims.OtherStateAsync(); var claimState = await dispatch.Jobs.ClaimsStateAsync();
await using (var other = await RecheckProbe.StartAsync(flow.Database, probe))
{
    var responses = await Task.WhenAll(dispatch.QueueAsync(item), other.Http.PostAsJsonAsync(item.Url, DispatchFlow.Request(item), Json));
    Check(await BodyAsync(responses[0]) == await BodyAsync(responses[1]), "Two hosts queued different work.");
    Check(sourceState == await dispatch.Jobs.Claims.OtherStateAsync() && claimState == await dispatch.Jobs.ClaimsStateAsync() && probe.Creates == 0 && probe.Sends == 0, "Queue altered original records or called model.");
    var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    probe.DuringSend = async (assignment, token) => { if (assignment.RecheckId == id) { entered.TrySetResult(); await release.Task.WaitAsync(token); } };
    var work = dispatch.Runner().ProcessAsync(id, default);
    try { await entered.Task.WaitAsync(TimeSpan.FromSeconds(15)); await dispatch.Runner(other).ProcessAsync(id, default); Check(probe.Creates == 1 && probe.Sends == 1, "Two hosts executed same recheck."); }
    finally { release.TrySetResult(); }
    await work; probe.DuringSend = null;
}
var saved = await dispatch.ReadAsync(item); Check(saved.Phase == "AnswerSaved" && saved.ChatId is not null && saved.AnswerText is not null && saved.AnswerSha256 is not null, "Missing raw recheck opinion.");
Check(sourceState == await dispatch.Jobs.Claims.OtherStateAsync() && claimState == await dispatch.Jobs.ClaimsStateAsync(), "Runner changed source/task/claims.");
Check(!probe.Ordinary.Chats.ContainsKey(saved.ChatId!.Value) && probe.Assignments.Single().Inputs.Claim.Id == item.Subject.Claim.Id, "Recheck inherited source chat or wrong claim.");
await BodyAsync(await dispatch.QueueAsync(item)); await dispatch.Runner().ProcessAsync(id, default); Check(probe.Sends == 1, "Completed work was repeated.");
foreach (var outcome in new[] { StageRuleFindingRecheckOutcome.StillPresent, StageRuleFindingRecheckOutcome.Blocked })
{
    var next = await dispatch.NewAsync(); await BodyAsync(await dispatch.QueueAsync(next)); probe.Outcome = outcome;
    await dispatch.Runner().ProcessAsync(next.Job.RecheckId, default); var raw = (await dispatch.ReadAsync(next)).AnswerText!;
    Check(RuleReviewJson.Read<StageRuleFindingRecheckReport>(raw).Outcome == outcome, "Changed model opinion into success.");
}
probe.Outcome = StageRuleFindingRecheckOutcome.Resolved;

// Unknown create/send boundaries cannot trigger a second external write.
var unknown = await dispatch.NewAsync(); await BodyAsync(await dispatch.QueueAsync(unknown)); probe.FailCreate = unknown.Job.RecheckId;
await dispatch.Runner().ProcessAsync(unknown.Job.RecheckId, default); var created = probe.Creates; await dispatch.Runner().ProcessAsync(unknown.Job.RecheckId, default);
Check((await dispatch.EntryAsync(unknown.Job.RecheckId)).Phase == "NeedsReconciliation" && probe.Creates == created, "Unknown create repeated."); probe.FailCreate = null;
var creating = await dispatch.NewAsync(); await BodyAsync(await dispatch.QueueAsync(creating)); await dispatch.MutateAsync(creating.Job.RecheckId, row => row.Phase = "CreatingChat");
await dispatch.Runner().ProcessAsync(creating.Job.RecheckId, default); Check(probe.Creates == created && (await dispatch.EntryAsync(creating.Job.RecheckId)).Phase == "NeedsReconciliation", "Restored CreatingChat recreated chat.");
var unknownSend = await dispatch.NewAsync(); await BodyAsync(await dispatch.QueueAsync(unknownSend)); probe.FailSend = unknownSend.Job.RecheckId;
await dispatch.Runner().ProcessAsync(unknownSend.Job.RecheckId, default); var sent = probe.Sends; await dispatch.Runner().ProcessAsync(unknownSend.Job.RecheckId, default);
Check((await dispatch.EntryAsync(unknownSend.Job.RecheckId)).Phase == "NeedsReconciliation" && probe.Sends == sent, "Unknown send resubmitted."); probe.FailSend = null;
var foreign = await dispatch.NewAsync(); await BodyAsync(await dispatch.QueueAsync(foreign));
probe.OverrideRaw = assignment => RecheckProbe.Answer(assignment).Raw.Replace(assignment.Inputs.Finding.Id.ToString(), Guid.NewGuid().ToString(), StringComparison.OrdinalIgnoreCase);
await dispatch.Runner().ProcessAsync(foreign.Job.RecheckId, default); probe.OverrideRaw = null;
Check((await dispatch.EntryAsync(foreign.Job.RecheckId)).AnswerText is null, "Foreign raw answer saved based on supplied typed report.");

await Revocation.RunAsync(dispatch);
await Integrity.RunAsync(dispatch, item);
await Faults.RunAsync(dispatch);

// Restart Sending reads only an already saved native opinion; absent native answer needs reconciliation.
var recovery = await dispatch.NewAsync(); var lost = await dispatch.NewAsync(); await BodyAsync(await dispatch.QueueAsync(recovery)); await BodyAsync(await dispatch.QueueAsync(lost));
await dispatch.SeedSendingAsync(recovery, true); await dispatch.SeedSendingAsync(lost, false); sent = probe.Sends; created = probe.Creates;
await flow.Fixture.DisposeAsync(); flow.Fixture = await RecheckProbe.StartAsync(flow.Database, probe);
await dispatch.Runner().ProcessAsync(recovery.Job.RecheckId, default); await dispatch.Runner().ProcessAsync(lost.Job.RecheckId, default);
Check((await dispatch.EntryAsync(recovery.Job.RecheckId)).Phase == "AnswerSaved" && (await dispatch.EntryAsync(lost.Job.RecheckId)).Phase == "NeedsReconciliation" &&
    sent == probe.Sends && created == probe.Creates && probe.RecoveryReads >= 2, "Restart Sending made another model/create call.");
await flow.StopAsync(item.Subject.Case.Source.Target); var before = await BodyAsync(await flow.Fixture.Http.GetAsync(item.Url));
Check(before == await BodyAsync(await dispatch.QueueAsync(item)), "Historical dispatch replay changed state.");
await File.WriteAllTextAsync(Path.Combine(root, "before-restart.json"), before);
await flow.Fixture.DisposeAsync(); flow.Fixture = await RecheckProbe.StartAsync(flow.Database, probe);
var after = await BodyAsync(await flow.Fixture.Http.GetAsync(item.Url)); Check(before == after && after == await BodyAsync(await dispatch.QueueAsync(item)), "Restart changed historical dispatch/raw answer.");
await File.WriteAllTextAsync(Path.Combine(root, "after-restart.json"), after);
var assessment = await BodyAsync(await flow.Fixture.Http.GetAsync(item.Subject.Case.Source.Target.Route + "/assessment"));
Check(assessment.Contains("PriorFindingRequiresReview", StringComparison.Ordinal), "Saved Resolved opinion closed original finding."); await File.WriteAllTextAsync(Path.Combine(root, "assessment-after-recheck.json"), assessment);
await using (var scope = flow.Fixture.Services.CreateAsyncScope()) Check(!await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().RuleReviewAttempts.AnyAsync(), "Recheck enrolled legacy gate.");
await flow.Fixture.DisposeAsync(); Console.WriteLine("PASS: explicit finding recheck dispatch HTTP/SQLite; separate registered chat; two-host/lease epoch CAS; current/fresh/revocation fences; unknown create/send fail-closed; restart saved-only; immutable raw opinions and integrity/rollback/file-race/ownership; no closure/gate/live model. Evidence: " + root);
