using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TodoGraph.Api.Endpoints;
using TodoGraph.Application.Processes;
using TodoGraph.Api.RuleReviews;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.RuleReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.RuleReviews;
using static Flow;

if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("BOY_SCOUT_VERIFY_SESSION"))) throw new Exception("Use invoke-verify.ps1.");
var root = Directory.CreateDirectory(Path.Combine("artifacts", "stage-rule-assessment", Guid.NewGuid().ToString("N"))).FullName;
var probe = new Probe(); var flow = new Flow(root, await Probe.StartAsync(Path.Combine(root, "test.db"), probe)); await flow.InitAsync(); var context = new Context(flow, probe);
bool Has(StageRuleAssessmentView view, string code) => view.ReviewBlockers.Any(item => item.Code == code);
var bare = await context.StartWithoutChecksAsync(flow.ProcessId); var data = await context.DataAsync(); var untouched = await context.ReadAsync(bare);
Check(untouched.Checks.Count == 2 && untouched.Checks.All(item => item.CheckId is null) && Has(untouched, "AssignmentsMissing") && untouched.KnownRulesReportCoverage == "NotDispatched", "No-batch assessment silently enrolled or omitted rules.");
Check(await context.DataAsync() == data && probe.Creates == 0, "Assessment wrote or dispatched work.");
await context.PublishAsync(flow.ProcessId, false);
Check((await context.ReadAsync(bare)).Plan.ProjectSelection == ProjectRuleSelection.NotPublished, "Late publication changed old provenance.");
var target = await flow.NewAsync(); var known = await context.ReadAsync(target);
Check(known.Checks.Select(item => item.RequirementKey).SequenceEqual(["stage:A", "stage:B", "project:A", "project:C"]) && known.Checks.Select(item => item.CheckId).Distinct().Count() == 4, "Namespaced rules deduplicated.");
Check(known.Plan.Requirements[0].VerificationKind is null && known.Plan.Requirements[2].VerificationKind == RuleVerificationKind.Execution && known.Plan.Requirements[3].VerificationKind == RuleVerificationKind.Behavior && known.Limitations.Contains("NoTrustedRuntimeReceipts"), "Unspecified/runtime proof was inferred.");
var round = await context.PrepareAsync(target); Check((await context.ReadAsync(target)).CurrentRoundId is null, "Prepared round was promoted without dispatch.");
await context.QueueAsync(target, round); var queued = await context.ReadAsync(target);
Check(queued.CurrentRoundId == round.Id && queued.InputFreshness == "Current" && queued.Checks.Count == 4 && queued.ReviewBlockers.Count(item => item.Code == "AnswerMissing") == 4, "Pending assignments were hidden.");
await context.AnswerAsync(target, round, "stage:A", RuleCheckOutcome.NoViolation, false); var rawOnly = await context.ReadAsync(target);
Check(rawOnly.AnswerSavedCount == 1 && rawOnly.WellFormedReportCount == 0 && Has(rawOnly, "ReportValidationMissing"), "Raw answer counted as validated.");
await context.ValidateAsync(target, round, round.Attempts.Single(item => item.RequirementKey == "stage:A").AttemptId);
var violation = (await context.AnswerAsync(target, round, "stage:B", RuleCheckOutcome.Violation, true))!;
Check((await context.ReadAsync(target)).ReviewBlockers.Count(item => item.Code == "UnresolvedFinding") == 2, "Missing individual finding decisions were hidden.");
await context.DecideAsync(target, round, violation, violation.Report!.Findings[0].Id, "RiskAccepted");
await context.DecideAsync(target, round, violation, violation.Report.Findings[1].Id, "NeedsFix");
var partly = await context.ReadAsync(target); Check(partly.AcceptedRisks.Count == 1 && Has(partly, "FindingNeedsFix") && partly.Checks.Single(item => item.RequirementKey == "stage:B").ModelOutcome == RuleCheckOutcome.Violation, "Risk erased violation or NeedsFix.");
await context.DecideAsync(target, round, violation, violation.Report.Findings[1].Id, "FindingRejected");
await context.DecideAsync(target, round, violation, violation.Report.Findings[0].Id, "NeedsFix");
Check((await context.ReadAsync(target)).AcceptedRisks.Count == 0, "Assessment reused superseded risk event.");
await context.DecideAsync(target, round, violation, violation.Report.Findings[0].Id, "RiskAccepted");
var applicability = (await context.AnswerAsync(target, round, "project:A", RuleCheckOutcome.NotApplicable, true))!;
Check(Has(await context.ReadAsync(target), "UnconfirmedApplicability"), "Model self-confirmed applicability.");
await context.DecideAsync(target, round, applicability, null, "NotApplicableConfirmed");
await context.AnswerAsync(target, round, "project:C", RuleCheckOutcome.Blocked, true); var structurallyComplete = await context.ReadAsync(target);
Check(structurallyComplete.KnownRulesReportCoverage == "StructurallyComplete" && structurallyComplete.WellFormedReportCount == 4 && Has(structurallyComplete, "ModelBlocked") && !Has(structurallyComplete, "UnconfirmedApplicability"), "Structural completeness was confused with successful checking.");
await Integrity.RunAsync(context, target, round, violation);
var oldRawId = violation.AttemptId; var replacement = await context.PrepareAsync(target); await context.QueueAsync(target, replacement);
foreach (var rule in replacement.Plan.Requirements) await context.AnswerAsync(target, replacement, rule.Key, RuleCheckOutcome.NoViolation, true);
var clean = await context.ReadAsync(target);
Check(clean.CurrentRoundId == replacement.Id && clean.KnownRulesReportCoverage == "StructurallyComplete" && clean.AcceptedRisks.Count == 0 && clean.PriorFindings.Count == 2 &&
    clean.ReviewBlockers.Count(item => item.Code == "PriorFindingRequiresReview") == 1 && clean.PriorFindings.Any(item => item.AttemptId == oldRawId && item.Disposition == StageRuleHumanDecisionKind.RiskAccepted), "Clean retry forgot prior finding or transferred risk.");
