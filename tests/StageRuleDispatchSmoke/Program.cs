using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.RuleReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;
using TodoGraph.Infrastructure.RuleReviews;
using static Flow;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
var root = Directory.CreateDirectory(Path.Combine("artifacts", "stage-rule-dispatch", Guid.NewGuid().ToString("N"))).FullName;
var probe = new Probe(); var flow = new Flow(root, await Probe.StartAsync(Path.Combine(root, "test.db"), probe), args.Contains("--workspace")); await flow.InitAsync();
StageRuleCheckerRunner Runner(Fixture? fixture = null) => (fixture ?? flow.Fixture).Services.GetRequiredService<StageRuleCheckerRunner>();
Task<StageRuleAttemptRoundView> Prepare(Target target) => Probe.PrepareAsync(flow, target);
string Url(Target target, StageRuleAttemptRoundView round) => target.Route + "/attempts/" + round.Id + "/dispatch";
Task<HttpResponseMessage> Queue(Target target, StageRuleAttemptRoundView round) => flow.Fixture.Http.PostAsJsonAsync(Url(target, round), new DispatchStageRules(round.InputsSha256), Json);
async Task<StageRuleDispatchView> Read(Target target, StageRuleAttemptRoundView round) => RuleReviewJson.Read<StageRuleDispatchView>(await BodyAsync(await flow.Fixture.Http.GetAsync(Url(target, round))));
async Task<StageRuleAttemptDispatchRecord> Entry(Guid id)
{ await using var scope = flow.Fixture.Services.CreateAsyncScope(); return await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleAttemptDispatches.AsNoTracking().SingleAsync(row => row.AttemptId == id); }
async Task Mutate(Guid id, Action<StageRuleAttemptDispatchRecord> change)
{
    await using var scope = flow.Fixture.Services.CreateAsyncScope(); var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>();
    var row = await db.StageRuleAttemptDispatches.SingleAsync(row => row.AttemptId == id); change(row); await db.SaveChangesAsync();
}
var target = await flow.NewAsync(); var round = await Prepare(target);
await StatusAsync(await flow.Fixture.Http.GetAsync(Url(target, round)), HttpStatusCode.NotFound);
await StatusAsync(await flow.Fixture.Http.PostAsJsonAsync(Url(target, round), new { }), HttpStatusCode.BadRequest);
await StatusAsync(await flow.Fixture.Http.PostAsJsonAsync(Url(target, round), new { expectedInputsSha256 = round.InputsSha256, attempts = Array.Empty<object>() }), HttpStatusCode.BadRequest);
await StatusAsync(await flow.Fixture.Http.PostAsJsonAsync(Url(target, round), new DispatchStageRules(new string('0', 64)), Json), HttpStatusCode.Conflict);
await using (var other = await Probe.StartAsync(flow.Database, probe))
{
    var queue = await Task.WhenAll(Queue(target, round), other.Http.PostAsJsonAsync(Url(target, round), new DispatchStageRules(round.InputsSha256), Json));
    Check(await BodyAsync(queue[0]) == await BodyAsync(queue[1]), "Concurrent queue differs.");
    var first = round.Attempts[0].AttemptId; var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    probe.DuringSend = async (assignment, token) => { if (assignment.AttemptId == first) { entered.TrySetResult(); await release.Task.WaitAsync(token); } };
    var active = Runner().ProcessAsync(first, default);
    try { await entered.Task.WaitAsync(TimeSpan.FromSeconds(15)); await Runner(other).ProcessAsync(first, default); Check(probe.Sends == 1 && probe.Creates == 1, "Two hosts started same attempt."); }
    finally { release.TrySetResult(); }
    await active; probe.DuringSend = null;
}
await flow.Fixture.Services.GetRequiredService<StageRuleCheckerWorker>().ProcessPendingAsync(default);
var completed = await Read(target, round);
Check(completed.Attempts.All(item => item.Phase == "AnswerSaved") && completed.Attempts.Select(item => item.ChatId).Distinct().Count() == 2 && probe.Sends == 2, "Missing separate saved opinions.");
Check(probe.Assignments.All(item => item.InputsSha256 == round.InputsSha256), "Checkers did not share pinned inputs.");
await BodyAsync(await Queue(target, round)); await Runner().ProcessAsync(round.Attempts[0].AttemptId, default); Check(probe.Sends == 2, "Replay restarted completed checker.");

