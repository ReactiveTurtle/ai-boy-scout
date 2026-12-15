using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.Endpoints;
using TodoGraph.Api.RuleReviews;
using TodoGraph.Application.Projects;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.RuleReviews;
using static Flow;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
var root = Directory.CreateDirectory(Path.Combine("artifacts", "stage-rule-finding-recheck-jobs", Guid.NewGuid().ToString("N"))).FullName;
var probe = new Probe(); var flow = new Flow(root, await Probe.StartAsync(Path.Combine(root, "test.db"), probe)); await flow.InitAsync(); var jobs = new Jobs(flow, probe);
var item = await jobs.NewAsync(); var request = Jobs.Request(item); var creates = probe.Creates; var sends = probe.Sends;
var beforeOther = await jobs.Claims.OtherStateAsync(); var beforeClaims = await jobs.ClaimsStateAsync();
await StatusAsync(await flow.Fixture.Http.GetAsync(item.Url), HttpStatusCode.NotFound);
Check(await jobs.AssignmentAsync(item) is null, "Read manufactured RecheckId."); await jobs.AbsentAsync(item, request.RequestId);
var selection = JsonNode.Parse(await BodyAsync(await flow.Fixture.Http.GetAsync(item.Url + "/input-state")))!.AsObject();
Check(selection.Count == 3 && selection["claimId"]!.GetValue<Guid>() == item.Claim.Id && selection["claimRevision"]!.GetValue<int>() == item.Claim.Revision &&
    selection["inputsSha256"]!.GetValue<string>() == request.ExpectedInputsSha256, "Preflight leaked full input/permission or changed selected expectation.");
await jobs.AbsentAsync(item, request.RequestId);
foreach (var field in new[] { "requestId", "expectedClaimRevision", "expectedInputsSha256" })
{
    var body = JsonNode.Parse(RuleReviewJson.Write(request))!.AsObject(); body.Remove(field); await StatusAsync(await flow.Fixture.Http.PostAsJsonAsync(item.Url, body), HttpStatusCode.BadRequest);
}
foreach (var field in new[] { "recheckId", "model", "approved", "outcome" })
{
    var body = JsonNode.Parse(RuleReviewJson.Write(request))!.AsObject(); body[field] = "client-controlled";
    await StatusAsync(await flow.Fixture.Http.PostAsJsonAsync(item.Url, body), HttpStatusCode.BadRequest);
}
foreach (var invalid in new[] { request with { RequestId = Guid.Empty }, request with { ExpectedClaimRevision = 0 }, request with { ExpectedClaimRevision = -1 },
    request with { ExpectedInputsSha256 = "" }, request with { ExpectedInputsSha256 = new string('A', 64) }, request with { ExpectedInputsSha256 = null! } })
    await StatusAsync(await jobs.PostAsync(item, invalid), HttpStatusCode.BadRequest);
foreach (var wrong in new[] { request with { ExpectedClaimRevision = 2 }, request with { ExpectedInputsSha256 = new string('0', 64) } })
    await StatusAsync(await jobs.PostAsync(item, wrong), HttpStatusCode.Conflict);
await jobs.AbsentAsync(item, request.RequestId);
string first;
await using (var other = await Probe.StartAsync(flow.Database, probe))
{
    var responses = await Task.WhenAll(jobs.PostAsync(item, request), other.Http.PostAsJsonAsync(item.Url, request, Json));
    first = await BodyAsync(responses[0]); Check(first == await BodyAsync(responses[1]), "Same request created different prepared identities.");
}
var prepared = RuleReviewJson.Read<StageRuleFindingRecheckJobView>(first); var assignment = await jobs.AssignmentAsync(item) ?? throw new Exception("No durable assignment.");
Check(prepared.RecheckId != Guid.Empty && prepared.ClaimId == item.Claim.Id && prepared.InputsSha256 == item.InputsSha256 && assignment.RecheckId == prepared.RecheckId &&
    assignment.Inputs.InputsSha256 == item.InputsSha256 && (await jobs.ReadAsync(item)).RecheckId == prepared.RecheckId, "Prepared job/adapter assignment differs from exact durable source.");