await File.WriteAllTextAsync(Path.Combine(root, "active-assessment.json"), RuleReviewJson.Write(clean));
await Integrity.HistoricalAsync(context, target, violation);
data = await context.DataAsync(); var sends = probe.Sends; await context.ReadAsync(target); await context.ReadAsync(target);
Check(await context.DataAsync() == data && probe.Sends == sends, "Assessment created receipts/events, changed work or called model.");
await flow.EditTaskAsync(target); Check(Has(await context.ReadAsync(target), "InputsChangedOrUnavailable"), "Live DB edit did not stale the pinned inputs.");

// Missing/unknown/invalid responses retain exact coverage and do not invent conclusions.
var unknown = await flow.NewAsync(); var unknownRound = await context.PrepareAsync(unknown); await context.QueueAsync(unknown, unknownRound); var unknownId = unknownRound.Attempts[0].AttemptId;
probe.FailCreate = unknownId; await flow.Fixture.Services.GetRequiredService<StageRuleCheckerRunner>().ProcessAsync(unknownId, default); probe.FailCreate = null;
Check(Has(await context.ReadAsync(unknown), "CheckerNeedsReconciliation"), "Unknown creation reported as success.");
var invalid = await flow.NewAsync(); var invalidRound = await context.PrepareAsync(invalid); await context.QueueAsync(invalid, invalidRound); var invalidId = invalidRound.Attempts[0].AttemptId;
probe.AnswerOverride = assignment => Probe.Answer(assignment).Replace("\"length\":1", "\"length\":2147483647", StringComparison.Ordinal);
await flow.Fixture.Services.GetRequiredService<StageRuleCheckerRunner>().ProcessAsync(invalidId, default); probe.AnswerOverride = null; await context.ValidateAsync(invalid, invalidRound, invalidId);
Check(Has(await context.ReadAsync(invalid), "InvalidReport"), "Invalid structured receipt counted as complete.");
var unvalidated = await flow.NewAsync(); var priorRound = await context.PrepareAsync(unvalidated); await context.QueueAsync(unvalidated, priorRound);
await context.AnswerAsync(unvalidated, priorRound, "stage:A", RuleCheckOutcome.NoViolation, false);
var nextRound = await context.PrepareAsync(unvalidated); await context.QueueAsync(unvalidated, nextRound);
Check(Has(await context.ReadAsync(unvalidated), "PriorAnswerNotValidated"), "Unvalidated previous answer was silently discarded.");

