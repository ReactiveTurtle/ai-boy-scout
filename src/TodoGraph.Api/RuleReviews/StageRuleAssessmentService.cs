using Microsoft.EntityFrameworkCore;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.RuleReviews;
using TodoGraph.Infrastructure.Persistence;

namespace TodoGraph.Api.RuleReviews;

public sealed record StageRuleAssessmentIssue(string Code, Guid RunId, Guid ExecutionId, Guid? RoundId, string? RequirementKey, Guid? AttemptId, Guid? FindingId);
public sealed record StageRuleAssessmentFinding(Guid Id, StageRuleHumanDecisionKind? Disposition, string? Reason);
public sealed record StageRuleAssessmentCheck(string RequirementKey, Guid? CheckId, Guid? AttemptId, string? Phase,
    string? StructuralStatus, string? ValidationErrorCode, RuleCheckOutcome? ModelOutcome, int DecisionRevision,
    IReadOnlyList<StageRuleAssessmentFinding> Findings);
public sealed record StageRuleAssessmentRisk(Guid RoundId, Guid AttemptId, string RequirementKey, Guid FindingId, string Reason);
public sealed record StageRulePriorFinding(Guid RunId, Guid ExecutionId, Guid RoundId, Guid AttemptId, string RequirementKey,
    Guid FindingId, StageRuleHumanDecisionKind? Disposition, string? Reason);
public sealed record StageRuleAssessmentView(StageRuleCheckPlan Plan, Guid? BatchId, Guid? CurrentRoundId, string? InputsSha256,
    string ExecutionScope, string InputFreshness, string KnownRulesReportCoverage, int AnswerSavedCount, int WellFormedReportCount,
    IReadOnlyList<StageRuleAssessmentCheck> Checks, IReadOnlyList<StageRuleAssessmentIssue> ReviewBlockers,
    IReadOnlyList<StageRuleAssessmentRisk> AcceptedRisks, IReadOnlyList<StageRulePriorFinding> PriorFindings, IReadOnlyList<string> Limitations);

