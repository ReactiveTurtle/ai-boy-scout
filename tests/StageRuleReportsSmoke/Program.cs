using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.RuleReviews;
using TodoGraph.Domain.RuleReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.RuleReviews;
using static Flow;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
DomainCases.Run();
var root = Directory.CreateDirectory(Path.Combine("artifacts", "stage-rule-reports", Guid.NewGuid().ToString("N"))).FullName;
var probe = new Probe(); var flow = new Flow(root, await Probe.StartAsync(Path.Combine(root, "test.db"), probe)); await flow.InitAsync();
StageRuleCheckerRunner Runner() => flow.Fixture.Services.GetRequiredService<StageRuleCheckerRunner>();
async Task<StageRuleAttemptRoundView> Prepared(Target target)
{
    var round = await Probe.PrepareAsync(flow, target);
    await BodyAsync(await flow.Fixture.Http.PostAsJsonAsync(target.Route + "/attempts/" + round.Id + "/dispatch", new DispatchStageRules(round.InputsSha256), Json)); return round;
}
string Url(Target target, StageRuleAttemptRoundView round, Guid attempt) => target.Route + "/attempts/" + round.Id + "/dispatch/" + attempt + "/validation";
async Task<string> Raw(Target target, StageRuleAttemptRoundView round, Guid id)
{
    var dispatch = RuleReviewJson.Read<StageRuleDispatchView>(await BodyAsync(await flow.Fixture.Http.GetAsync(target.Route + "/attempts/" + round.Id + "/dispatch")));
    return dispatch.Attempts.Single(item => item.AttemptId == id).AnswerText!;
}
async Task Absent(Guid id)
{ await using var scope = flow.Fixture.Services.CreateAsyncScope(); Check(!await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().StageRuleReportValidations.AnyAsync(row => row.AttemptId == id), "Failed validation left a receipt."); }
var target = await flow.NewAsync(); var round = await Prepared(target); var first = round.Attempts[0].AttemptId; var second = round.Attempts[1].AttemptId;
var url = Url(target, round, first);
await StatusAsync(await flow.Fixture.Http.PostAsJsonAsync(url, new ValidateStageRuleReport(new string('a', 64)), Json), HttpStatusCode.Conflict);
await Runner().ProcessAsync(first, default); var raw = await Raw(target, round, first); var request = new ValidateStageRuleReport(RuleReviewInputs.Hash(raw));
await StatusAsync(await flow.Fixture.Http.GetAsync(url), HttpStatusCode.NotFound);
await StatusAsync(await flow.Fixture.Http.PostAsJsonAsync(url, new { }), HttpStatusCode.BadRequest);
await StatusAsync(await flow.Fixture.Http.PostAsJsonAsync(url, new { expectedAnswerSha256 = request.ExpectedAnswerSha256, report = new { outcome = "NoViolation" } }), HttpStatusCode.BadRequest);
await StatusAsync(await flow.Fixture.Http.PostAsJsonAsync(url, new ValidateStageRuleReport(new string('0', 64)), Json), HttpStatusCode.Conflict); await Absent(first);
string saved;
await using (var other = await Probe.StartAsync(flow.Database, probe))
{
    var responses = await Task.WhenAll(flow.Fixture.Http.PostAsJsonAsync(url, request, Json), other.Http.PostAsJsonAsync(url, request, Json));
    saved = await BodyAsync(responses[0]); Check(saved == await BodyAsync(responses[1]), "Two hosts produced different receipts.");
}
var view = RuleReviewJson.Read<StageRuleReportValidationView>(saved);
Check(view.StructuralStatus == "WellFormed" && view.Report?.Outcome == RuleCheckOutcome.NoViolation && view.ErrorCode is null, "Typed opinion was not preserved.");
using (var document = JsonDocument.Parse(saved)) Check(!document.RootElement.TryGetProperty("allowed", out _) && !document.RootElement.TryGetProperty("approved", out _), "Validation advertised approval.");
var creates = probe.Creates; var sends = probe.Sends;
Check(await BodyAsync(await flow.Fixture.Http.PostAsJsonAsync(url, request, Json)) == saved && await Raw(target, round, first) == raw, "Replay altered source or receipt.");
await Integrity.VerifyAsync(flow, target, round, first, saved, request);