// Freshness before queue and before model: no dispatch is implicit in prepare.
var staleTarget = await flow.NewAsync(); var staleRound = await Prepare(staleTarget); await flow.EditTaskAsync(staleTarget);
await StatusAsync(await Queue(staleTarget, staleRound), HttpStatusCode.Conflict);
var staleWork = await flow.NewAsync(); var staleWorkRound = await Prepare(staleWork); await BodyAsync(await Queue(staleWork, staleWorkRound));
await flow.EditTaskAsync(staleWork); var beforeStale = probe.Creates;
await Runner().ProcessAsync(staleWorkRound.Attempts[0].AttemptId, default);
Check((await Entry(staleWorkRound.Attempts[0].AttemptId)).Phase == "Blocked" && probe.Creates == beforeStale, "Stale work created chat.");
var stopped = await flow.NewAsync(); var stoppedRound = await Prepare(stopped); await flow.StopAsync(stopped);
await StatusAsync(await Queue(stopped, stoppedRound), HttpStatusCode.Conflict);

// Unknown create: durable boundary prevents blind retry, even when the chat exists in the registry.
var unknown = await flow.NewAsync(); var unknownRound = await Prepare(unknown); await BodyAsync(await Queue(unknown, unknownRound));
var unknownId = unknownRound.Attempts[0].AttemptId; probe.FailCreate = unknownId;
await Runner().ProcessAsync(unknownId, default); var createsAfterUnknown = probe.Creates;
await Runner().ProcessAsync(unknownId, default);
Check((await Entry(unknownId)).Phase == "NeedsReconciliation" && probe.Creates == createsAfterUnknown && (await Entry(unknownId)).ChatId is null, "Unknown create was repeated."); probe.FailCreate = null;
var crashCreateId = unknownRound.Attempts[1].AttemptId; await Mutate(crashCreateId, row => row.Phase = "CreatingChat");
await Runner().ProcessAsync(crashCreateId, default); Check((await Entry(crashCreateId)).Phase == "NeedsReconciliation" && probe.Creates == createsAfterUnknown, "Restarted CreatingChat recreated.");

// Queue replacement revokes the old work; replay of the old queue never changes current pointer.
var replace = await flow.NewAsync(); var oldRound = await Prepare(replace); await BodyAsync(await Queue(replace, oldRound));
var oldId = oldRound.Attempts[0].AttemptId; var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
probe.DuringSend = async (assignment, token) => { if (assignment.AttemptId == oldId) { reached.TrySetResult(); await finish.Task.WaitAsync(token); } };
var oldWork = Runner().ProcessAsync(oldId, default); await reached.Task.WaitAsync(TimeSpan.FromSeconds(15));
var replacement = await Prepare(replace); await BodyAsync(await Queue(replace, replacement)); finish.TrySetResult(); await oldWork; probe.DuringSend = null;
Check(!(await Read(replace, oldRound)).IsCurrent && (await Entry(oldId)).AnswerText is null, "Superseded checker saved late answer.");
await BodyAsync(await Queue(replace, oldRound)); Check((await Read(replace, replacement)).IsCurrent, "Old replay reactivated dispatch round.");

// Lost lease (including epoch ABA) cannot be reclaimed by the old owner at completion.
var aba = await flow.NewAsync(); var abaRound = await Prepare(aba); await BodyAsync(await Queue(aba, abaRound)); var abaId = abaRound.Attempts[0].AttemptId;
var abaEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var abaRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
probe.DuringSend = async (assignment, token) => { if (assignment.AttemptId == abaId) { abaEntered.TrySetResult(); await abaRelease.Task.WaitAsync(token); } };
var abaWork = Runner().ProcessAsync(abaId, default); await abaEntered.Task.WaitAsync(TimeSpan.FromSeconds(15)); var oldEntry = await Entry(abaId);
await Mutate(abaId, row => row.LeaseUntil = 0);
await using (var other = await Probe.StartAsync(flow.Database, probe)) await Runner(other).ProcessAsync(abaId, default);
abaRelease.TrySetResult(); await abaWork; probe.DuringSend = null;
var abaAfter = await Entry(abaId); Check(abaAfter.Epoch == oldEntry.Epoch + 1 && abaAfter.Phase == "NeedsReconciliation" && abaAfter.AnswerText is null, "Expired owner's late answer overwrote recovery.");

