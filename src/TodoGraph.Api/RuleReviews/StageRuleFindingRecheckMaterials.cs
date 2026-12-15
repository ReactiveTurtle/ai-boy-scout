using Microsoft.EntityFrameworkCore;
using TodoGraph.Domain.RuleReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.RuleReviews;

namespace TodoGraph.Api.RuleReviews;

public sealed record StageRuleFindingRecheckSource(Guid ProjectId, Guid TaskId, Guid RunId, Guid ExecutionId, Guid RoundId,
    Guid AttemptId, string InputsSha256, string AnswerSha256, string ValidationSha256);

/// <summary>Hash-bound, host-assembled pinned input. A historical projection, not permission to run.</summary>
public sealed class StageRuleFindingRecheckInputs
{
    public const string ContractVersion = "stage-rule-finding-recheck-input-v1";
    internal StageRuleFindingRecheckInputs(StageRuleFindingRecheckSource source, StageRuleFixClaimView claim, string claimSha256,
        string needsFixEventSha256, StageRuleRequirement requirement, RuleReviewFinding finding, StageRuleAttemptInputs sourceInputs, StageRuleAttemptInputs targetInputs)
    {
        Source = source; Claim = claim; ClaimSha256 = claimSha256; NeedsFixEventSha256 = needsFixEventSha256;
        Requirement = requirement; Finding = finding; SourceInputs = sourceInputs; TargetInputs = targetInputs; InputsSha256 = Hash();
    }
    public StageRuleFindingRecheckSource Source { get; }
    public StageRuleFixClaimView Claim { get; }
    public string ClaimSha256 { get; }
    public string NeedsFixEventSha256 { get; }
    public StageRuleRequirement Requirement { get; }
    public RuleReviewFinding Finding { get; }
    public StageRuleAttemptInputs SourceInputs { get; }
    public StageRuleAttemptInputs TargetInputs { get; }
    public string InputsSha256 { get; }
    public void DemandIntegrity()
    {
        if (InputsSha256 != Hash()) throw new InvalidDataException("Изменён собранный контекст перепроверки.");
    }
    private string Hash() => RuleReviewInputs.Hash(RuleReviewJson.Write(new
        { ContractVersion, Source, Claim, ClaimSha256, NeedsFixEventSha256, Requirement, Finding, SourceInputs, TargetInputs }));
}

public sealed class StageRuleFindingRecheckMaterials(TodoGraphDbContext db, StageRuleFixClaimService claims,
    StageRuleCheckAttempts attempts, StageRuleDispatch dispatch, StageRuleReportValidations validations, StageRuleDecisionService decisions)
{
    public async Task<StageRuleFindingRecheckInputs?> ReadAsync(Guid projectId, Guid taskId, Guid runId, Guid executionId,
        Guid sourceRoundId, Guid sourceAttemptId, Guid findingId, Guid claimId, CancellationToken token)
    {
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(token) : null;
        var history = await claims.ReadAsync(projectId, taskId, runId, executionId, sourceRoundId, sourceAttemptId, findingId, token);
        var claim = history?.History.SingleOrDefault(item => item.Id == claimId);
        if (history is null || claim is null) return null;
        var source = await attempts.ReadAsync(projectId, taskId, runId, executionId, sourceRoundId, token) ?? throw new InvalidDataException("Нет исходного пакета.");
        var target = await attempts.ReadAsync(projectId, taskId, runId, executionId, claim.TargetRoundId, token) ?? throw new InvalidDataException("Нет связанного пакета.");
        var receipt = await validations.ReadAsync(projectId, taskId, runId, executionId, sourceRoundId, sourceAttemptId, token)
            ?? throw new InvalidDataException("Нет исходного receipt.");
        var claimRow = await db.StageRuleFixClaims.AsNoTracking().SingleAsync(row => row.Id == claim.Id, token);
        var receiptRow = await db.StageRuleReportValidations.AsNoTracking().SingleAsync(row => row.AttemptId == sourceAttemptId, token);
        return new(new(projectId, taskId, runId, executionId, sourceRoundId, sourceAttemptId, history.SourceInputsSha256, history.SourceAnswerSha256, receiptRow.ReceiptSha256),
            claim, claimRow.ClaimSha256, claimRow.SourceDecisionEventSha256, source.Plan.Requirements.Single(rule => rule.Key == history.RequirementKey),
            receipt.Report!.Findings.Single(item => item.Id == findingId), source.Inputs, target.Inputs);
    }
    public async Task DemandCurrentAsync(StageRuleFindingRecheckInputs input, CancellationToken token)
    {
        input.DemandIntegrity(); var id = input.Source;
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(token) : null;
        var pinned = await ReadAsync(id.ProjectId, id.TaskId, id.RunId, id.ExecutionId, id.RoundId, id.AttemptId, input.Finding.Id, input.Claim.Id, token);
        if (pinned is null || pinned.InputsSha256 != input.InputsSha256) throw new InvalidDataException("Контекст не совпадает с durable источниками.");
        var head = await db.StageRuleFixClaimHeads.AsNoTracking().SingleAsync(row => row.SourceAttemptId == id.AttemptId && row.FindingId == input.Finding.Id, token);
        if (head.LastClaimSha256 != input.ClaimSha256) throw new UnauthorizedAccessException("Заявление заменено новой редакцией.");
        var target = await attempts.ReadAsync(id.ProjectId, id.TaskId, id.RunId, id.ExecutionId, input.Claim.TargetRoundId, token) ?? throw new InvalidDataException("Пакет потерян.");
        if (await dispatch.ReadAsync(id.ProjectId, id.TaskId, id.RunId, id.ExecutionId, target.Id, token) is not { IsCurrent: true })
            throw new UnauthorizedAccessException("Связанный пакет больше не текущий.");
        var sourceRound = await attempts.ReadAsync(id.ProjectId, id.TaskId, id.RunId, id.ExecutionId, id.RoundId, token) ?? throw new InvalidDataException("Source потерян.");
        var sourceWork = await dispatch.ReadAsync(id.ProjectId, id.TaskId, id.RunId, id.ExecutionId, id.RoundId, token) ?? throw new InvalidDataException("Source dispatch потерян.");
        var receipt = await validations.ReadPinnedAsync(sourceRound, sourceWork, id.AttemptId, token) ?? throw new InvalidDataException("Source receipt потерян.");
        var decision = (await decisions.ReadPinnedAsync(receipt, token)).Subjects.Single(item => item.FindingId == input.Finding.Id).CurrentDecision;
        if (decision?.Kind != StageRuleHumanDecisionKind.NeedsFix ||
            (await db.StageRuleDecisionEvents.AsNoTracking().SingleAsync(row => row.Id == decision.Id, token)).EventSha256 != input.NeedsFixEventSha256)
            throw new UnauthorizedAccessException("Исходное решение NeedsFix изменилось.");
        await attempts.DemandFreshAsync(id.ProjectId, id.TaskId, target, token);
    }
}