// The dispatch accepts only the envelope. Structurally bad opinions are durable Invalid, never fake Blocked/NoViolation.
probe.AnswerOverride = assignment => Probe.Answer(assignment).Replace("\"length\":1", "\"length\":2147483647", StringComparison.Ordinal);
await Runner().ProcessAsync(second, default); probe.AnswerOverride = null;
var badRaw = await Raw(target, round, second); var badUrl = Url(target, round, second); var badRequest = new ValidateStageRuleReport(RuleReviewInputs.Hash(badRaw));
var badSaved = await BodyAsync(await flow.Fixture.Http.PostAsJsonAsync(badUrl, badRequest, Json));
var bad = RuleReviewJson.Read<StageRuleReportValidationView>(badSaved);
Check(bad.StructuralStatus == "Invalid" && bad.Report is null && bad.ErrorCode == "InvalidEvidenceRange" && await Raw(target, round, second) == badRaw, "Invalid raw was repaired or converted to a success.");
Check(probe.Creates == creates + 1 && probe.Sends == sends + 1, "Validation called the model.");

// Failure/readback rollback and a late DB/file edit cannot publish a new receipt.
var faultTarget = await flow.NewAsync(); var faultRound = await Prepared(faultTarget); var faultId = faultRound.Attempts[0].AttemptId;
await Runner().ProcessAsync(faultId, default); var faultUrl = Url(faultTarget, faultRound, faultId); var faultRequest = new ValidateStageRuleReport(RuleReviewInputs.Hash(await Raw(faultTarget, faultRound, faultId)));
foreach (var trigger in new[] {
    "CREATE TRIGGER fixture_validation_failure BEFORE INSERT ON stage_rule_report_validations BEGIN SELECT RAISE(ABORT, 'fixture validation rollback'); END;",
    "CREATE TRIGGER fixture_validation_failure AFTER INSERT ON stage_rule_report_validations BEGIN DELETE FROM stage_rule_report_validations WHERE AttemptId = NEW.AttemptId; END;",
    "CREATE TRIGGER fixture_validation_failure AFTER INSERT ON stage_rule_report_validations BEGIN UPDATE stage_rule_report_validations SET StructuralStatus = 'WellFormed', ReportJson = 'corrupted' WHERE AttemptId = NEW.AttemptId; END;" })
{
    await flow.SqlAsync(trigger);
    try { await StatusAsync(await flow.Fixture.Http.PostAsJsonAsync(faultUrl, faultRequest, Json), HttpStatusCode.Conflict); await Absent(faultId); }
    finally { await flow.SqlAsync("DROP TRIGGER fixture_validation_failure;"); }
}
await BodyAsync(await flow.Fixture.Http.PostAsJsonAsync(faultUrl, faultRequest, Json));
var staleTarget = await flow.NewAsync(); var staleRound = await Prepared(staleTarget); var staleId = staleRound.Attempts[0].AttemptId; await Runner().ProcessAsync(staleId, default);
var staleUrl = Url(staleTarget, staleRound, staleId); var staleRequest = new ValidateStageRuleReport(RuleReviewInputs.Hash(await Raw(staleTarget, staleRound, staleId)));
await flow.EditTaskAsync(staleTarget); await StatusAsync(await flow.Fixture.Http.PostAsJsonAsync(staleUrl, staleRequest, Json), HttpStatusCode.Conflict); await Absent(staleId);

// Pinned file editions remain readable after deletion, but cannot justify a new receipt against a changed live input.
var fileTarget = await flow.NewAsync(); var selectedPath = Path.Combine(flow.DirectoryPath, "report-evidence.txt"); await File.WriteAllTextAsync(selectedPath, "Pinned evidence");
var selected = new StageRuleSelectedFile("report-evidence.txt", RuleReviewInputs.Hash("Pinned evidence"));
var fileBody = await flow.CreateAsync(fileTarget, await flow.RequestAsync(fileTarget, selected)); StageRuleAttemptRoundView fileRound;
await using (var scope = flow.Fixture.Services.CreateAsyncScope()) fileRound = (await scope.ServiceProvider.GetRequiredService<StageRuleCheckAttempts>().ReadAsync(flow.ProjectId,
    fileTarget.TaskId, fileTarget.Run.Id, fileTarget.Run.CurrentStageExecutionId!.Value, Id(fileBody), default))!;
await BodyAsync(await flow.Fixture.Http.PostAsJsonAsync(fileTarget.Route + "/attempts/" + fileRound.Id + "/dispatch", new DispatchStageRules(fileRound.InputsSha256), Json));
foreach (var identity in fileRound.Attempts) await Runner().ProcessAsync(identity.AttemptId, default);
var fileFirst = fileRound.Attempts[0].AttemptId; var fileSecond = fileRound.Attempts[1].AttemptId;
var fileUrl = Url(fileTarget, fileRound, fileFirst); var fileRequest = new ValidateStageRuleReport(RuleReviewInputs.Hash(await Raw(fileTarget, fileRound, fileFirst)));
var fileSaved = await BodyAsync(await flow.Fixture.Http.PostAsJsonAsync(fileUrl, fileRequest, Json));
var fileStaleRequest = new ValidateStageRuleReport(RuleReviewInputs.Hash(await Raw(fileTarget, fileRound, fileSecond))); var hold = flow.Fixture.Gate.ArmReportValidations();
var racingValidation = flow.Fixture.Http.PostAsJsonAsync(Url(fileTarget, fileRound, fileSecond), fileStaleRequest, Json);
try { await hold.Started.Task.WaitAsync(TimeSpan.FromSeconds(15)); File.Delete(selectedPath); }
finally { hold.Release.TrySetResult(); }
await StatusAsync(await racingValidation, HttpStatusCode.Conflict); await Absent(fileSecond);
Check(await BodyAsync(await flow.Fixture.Http.PostAsJsonAsync(fileUrl, fileRequest, Json)) == fileSaved, "Receipt replay read live files.");