Check(OpenCodeStageRuleFindingRechecker.Files(assignment)[0].Content.Contains(prepared.RecheckId.ToString(), StringComparison.OrdinalIgnoreCase), "Native input lost durable recheck identity.");
await StatusAsync(await jobs.PostAsync(item, request with { ExpectedClaimRevision = 2 }), HttpStatusCode.Conflict);
await StatusAsync(await jobs.PostAsync(item, request with { RequestId = Guid.NewGuid() }), HttpStatusCode.Conflict);
Check(first == await BodyAsync(await jobs.PostAsync(item, request)) && beforeOther == await jobs.Claims.OtherStateAsync() && beforeClaims == await jobs.ClaimsStateAsync() &&
    creates == probe.Creates && sends == probe.Sends, "Prepare/read/replay mutated lifecycle/source/claims or called model/chat.");
var second = await jobs.NewAsync(); await StatusAsync(await jobs.PostAsync(second, Jobs.Request(second) with { RequestId = request.RequestId }), HttpStatusCode.Conflict);
await jobs.AbsentAsync(second, Guid.NewGuid());
var race = await jobs.NewAsync(); var requestA = Jobs.Request(race); var requestB = Jobs.Request(race);
await using (var other = await Probe.StartAsync(flow.Database, probe))
{
    var responses = await Task.WhenAll(jobs.PostAsync(race, requestA), other.Http.PostAsJsonAsync(race.Url, requestB, Json));
    Check(responses.Count(response => response.StatusCode == HttpStatusCode.OK) == 1 && responses.Count(response => response.StatusCode == HttpStatusCode.Conflict) == 1, "Two new requests did not CAS on absence.");
    foreach (var response in responses) response.Dispose();
}
await Integrity.RunAsync(jobs, item, request);
await Faults.RunAsync(jobs);

// Old claim may be read/replayed but cannot be newly prepared after a newer claim supersedes it.
var old = await jobs.NewAsync(); var oldRequest = Jobs.Request(old);
var newClaim = RuleReviewJson.Read<StageRuleFixClaimView>(await BodyAsync(await jobs.Claims.PostAsync(old.Case, Claims.Request(old.Case, 1) with { Description = "Latest fix claim" })));
await StatusAsync(await jobs.PostAsync(old, oldRequest), HttpStatusCode.Conflict); await jobs.AbsentAsync(old, oldRequest.RequestId);
var current = await jobs.AttachAsync(old.Case, newClaim); await BodyAsync(await jobs.PostAsync(current, Jobs.Request(current)));
var itemLaterClaim = RuleReviewJson.Read<StageRuleFixClaimView>(await BodyAsync(await jobs.Claims.PostAsync(item.Case, Claims.Request(item.Case, 1) with { Description = "Superseding existing prepared claim" })));
Check(first == await BodyAsync(await jobs.PostAsync(item, request)) && (await jobs.ReadAsync(item)).RecheckId == prepared.RecheckId, "New claim reactivated/rewrote old prepared job.");
Check((await jobs.AttachAsync(item.Case, itemLaterClaim)).InputsSha256 != item.InputsSha256, "Claim revisions shared context hash.");

var stale = await jobs.NewAsync(); await flow.EditTaskAsync(stale.Case.Source.Target);
await StatusAsync(await jobs.PostAsync(stale, Jobs.Request(stale)), HttpStatusCode.Conflict); await jobs.AbsentAsync(stale, Guid.NewGuid());
var switchedTarget = await jobs.NewAsync(); await jobs.Claims.TargetAsync(switchedTarget.Case.Source.Target);
await StatusAsync(await jobs.PostAsync(switchedTarget, Jobs.Request(switchedTarget)), HttpStatusCode.Conflict); await jobs.AbsentAsync(switchedTarget, Guid.NewGuid());
var archived = await jobs.NewAsync();
await using (var scope = flow.Fixture.Services.CreateAsyncScope())
{
    var projects = scope.ServiceProvider.GetRequiredService<IProjectRepository>(); (await projects.GetByIdAsync(flow.ProjectId, default))!.Tasks.Single(task => task.Id == archived.Case.Source.Target.TaskId).Archive(); await projects.SaveChangesAsync(default);
}
await StatusAsync(await jobs.PostAsync(archived, Jobs.Request(archived)), HttpStatusCode.Conflict); await jobs.AbsentAsync(archived, Guid.NewGuid());
var pending = await jobs.NewAsync();
await using (var scope = flow.Fixture.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); db.TaskSupplements.Add(new() { ProjectId = flow.ProjectId, TaskId = pending.Case.Source.Target.TaskId,
        RunId = pending.Case.Source.Target.Run.Id, RequestId = Guid.NewGuid(), TurnId = Guid.NewGuid(), Text = "New unprocessed input", CreatedAt = DateTimeOffset.UtcNow, BlocksExecution = true }); await db.SaveChangesAsync();
}
await StatusAsync(await jobs.PostAsync(pending, Jobs.Request(pending)), HttpStatusCode.Conflict); await jobs.AbsentAsync(pending, Guid.NewGuid());
var stopped = await jobs.NewAsync(); await flow.StopAsync(stopped.Case.Source.Target);
await StatusAsync(await jobs.PostAsync(stopped, Jobs.Request(stopped)), HttpStatusCode.Conflict); await jobs.AbsentAsync(stopped, Guid.NewGuid());

