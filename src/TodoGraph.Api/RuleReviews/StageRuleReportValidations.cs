using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Domain.RuleReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;
using TodoGraph.Infrastructure.RuleReviews;

namespace TodoGraph.Api.RuleReviews;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ValidateStageRuleReport([property: JsonRequired] string ExpectedAnswerSha256);
public sealed record StageRuleReportValidationView(Guid AttemptId, Guid RoundId, DateTimeOffset CreatedAt, string ContractVersion,
    string InputsSha256, string AnswerSha256, string StructuralStatus, StageRuleReport? Report, string? ErrorCode);

/// <summary>Immutable structural receipts only. No human approval, semantic sufficiency, report repair or stage gate.</summary>
public sealed class StageRuleReportValidations(TodoGraphDbContext db, StageRuleCheckAttempts attempts, StageRuleDispatch dispatch)
{
    public async Task<StageRuleReportValidationView?> ValidateAsync(Guid projectId, Guid taskId, Guid runId, Guid executionId,
        Guid roundId, Guid attemptId, string expectedAnswerSha256, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(expectedAnswerSha256)) throw new ArgumentException("Нужен ожидаемый SHA текста ответа.");
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var source = await LoadAsync(projectId, taskId, runId, executionId, roundId, attemptId, token);
        if (source is null) return null;
        if (source.AnswerSha256 != expectedAnswerSha256) throw new InvalidOperationException("Выбран другой ответ checker.");
        var existing = await db.StageRuleReportValidations.AsNoTracking().SingleOrDefaultAsync(row => row.AttemptId == attemptId, token);
        if (existing is not null) return View(existing, source);
        if (!source.IsCurrent) throw new InvalidOperationException("Постановка проверок заменена.");
        await attempts.DemandFreshAsync(projectId, taskId, source.Round, token);
        var parsed = Parse(source);
        var row = new StageRuleReportValidationRecord { AttemptId = attemptId, RoundId = roundId, ChatId = source.ChatId,
            CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), ContractVersion = StageRuleReports.ContractVersion,
            InputsSha256 = source.Round.InputsSha256, AnswerSha256 = source.AnswerSha256, SourceAnswerSha256 = source.SourceAnswerSha256,
            StructuralStatus = parsed.Report is null ? "Invalid" : "WellFormed", ReportJson = parsed.Report is null ? null : RuleReviewJson.Write(parsed.Report), ErrorCode = parsed.ErrorCode };
        row.ReceiptSha256 = ReceiptHash(row); db.StageRuleReportValidations.Add(row); await db.SaveChangesAsync(token);
        var saved = await db.StageRuleReportValidations.AsNoTracking().SingleOrDefaultAsync(item => item.AttemptId == attemptId, token)
            ?? throw new InvalidDataException("Результат валидации не сохранился.");
        var view = View(saved, source);
        await attempts.DemandFreshAsync(projectId, taskId, source.Round, token);
        await transaction.CommitAsync(token); return view;
    }
    public async Task<StageRuleReportValidationView?> ReadAsync(Guid projectId, Guid taskId, Guid runId, Guid executionId,
        Guid roundId, Guid attemptId, CancellationToken token)
    {
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(token) : null;
        var source = await LoadAsync(projectId, taskId, runId, executionId, roundId, attemptId, token);
        if (source is null) return null;
        var row = await db.StageRuleReportValidations.AsNoTracking().SingleOrDefaultAsync(item => item.AttemptId == attemptId, token);
        return row is null ? null : View(row, source);
    }
    // The assessment has already validated ownership, the complete round and dispatch under this same transaction.
    internal async Task<StageRuleReportValidationView?> ReadPinnedAsync(StageRuleAttemptRoundView round, StageRuleDispatchView queued, Guid attemptId, CancellationToken token)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("Pinned read requires a caller-owned transaction.");
        var source = await PinnedSourceAsync(round, queued, attemptId, token);
        if (source is null) return null;
        var row = await db.StageRuleReportValidations.AsNoTracking().SingleOrDefaultAsync(item => item.AttemptId == attemptId, token);
        return row is null ? null : View(row, source);
    }
    private sealed record Source(StageRuleAttemptRoundView Round, StageRuleAttemptIdentity Identity, Guid ChatId,
        bool IsCurrent, string Answer, string AnswerSha256, string SourceAnswerSha256);
    private async Task<Source?> LoadAsync(Guid projectId, Guid taskId, Guid runId, Guid executionId, Guid roundId, Guid attemptId, CancellationToken token)
    {
        var round = await attempts.ReadAsync(projectId, taskId, runId, executionId, roundId, token);
        var identity = round?.Attempts.SingleOrDefault(item => item.AttemptId == attemptId);
        if (round is null || identity is null) return null;
        var queued = await dispatch.ReadAsync(projectId, taskId, runId, executionId, roundId, token);
        if (queued is null) throw new InvalidOperationException("Попытка ещё не поставлена проверяющему.");
        return await PinnedSourceAsync(round, queued, attemptId, token);
    }
    private async Task<Source?> PinnedSourceAsync(StageRuleAttemptRoundView round, StageRuleDispatchView queued, Guid attemptId, CancellationToken token)
    {
        if (queued.RoundId != round.Id) throw new InvalidDataException("Постановка не относится к закреплённому пакету.");
        var identity = round.Attempts.SingleOrDefault(item => item.AttemptId == attemptId);
        if (identity is null) return null;
        var source = queued.Attempts.Single(item => item.AttemptId == attemptId);
        if (source.Phase != "AnswerSaved" || source.AnswerText is null || source.ChatId is null)
            throw new InvalidOperationException("Сохранённого ответа checker ещё нет.");
        var entry = await db.StageRuleAttemptDispatches.AsNoTracking().SingleAsync(item => item.AttemptId == attemptId, token);
        return new(round, identity, source.ChatId.Value, queued.IsCurrent, source.AnswerText, RuleReviewInputs.Hash(source.AnswerText), entry.AnswerSha256!);
    }
    private static (StageRuleReport? Report, string? ErrorCode) Parse(Source source)
    {
        var assignment = new StageRuleCheckerAssignment(source.Identity.AttemptId, source.Identity.CheckId, source.Identity.RequirementKey,
            source.Round.Plan.Requirements.Single(rule => rule.Key == source.Identity.RequirementKey), source.Round.InputsSha256, source.Round.Inputs);
        try { return (StageRuleReports.Parse(source.Answer, assignment.AttemptId, assignment.CheckId, assignment.RequirementKey,
            assignment.InputsSha256, OpenCodeStageRuleChecker.Files(assignment)), null); }
        catch (StageRuleReportException error) { return (null, error.Code); }
    }
    private static StageRuleReportValidationView View(StageRuleReportValidationRecord row, Source source)
    {
        if (row.AttemptId != source.Identity.AttemptId || row.RoundId != source.Round.Id || row.ChatId != source.ChatId ||
            row.CreatedAt is <= 0 or > 253402300799999 || row.ContractVersion != StageRuleReports.ContractVersion ||
            row.InputsSha256 != source.Round.InputsSha256 || row.AnswerSha256 != source.AnswerSha256 || row.SourceAnswerSha256 != source.SourceAnswerSha256 ||
            row.ReceiptSha256 != ReceiptHash(row)) throw new InvalidDataException("Повреждён или подменён receipt валидации; ремонт запрещён.");
        var parsed = Parse(source); var json = parsed.Report is null ? null : RuleReviewJson.Write(parsed.Report);
        if (row.StructuralStatus != (parsed.Report is null ? "Invalid" : "WellFormed") || row.ReportJson != json || row.ErrorCode != parsed.ErrorCode)
            throw new InvalidDataException("Receipt не соответствует сохранённому ответу и закреплённым материалам.");
        return new(row.AttemptId, row.RoundId, DateTimeOffset.FromUnixTimeMilliseconds(row.CreatedAt), row.ContractVersion,
            row.InputsSha256, row.AnswerSha256, row.StructuralStatus, parsed.Report, row.ErrorCode);
    }
    private static string ReceiptHash(StageRuleReportValidationRecord row) => RuleReviewInputs.Hash(RuleReviewJson.Write(new
        { row.AttemptId, row.RoundId, row.ChatId, row.CreatedAt, row.ContractVersion, row.InputsSha256, row.AnswerSha256, row.SourceAnswerSha256,
            row.StructuralStatus, row.ReportJson, row.ErrorCode }));
}