// Stop during model work fences final save even when a misbehaving adapter returns an answer anyway.
var duringStop = await flow.NewAsync(); var duringStopRound = await Prepare(duringStop); await BodyAsync(await Queue(duringStop, duringStopRound)); var stopId = duringStopRound.Attempts[0].AttemptId;
probe.DuringSend = async (assignment, _) => { if (assignment.AttemptId == stopId) await flow.StopAsync(duringStop); };
await Runner().ProcessAsync(stopId, default); probe.DuringSend = null;
Check((await Entry(stopId)).AnswerText is null, "Stopped checker saved an answer.");

// Fault during atomic queue rolls back the header and does not supersede an old current round.
var failedReplacement = await Prepare(target);
await flow.SqlAsync("CREATE TRIGGER fixture_dispatch_failure AFTER INSERT ON stage_rule_attempt_dispatches BEGIN DELETE FROM stage_rule_attempt_dispatches WHERE AttemptId = NEW.AttemptId; END;");
try { await StatusAsync(await Queue(target, failedReplacement), HttpStatusCode.Conflict); Check((await Read(target, round)).IsCurrent, "Queue rollback superseded old round."); }
finally { await flow.SqlAsync("DROP TRIGGER fixture_dispatch_failure;"); }
await BodyAsync(await Queue(target, failedReplacement));

// Durable Sending restart reads a known saved answer only; no saved answer requires reconciliation.
var recovery = await flow.NewAsync(); var recoveryRound = await Prepare(recovery); await BodyAsync(await Queue(recovery, recoveryRound));
foreach (var identity in recoveryRound.Attempts)
{
    var chat = new ModuleContracts.Sessions.ChatInfo(Guid.NewGuid(), StageRuleDispatch.ChatTitle(identity.AttemptId), recoveryRound.Inputs.WorkingDirectory); probe.Chats[chat.ChatId] = chat;
    await Mutate(identity.AttemptId, row => { row.ChatId = chat.ChatId; row.Phase = "Sending"; });
}
var savedId = recoveryRound.Attempts[0]; probe.Saved[savedId.AttemptId] = Probe.Answer(new(savedId.AttemptId, savedId.CheckId, savedId.RequirementKey,
    recoveryRound.Plan.Requirements.Single(rule => rule.Key == savedId.RequirementKey), recoveryRound.InputsSha256, recoveryRound.Inputs));
var sendsBeforeRestart = probe.Sends; await flow.Fixture.DisposeAsync(); flow.Fixture = await Probe.StartAsync(flow.Database, probe);
foreach (var identity in recoveryRound.Attempts) await Runner().ProcessAsync(identity.AttemptId, default);
Check((await Entry(savedId.AttemptId)).Phase == "AnswerSaved" && (await Entry(recoveryRound.Attempts[1].AttemptId)).Phase == "NeedsReconciliation" && probe.Sends == sendsBeforeRestart, "Restart resubmitted unknown model work.");
await Integrity.VerifyAsync(flow, target, round, probe);
var empty = await flow.NewAsync(flow.OtherProcessId); var emptyRound = await Prepare(empty);
Check(RuleReviewJson.Read<StageRuleDispatchView>(await BodyAsync(await Queue(empty, emptyRound))).Attempts.Count == 0, "Empty round invented outcome.");
await flow.StopAsync(recovery); var replayAfterStop = await BodyAsync(await Queue(recovery, recoveryRound));
Check(replayAfterStop == await BodyAsync(await flow.Fixture.Http.GetAsync(Url(recovery, recoveryRound))), "Stopped dispatch replay mutated state.");
await using (var scope = flow.Fixture.Services.CreateAsyncScope()) Check(!await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().RuleReviewAttempts.AnyAsync(), "New dispatch altered legacy reports.");
await File.WriteAllTextAsync(Path.Combine(root, "dispatch.json"), await BodyAsync(await flow.Fixture.Http.GetAsync(Url(recovery, recoveryRound))));
await flow.Fixture.DisposeAsync(); Console.WriteLine("PASS: explicit full stage dispatch HTTP/SQLite; two-host queue/claim; one registered chat per attempt; pinned single-rule assignment; CAS/epoch lease; stop/stale/supersession; unknown create/send fail-closed; restart saved-answer-only; rollback/corruption/ownership; raw opinions only, no gate. Evidence: " + root);