foreach (var id in new[] { flow.ProjectId, item.Case.Source.Target.TaskId, item.Case.Source.Target.Run.Id, item.Case.Source.Target.Run.CurrentStageExecutionId!.Value,
    item.Case.Source.Round.Id, item.Case.Source.Receipt.AttemptId, item.Claim.Id })
{
    var foreign = item.Url.Replace(id.ToString(), Guid.NewGuid().ToString()); await StatusAsync(await flow.Fixture.Http.GetAsync(foreign), HttpStatusCode.NotFound);
    await StatusAsync(await flow.Fixture.Http.GetAsync(foreign + "/input-state"), HttpStatusCode.NotFound);
    await StatusAsync(await flow.Fixture.Http.PostAsJsonAsync(foreign, request, Json), HttpStatusCode.NotFound);
}
var wrongClaimRoute = item.Url.Replace(item.Claim.Id.ToString(), second.Claim.Id.ToString());
await StatusAsync(await flow.Fixture.Http.GetAsync(wrongClaimRoute), HttpStatusCode.NotFound);
await flow.StopAsync(item.Case.Source.Target);
(await flow.Fixture.Http.PostAsJsonAsync(flow.RunUrl(item.Case.Source.Target.TaskId) + "/switch", new SwitchProcessRunRequest(item.Case.Source.Target.Run.Id, flow.OtherProcessId), Json)).EnsureSuccessStatusCode();
Check(first == await BodyAsync(await jobs.PostAsync(item, request)) && (await jobs.AssignmentAsync(item))!.RecheckId == prepared.RecheckId, "Stopped/superseded read/replay changed stable identity.");
var before = await BodyAsync(await flow.Fixture.Http.GetAsync(item.Url)); await File.WriteAllTextAsync(Path.Combine(root, "before-restart.json"), before);
beforeOther = await jobs.Claims.OtherStateAsync(); beforeClaims = await jobs.ClaimsStateAsync(); creates = probe.Creates; sends = probe.Sends;
await flow.Fixture.DisposeAsync(); flow.Fixture = await Probe.StartAsync(flow.Database, probe);
var after = await BodyAsync(await flow.Fixture.Http.GetAsync(item.Url));
Check(before == after && first == await BodyAsync(await jobs.PostAsync(item, request)) && (await jobs.AssignmentAsync(item))!.RecheckId == prepared.RecheckId &&
    beforeOther == await jobs.Claims.OtherStateAsync() && beforeClaims == await jobs.ClaimsStateAsync() && creates == probe.Creates && sends == probe.Sends, "Restart read/replay mutated state or recreated work.");
Check(JsonNode.DeepEquals(selection, JsonNode.Parse(await BodyAsync(await flow.Fixture.Http.GetAsync(item.Url + "/input-state")))), "Historical/restart HTTP selection changed or required current/live inputs.");
await File.WriteAllTextAsync(Path.Combine(root, "after-restart.json"), after);
var assessment = await BodyAsync(await flow.Fixture.Http.GetAsync(item.Case.Source.Target.Route + "/assessment")); Check(assessment.Contains("PriorFindingRequiresReview", StringComparison.Ordinal), "Prepared job closed prior findings.");
await File.WriteAllTextAsync(Path.Combine(root, "assessment-after-prepare.json"), assessment);
await using (var scope = flow.Fixture.Services.CreateAsyncScope()) Check(!await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().RuleReviewAttempts.AnyAsync(), "Prepared recheck enrolled legacy gate.");
await flow.Fixture.DisposeAsync();
Console.WriteLine("PASS: atomic prepared finding recheck HTTP/SQLite; stable host RecheckId/exact claim/hash/contracts; two-host RequestId/absence CAS; required schema/ownership; corruption/rollback/file race; current/latest/fresh lifecycle guards; historical/restart assignment replay; no model/chat/queue/result/closure/gate. Evidence: " + root);
