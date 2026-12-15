using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Domain.RuleReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;
using TodoGraph.Infrastructure.RuleReviews;

namespace TodoGraph.Api.RuleReviews;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DispatchStageRuleFindingRecheck([property: JsonRequired] Guid ExpectedRecheckId, [property: JsonRequired] string ExpectedInputsSha256);
public sealed record StageRuleFindingRecheckDispatchView(Guid RecheckId, DateTimeOffset CreatedAt, string Phase, Guid? ChatId,
    string? Error, string? AnswerText, string? AnswerSha256);
internal sealed record StageRuleFindingRecheckWork(StageRuleFindingRecheckAssignment Assignment, StageRuleFindingRecheckDispatchRecord Entry);

public sealed class StageRuleFindingRecheckDispatch(TodoGraphDbContext db, StageRuleFindingRecheckJobs jobs, StageRuleFindingRecheckMaterials materials)
{
    public const string ContractVersion = "stage-rule-finding-recheck-dispatch-v1";
    public static string ChatTitle(Guid id) => $"Перепроверка находки этапа · {id:N}";
    public async Task<StageRuleFindingRecheckDispatchView?> QueueAsync(Guid projectId, Guid taskId, Guid runId, Guid executionId,
        Guid sourceRoundId, Guid sourceAttemptId, Guid findingId, Guid claimId, DispatchStageRuleFindingRecheck request, CancellationToken token)
    {
        if (request.ExpectedRecheckId == Guid.Empty || string.IsNullOrWhiteSpace(request.ExpectedInputsSha256)) throw new ArgumentException("Нужны ожидаемые RecheckId и hash контекста.");
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var assignment = await jobs.ReadAssignmentAsync(projectId, taskId, runId, executionId, sourceRoundId, sourceAttemptId, findingId, claimId, token);
        if (assignment is null) return null;
        if (request.ExpectedRecheckId != assignment.RecheckId || request.ExpectedInputsSha256 != assignment.Inputs.InputsSha256)
            throw new InvalidOperationException("Выбрано другое задание или контекст перепроверки.");
        var existing = await db.StageRuleFindingRecheckDispatches.AsNoTracking().SingleOrDefaultAsync(row => row.RecheckId == assignment.RecheckId, token);
        if (existing is not null) return View(existing, assignment); // Historical replay never activates work or reads live files.
        await materials.DemandCurrentAsync(assignment.Inputs, token);
        var row = new StageRuleFindingRecheckDispatchRecord { RecheckId = assignment.RecheckId, CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            ContractVersion = ContractVersion, InputsSha256 = assignment.Inputs.InputsSha256 };
        row.DispatchSha256 = DispatchHash(row); db.StageRuleFindingRecheckDispatches.Add(row); await db.SaveChangesAsync(token);
        var saved = await db.StageRuleFindingRecheckDispatches.AsNoTracking().SingleOrDefaultAsync(item => item.RecheckId == row.RecheckId, token)
            ?? throw new InvalidDataException("Постановка перепроверки не сохранилась.");
        var view = View(saved, assignment); await materials.DemandCurrentAsync(assignment.Inputs, token);
        await transaction.CommitAsync(token); return view;
    }
    public async Task<StageRuleFindingRecheckDispatchView?> ReadAsync(Guid projectId, Guid taskId, Guid runId, Guid executionId,
        Guid sourceRoundId, Guid sourceAttemptId, Guid findingId, Guid claimId, CancellationToken token)
    {
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(token) : null;
        var assignment = await jobs.ReadAssignmentAsync(projectId, taskId, runId, executionId, sourceRoundId, sourceAttemptId, findingId, claimId, token);
        if (assignment is null) return null;
        var row = await db.StageRuleFindingRecheckDispatches.AsNoTracking().SingleOrDefaultAsync(item => item.RecheckId == assignment.RecheckId, token);
        return row is null ? null : View(row, assignment);
    }
    internal async Task<StageRuleFindingRecheckWork?> LoadWorkAsync(Guid id, CancellationToken token)
    {
        var entry = await db.StageRuleFindingRecheckDispatches.AsNoTracking().SingleOrDefaultAsync(row => row.RecheckId == id, token);
        if (entry is null) return null;
        var location = await (from job in db.StageRuleFindingRechecks.AsNoTracking()
            join claim in db.StageRuleFixClaims.AsNoTracking() on job.ClaimId equals claim.Id
            join attempt in db.StageRuleCheckAttempts.AsNoTracking() on claim.SourceAttemptId equals attempt.Id
            join round in db.StageRuleAttemptRounds.AsNoTracking() on attempt.RoundId equals round.Id
            join batch in db.StageRuleCheckBatches.AsNoTracking() on round.BatchId equals batch.Id
            join run in db.ProcessRuns.AsNoTracking() on batch.RunId equals run.Id where job.Id == id
            select new { claim.Id, claim.FindingId, claim.SourceAttemptId, RoundId = round.Id, batch.RunId, batch.ExecutionId, ProjectTaskId = run.WorkspaceId ?? run.ProjectTaskId!.Value }).SingleAsync(token);
        var projectId = await TodoGraph.Infrastructure.Persistence.WorkContextQueries.ProjectIdAsync(db, location.ProjectTaskId, token);
        var assignment = await jobs.ReadAssignmentAsync(projectId, location.ProjectTaskId, location.RunId, location.ExecutionId,
            location.RoundId, location.SourceAttemptId, location.FindingId, location.Id, token) ?? throw new InvalidDataException("Нет закреплённого задания перепроверки.");
        View(entry, assignment); return new(assignment, entry);
    }
    internal static StageRuleFindingRecheckDispatchView View(StageRuleFindingRecheckDispatchRecord row, StageRuleFindingRecheckAssignment assignment)
    {
        if (row.RecheckId != assignment.RecheckId || row.ContractVersion != ContractVersion || row.CreatedAt is <= 0 or > 253402300799999 ||
            row.InputsSha256 != assignment.Inputs.InputsSha256 || row.DispatchSha256 != DispatchHash(row) || row.Epoch < 0 || row.LeaseUntil < 0 ||
            row.Phase is not ("Queued" or "CreatingChat" or "Ready" or "Sending" or "AnswerSaved" or "Blocked" or "NeedsReconciliation") || row.ChatId == Guid.Empty ||
            row.Phase is "Ready" or "Sending" or "AnswerSaved" && row.ChatId is null || row.Phase is "Queued" or "CreatingChat" && row.ChatId is not null ||
            row.Phase == "AnswerSaved" && (row.AnswerText is null || row.AnswerText.Length > 100000 || row.AnswerSha256 != AnswerHash(row, row.AnswerText)) ||
            row.Phase != "AnswerSaved" && (row.AnswerText is not null || row.AnswerSha256 is not null)) throw new InvalidDataException("Повреждено состояние перепроверки; ремонт/повторная отправка запрещены.");
        if (row.AnswerText is { } raw)
        {
            try { Parse(raw, assignment); }
            catch (StageRuleReportException error) { throw new InvalidDataException("Сохранённый raw opinion не соответствует заданию.", error); }
        }
        return new(row.RecheckId, DateTimeOffset.FromUnixTimeMilliseconds(row.CreatedAt), row.Phase, row.ChatId, row.Error, row.AnswerText, row.AnswerSha256);
    }
    internal static StageRuleFindingRecheckReport Parse(string raw, StageRuleFindingRecheckAssignment assignment) => StageRuleFindingRecheckReports.Parse(raw,
        assignment.RecheckId, assignment.Inputs.Claim.Id, assignment.Inputs.Source.AttemptId, assignment.Inputs.Finding.Id, assignment.Inputs.InputsSha256,
        OpenCodeStageRuleFindingRechecker.Files(assignment));
    private static string DispatchHash(StageRuleFindingRecheckDispatchRecord row) => RuleReviewInputs.Hash(RuleReviewJson.Write(new
        { row.RecheckId, row.CreatedAt, row.ContractVersion, row.InputsSha256 }));
    internal static string AnswerHash(StageRuleFindingRecheckDispatchRecord row, string raw) => RuleReviewInputs.Hash(RuleReviewJson.Write(new
        { row.RecheckId, row.ChatId, row.InputsSha256, raw }));
}