/// <summary>Derived diagnostic coverage, not a policy verdict, semantic proof or transition gate. Never writes or dispatches.</summary>
public sealed class StageRuleAssessmentService(TodoGraphDbContext db, IProjectRepository projects, IProcessRunRepository runs,
    StageRuleCheckService checks, StageRuleCheckAttempts attempts, StageRuleDispatch dispatch,
    StageRuleReportValidations validations, StageRuleDecisionService decisions)
{
    public async Task<StageRuleAssessmentView?> ReadAsync(Guid projectId, Guid taskId, Guid runId, Guid executionId, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var task = await projects.GetWorkContextAsync(projectId, taskId, token);
        if (task is null) return null;
        var current = await runs.GetForProjectTaskAsync(taskId, token);
        var run = current?.Id == runId ? current : (await runs.ListSupersededAsync(taskId, token)).SingleOrDefault(item => item.Id == runId);
        if (run is null || run.StageExecutions.All(item => item.Id != executionId)) return null;
        var plan = StageRuleCheckPlan.ForExecution(run, executionId);
        var scope = current?.Id != runId || run.CurrentStageExecutionId != executionId ? "Historical" :
            !task.IsArchived && run.Status is ProcessRunStatus.Running or ProcessRunStatus.WaitingForUser or ProcessRunStatus.Blocked ? "Active" : "Inactive";
        var batch = await checks.ReadAsync(projectId, taskId, runId, executionId, token);
        var issues = new List<StageRuleAssessmentIssue>(); var risks = new List<StageRuleAssessmentRisk>(); var prior = new List<StageRulePriorFinding>();
        var limitations = new List<string> { "NotATransitionGate", "ModelOpinionsAreNotProof", "OperatorIdentityNotAuthenticated", "FixLineageNotImplemented" };
        if (plan.Requirements.Any(rule => rule.VerificationKind is null)) limitations.Add("UnspecifiedVerificationKind");
        if (plan.Requirements.Any(rule => rule.VerificationKind is RuleVerificationKind.Behavior or RuleVerificationKind.Execution)) limitations.Add("NoTrustedRuntimeReceipts");
        void Issue(string code, Guid? round = null, string? key = null, Guid? attempt = null, Guid? finding = null) => issues.Add(new(code, runId, executionId, round, key, attempt, finding));
        if (scope != "Active") Issue(scope == "Historical" ? "HistoricalExecution" : "InactiveExecution");
        if (plan.ProjectSelection == ProjectRuleSelection.LegacyUnknown) Issue("ProjectRulesUnknown");
        if (batch is null) Issue("AssignmentsMissing");
        // Metadata only: process each input package once, and retain only small diagnostic projections from history.
        var locations = await (from manifest in db.StageRuleDispatchRounds.AsNoTracking()
            join assignments in db.StageRuleCheckBatches.AsNoTracking() on manifest.BatchId equals assignments.Id
            join owner in db.ProcessRuns.AsNoTracking() on assignments.RunId equals owner.Id
            where owner.ProjectTaskId == taskId || owner.WorkspaceId == taskId orderby manifest.CreatedAt, manifest.RoundId
            select new { manifest.RoundId, manifest.BatchId, manifest.IsCurrent, assignments.RunId, assignments.ExecutionId }).ToArrayAsync(token);
        var currentLocations = locations.Where(item => item.BatchId == batch?.Id && item.IsCurrent).ToArray();
        if (currentLocations.Length > 1 || batch is not null && locations.Any(item => item.BatchId == batch.Id) && currentLocations.Length != 1)
            throw new InvalidDataException("Повреждён указатель текущей постановки; произвольный пакет не выбран.");
        StageRuleAttemptRoundView? round = null; StageRuleDispatchView? queued = null;
        if (currentLocations.SingleOrDefault() is { } currentLocation)
        {
            round = await attempts.ReadAsync(projectId, taskId, runId, executionId, currentLocation.RoundId, token)
                ?? throw new InvalidDataException("Нет закреплённого текущего пакета.");
            queued = await dispatch.ReadAsync(projectId, taskId, runId, executionId, currentLocation.RoundId, token)
                ?? throw new InvalidDataException("Нет текущей постановки.");
        }
        if (round is null) Issue("DispatchMissing");
        var freshness = round is null ? "NotCaptured" : scope != "Active" ? "NotChecked" : "Current";
        var supplement = scope == "Active" && await db.TaskSupplements.AnyAsync(item => item.TaskId == taskId && item.BlocksExecution, token);
        if (supplement) { Issue("PendingSupplement"); if (round is not null) freshness = "NotChecked"; }
        if (round is not null && scope == "Active" && !supplement)
        {
            try { await attempts.DemandFreshAsync(projectId, taskId, round, token); }
            catch (Exception error) when (error is InvalidOperationException or UnauthorizedAccessException or ArgumentException or IOException)
            { freshness = "StaleOrUnavailable"; Issue("InputsChangedOrUnavailable", round.Id); }
        }
        var entries = new List<StageRuleAssessmentCheck>(); var answered = 0; var wellFormed = 0;
        foreach (var requirement in plan.Requirements)
        {
            var check = batch?.Checks.Single(item => item.RequirementKey == requirement.Key);
            var identity = round?.Attempts.Single(item => item.RequirementKey == requirement.Key);
            var work = identity is null ? null : queued!.Attempts.Single(item => item.AttemptId == identity.AttemptId);
            StageRuleReportValidationView? validation = null; StageRuleDecisionsView? disposition = null;
            if (work is not null)
            {
                if (work.Phase == "AnswerSaved")
                {
                    answered++; validation = await validations.ReadPinnedAsync(round!, queued!, work.AttemptId, token);
                    if (validation is null) Issue("ReportValidationMissing", round!.Id, requirement.Key, work.AttemptId);
                    else
                    {
                        disposition = await decisions.ReadPinnedAsync(validation, token);
                        if (validation.StructuralStatus == "WellFormed") wellFormed++;
                        else Issue("InvalidReport", round!.Id, requirement.Key, work.AttemptId);
                    }
                }
                else
                {
                    if (await db.StageRuleReportValidations.AnyAsync(item => item.AttemptId == work.AttemptId, token))
                        throw new InvalidDataException("Receipt существует без сохранённого source answer.");
                    Issue(work.Phase == "NeedsReconciliation" ? "CheckerNeedsReconciliation" : work.Phase == "Blocked" ? "CheckerBlocked" : "AnswerMissing", round!.Id, requirement.Key, work.AttemptId);
                }
            }
            var findings = FindingViews(validation, disposition);
            if (validation?.Report is { } report)
            {
                if (report.Outcome == RuleCheckOutcome.Blocked) Issue("ModelBlocked", round!.Id, requirement.Key, work!.AttemptId);
                if (report.Outcome == RuleCheckOutcome.NotApplicable && disposition!.Subjects.Single().CurrentDecision?.Kind != StageRuleHumanDecisionKind.NotApplicableConfirmed)
                    Issue("UnconfirmedApplicability", round!.Id, requirement.Key, work!.AttemptId);
                foreach (var finding in findings)
                {
                    if (finding.Disposition is null || finding.Disposition == StageRuleHumanDecisionKind.NeedsFix)
                        Issue(finding.Disposition is null ? "UnresolvedFinding" : "FindingNeedsFix", round!.Id, requirement.Key, work!.AttemptId, finding.Id);
                    if (finding.Disposition == StageRuleHumanDecisionKind.RiskAccepted)
                        risks.Add(new(round!.Id, work!.AttemptId, requirement.Key, finding.Id, finding.Reason!));
                }
            }
            entries.Add(new(requirement.Key, check?.CheckId, identity?.AttemptId, work?.Phase, validation?.StructuralStatus,
                validation?.ErrorCode, validation?.Report?.Outcome, disposition?.Revision ?? 0, findings));
        }
        foreach (var location in locations.Where(item => item.RoundId != round?.Id))
        {
            var previous = await attempts.ReadAsync(projectId, taskId, location.RunId, location.ExecutionId, location.RoundId, token)
                ?? throw new InvalidDataException("Отсутствует прежний пакет попыток.");
            var previousWork = await dispatch.ReadAsync(projectId, taskId, location.RunId, location.ExecutionId, location.RoundId, token)
                ?? throw new InvalidDataException("Отсутствует прежняя постановка.");
            foreach (var item in previousWork.Attempts)
            {
                if (item.Phase != "AnswerSaved")
                {
                    if (await db.StageRuleReportValidations.AnyAsync(saved => saved.AttemptId == item.AttemptId, token))
                        throw new InvalidDataException("Прежний receipt потерял source answer.");
                    continue;
                }
                var validation = await validations.ReadPinnedAsync(previous, previousWork, item.AttemptId, token);
                if (validation is null) { issues.Add(new("PriorAnswerNotValidated", location.RunId, location.ExecutionId, location.RoundId, item.RequirementKey, item.AttemptId, null)); continue; }
                var disposition = await decisions.ReadPinnedAsync(validation, token);
                foreach (var finding in FindingViews(validation, disposition))
                {
                    prior.Add(new(location.RunId, location.ExecutionId, location.RoundId, item.AttemptId, item.RequirementKey, finding.Id, finding.Disposition, finding.Reason));
                    if (finding.Disposition != StageRuleHumanDecisionKind.FindingRejected)
                        issues.Add(new("PriorFindingRequiresReview", location.RunId, location.ExecutionId, location.RoundId, item.RequirementKey, item.AttemptId, finding.Id));
                }
            }
        }
        var coverage = round is null ? "NotDispatched" : wellFormed == plan.Requirements.Count ? "StructurallyComplete" : "Incomplete";
        return new(plan, batch?.Id, round?.Id, round?.InputsSha256, scope, freshness, coverage, answered, wellFormed,
            entries.AsReadOnly(), issues.AsReadOnly(), risks.AsReadOnly(), prior.AsReadOnly(), limitations.AsReadOnly());
    }
    private static IReadOnlyList<StageRuleAssessmentFinding> FindingViews(StageRuleReportValidationView? validation, StageRuleDecisionsView? decisions) =>
        validation?.Report is { Outcome: RuleCheckOutcome.Violation } report ? report.Findings.Select(finding =>
        {
            var current = decisions!.Subjects.Single(item => item.FindingId == finding.Id).CurrentDecision;
            return new StageRuleAssessmentFinding(finding.Id, current?.Kind, current?.Reason);
        }).ToArray() : [];
}