var filePath = Path.Combine(flow.DirectoryPath, "assessment-evidence.txt"); await File.WriteAllTextAsync(filePath, "Original edition");
var fileTarget = await flow.NewAsync(); var fileRound = await context.PrepareAsync(fileTarget, new StageRuleSelectedFile("assessment-evidence.txt", RuleReviewInputs.Hash("Original edition"))); await context.QueueAsync(fileTarget, fileRound);
await File.WriteAllTextAsync(filePath, "Changed edition"); Check((await context.ReadAsync(fileTarget)).InputFreshness == "StaleOrUnavailable", "File edit did not invalidate active inputs.");
File.Delete(filePath); await flow.StopAsync(fileTarget); var inactive = await context.ReadAsync(fileTarget);
Check(inactive.ExecutionScope == "Inactive" && inactive.InputFreshness == "NotChecked" && Has(inactive, "InactiveExecution"), "Stopped read required missing live files or claimed freshness.");
var historical = await context.ReadAsync(target); Check(historical.ExecutionScope == "Active", "Fixture current execution unexpectedly changed.");
await flow.StopAsync(target);
(await flow.Fixture.Http.PostAsJsonAsync(flow.RunUrl(target.TaskId) + "/switch", new SwitchProcessRunRequest(target.Run.Id, flow.OtherProcessId), Json)).EnsureSuccessStatusCode();
historical = await context.ReadAsync(target); Check(historical.ExecutionScope == "Historical" && historical.InputFreshness == "NotChecked" && Has(historical, "HistoricalExecution"), "Historical read looked active.");
var switchedRun = (await flow.Fixture.Http.GetFromJsonAsync<ProcessRunDto>(flow.RunUrl(target.TaskId), Json))!; var switched = await context.AttachAsync(target.TaskId, switchedRun);
var switchedAssessment = await context.ReadAsync(switched);
Check(switchedAssessment.PriorFindings.Count == 2 && switchedAssessment.PriorFindings.All(item => item.RunId == target.Run.Id), "Switch/recovery boundary lost task-wide prior provenance.");

var legacy = await context.StartWithoutChecksAsync(flow.ProcessId);
await using (var scope = flow.Fixture.Services.CreateAsyncScope())
{
    var db = scope.ServiceProvider.GetRequiredService<TodoGraphDbContext>(); await db.RunProjectStageRules.Where(row => row.ProcessRunId == legacy.Run.Id).ExecuteDeleteAsync();
    await db.ProcessRuns.Where(row => row.Id == legacy.Run.Id).ExecuteUpdateAsync(update => update.SetProperty(row => row.ProjectStageRulesSha256, (string?)null));
}
var legacyAssessment = await context.ReadAsync(legacy); Check(legacyAssessment.Plan.ProjectSelection == ProjectRuleSelection.LegacyUnknown && Has(legacyAssessment, "ProjectRulesUnknown"), "Legacy unknown treated as complete project rules.");
await context.PublishAsync(flow.OtherProcessId, true); var empty = await context.StartWithoutChecksAsync(flow.OtherProcessId); var noEmptyDispatch = await context.ReadAsync(empty);
Check(noEmptyDispatch.Plan.ProjectSetExplicitlyEmpty && noEmptyDispatch.KnownRulesReportCoverage == "NotDispatched", "Empty plan pretended a dispatch happened.");
await context.EnsureChecksAsync(empty); var emptyRound = await context.PrepareAsync(empty); await context.QueueAsync(empty, emptyRound); var emptyView = await context.ReadAsync(empty);
Check(emptyView.Checks.Count == 0 && emptyView.WellFormedReportCount == 0 && emptyView.KnownRulesReportCoverage == "StructurallyComplete", "Empty dispatch created fake check/result.");
foreach (var foreign in new[] { Context.Url(target).Replace(flow.ProjectId.ToString(), Guid.NewGuid().ToString()), Context.Url(target).Replace(target.TaskId.ToString(), Guid.NewGuid().ToString()),
    Context.Url(target).Replace(target.Run.Id.ToString(), Guid.NewGuid().ToString()), Context.Url(target).Replace(target.Run.CurrentStageExecutionId!.Value.ToString(), Guid.NewGuid().ToString()) })
    await StatusAsync(await flow.Fixture.Http.GetAsync(foreign), HttpStatusCode.NotFound);
var before = await BodyAsync(await flow.Fixture.Http.GetAsync(Context.Url(target))); data = await context.DataAsync(); await File.WriteAllTextAsync(Path.Combine(root, "before-restart.json"), before);
await flow.Fixture.DisposeAsync(); flow.Fixture = await Probe.StartAsync(flow.Database, probe); var after = await BodyAsync(await flow.Fixture.Http.GetAsync(Context.Url(target)));
Check(before == after && data == await context.DataAsync(), "Restart assessment changed identities/data or wrote state."); await File.WriteAllTextAsync(Path.Combine(root, "after-restart.json"), after);
await flow.Fixture.DisposeAsync(); Console.WriteLine("PASS: readonly full stage assessment HTTP/SQLite; namespaced own/project coverage; missing/raw/invalid/blocked/applicability/finding diagnostics; latest risk distinct from outcome; stale/inactive/history; task-wide prior findings and unvalidated answers; legacy/empty distinction; integrity/ownership/restart; no writes/model/gate. Evidence: " + root);