var replacedTarget = await flow.NewAsync(); var replacedRound = await Prepared(replacedTarget); var replacedId = replacedRound.Attempts[0].AttemptId; await Runner().ProcessAsync(replacedId, default);
var replacedRequest = new ValidateStageRuleReport(RuleReviewInputs.Hash(await Raw(replacedTarget, replacedRound, replacedId))); await Prepared(replacedTarget);
await StatusAsync(await flow.Fixture.Http.PostAsJsonAsync(Url(replacedTarget, replacedRound, replacedId), replacedRequest, Json), HttpStatusCode.Conflict); await Absent(replacedId);
var stoppedTarget = await flow.NewAsync(); var stoppedRound = await Prepared(stoppedTarget); var stoppedId = stoppedRound.Attempts[0].AttemptId; await Runner().ProcessAsync(stoppedId, default);
var stopRequest = new ValidateStageRuleReport(RuleReviewInputs.Hash(await Raw(stoppedTarget, stoppedRound, stoppedId))); await flow.StopAsync(stoppedTarget);
await StatusAsync(await flow.Fixture.Http.PostAsJsonAsync(Url(stoppedTarget, stoppedRound, stoppedId), stopRequest, Json), HttpStatusCode.Conflict); await Absent(stoppedId);

// Structurally valid Blocked/NotApplicable/Violation keep their semantic distinction and require no fabricated approval.
foreach (var outcome in new[] { RuleCheckOutcome.Blocked, RuleCheckOutcome.NotApplicable, RuleCheckOutcome.Violation })
{
    var one = await flow.NewAsync(); var package = await Prepared(one); var id = package.Attempts[0].AttemptId;
    probe.AnswerOverride = assignment => RuleReviewJson.Write(new StageRuleReport(assignment.AttemptId, assignment.CheckId, assignment.RequirementKey, assignment.InputsSha256,
        outcome, "Opinion only", outcome == RuleCheckOutcome.Blocked ? [] : [new("materials/task-stage.json", 0, 1)],
        outcome == RuleCheckOutcome.Violation ? [new(Guid.NewGuid(), "Unresolved finding", new("materials/task-stage.json", 0, 1))] : []));
    await Runner().ProcessAsync(id, default); probe.AnswerOverride = null;
    var receipt = RuleReviewJson.Read<StageRuleReportValidationView>(await BodyAsync(await flow.Fixture.Http.PostAsJsonAsync(Url(one, package, id), new ValidateStageRuleReport(RuleReviewInputs.Hash(await Raw(one, package, id))), Json)));
    Check(receipt.StructuralStatus == "WellFormed" && receipt.Report?.Outcome == outcome, "Structural receipt changed substantive opinion.");
}

await flow.StopAsync(target);
Check(await BodyAsync(await flow.Fixture.Http.PostAsJsonAsync(url, request, Json)) == saved && await BodyAsync(await flow.Fixture.Http.PostAsJsonAsync(badUrl, badRequest, Json)) == badSaved, "Historical replay revalidated live state or reactivated work.");
await File.WriteAllTextAsync(Path.Combine(root, "before-restart.json"), saved); await flow.Fixture.DisposeAsync(); flow.Fixture = await Probe.StartAsync(flow.Database, probe);
var restored = await BodyAsync(await flow.Fixture.Http.GetAsync(url)); Check(restored == saved && await BodyAsync(await flow.Fixture.Http.GetAsync(badUrl)) == badSaved, "Restart changed validation receipts.");
await File.WriteAllTextAsync(Path.Combine(root, "after-restart.json"), restored);
await using (var scope = flow.Fixture.Services.CreateAsyncScope()) Check(!await scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>().RuleReviewAttempts.AnyAsync(), "Structural validator changed legacy reports/gate.");
await flow.Fixture.DisposeAsync();
Console.WriteLine("PASS: structural stage report HTTP/SQLite; immutable WellFormed/Invalid receipts; all opinions preserved; two-host/replay/restart; exact raw/hash/ownership; stale/stop/superseded guards; fault/readback rollback; tamper rejection; no model/approval/gate. Evidence: " + root);
