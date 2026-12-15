using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Domain.RuleReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;
using TodoGraph.Infrastructure.RuleReviews;

namespace TodoGraph.Api.RuleReviews;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record StageRuleFixClaimEvidence([property: JsonRequired] string Path, [property: JsonRequired] int Offset, [property: JsonRequired] int Length);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RecordStageRuleFixClaim([property: JsonRequired] Guid RequestId, [property: JsonRequired] int ExpectedRevision,
    [property: JsonRequired] int ExpectedDecisionRevision, [property: JsonRequired] string ExpectedSourceAnswerSha256,
    [property: JsonRequired] Guid TargetRoundId, [property: JsonRequired] string ExpectedTargetInputsSha256,
    [property: JsonRequired] string Description, [property: JsonRequired] IReadOnlyList<StageRuleFixClaimEvidence> Evidence);
public sealed record StageRuleFixClaimView(Guid Id, Guid RequestId, int Revision, DateTimeOffset CreatedAt, Guid TargetRoundId,
    Guid TargetAttemptId, string TargetInputsSha256, int SourceDecisionRevision, string Description, IReadOnlyList<StageRuleFixClaimEvidence> Evidence);
public sealed record StageRuleFixClaimsView(Guid ProjectId, Guid TaskId, Guid RunId, Guid ExecutionId, Guid SourceRoundId,
    Guid SourceAttemptId, Guid FindingId, string RequirementKey, string SourceInputsSha256, string SourceAnswerSha256,
    int Revision, IReadOnlyList<StageRuleFixClaimView> History);

/// <summary>Append-only operator claims and pinned provenance. Never a recheck, fix acceptance or transition gate.</summary>
public sealed class StageRuleFixClaimService(TodoGraphDbContext db, StageRuleCheckAttempts attempts, StageRuleDispatch dispatch,
    StageRuleReportValidations validations, StageRuleDecisionService decisions)
{
    public const string ContractVersion = "stage-rule-fix-claim-v1";
    public async Task<StageRuleFixClaimView?> RecordAsync(Guid projectId, Guid taskId, Guid runId, Guid executionId,
        Guid sourceRoundId, Guid sourceAttemptId, Guid findingId, RecordStageRuleFixClaim request, CancellationToken token)
    {
        Validate(request); var json = RuleReviewJson.Write(request);
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var source = await SourceAsync(projectId, taskId, runId, executionId, sourceRoundId, sourceAttemptId, findingId, token);
        if (source is null) return null;
        if (request.ExpectedSourceAnswerSha256 != source.Receipt.AnswerSha256) throw new InvalidOperationException("Выбран другой исходный ответ.");
        var existing = await db.StageRuleFixClaims.AsNoTracking().SingleOrDefaultAsync(row => row.RequestId == request.RequestId, token);
        if (existing is not null && (existing.SourceAttemptId != sourceAttemptId || existing.FindingId != findingId || existing.RequestJson != json))
            throw new InvalidOperationException("RequestId уже использован для другого заявления.");
        var history = await HistoryAsync(source, projectId, taskId, runId, executionId, findingId, token);
        if (existing is not null) return history.History.Single(item => item.Id == existing.Id); // Durable replay, no live reads or reactivation.
        if (request.ExpectedRevision != history.Revision || request.ExpectedDecisionRevision != source.Decisions.Revision)
            throw new InvalidOperationException("Редакция заявлений или исходных решений изменилась.");
        var decision = source.Decisions.Subjects.Single(item => item.FindingId == findingId).CurrentDecision;
        if (decision?.Kind != StageRuleHumanDecisionKind.NeedsFix) throw new InvalidOperationException("Для находки нужно явное NeedsFix.");
        var target = await TargetAsync(source, projectId, taskId, runId, executionId, request, decision, token);
        var queued = await dispatch.ReadAsync(projectId, taskId, runId, executionId, target.Id, token);
        if (queued is not { IsCurrent: true }) throw new InvalidOperationException("Нужен текущий явно поставленный пакет свежих материалов.");
        await attempts.DemandFreshAsync(projectId, taskId, target, token);
        if (history.Revision == int.MaxValue) throw new InvalidOperationException("Исчерпана редакция заявлений.");
        var head = await db.StageRuleFixClaimHeads.SingleOrDefaultAsync(row => row.SourceAttemptId == sourceAttemptId && row.FindingId == findingId, token);
        if (head is null) { head = new() { SourceAttemptId = sourceAttemptId, FindingId = findingId }; db.StageRuleFixClaimHeads.Add(head); }
        var decisionRow = await db.StageRuleDecisionEvents.AsNoTracking().SingleAsync(row => row.Id == decision.Id, token);
        var row = new StageRuleFixClaimRecord { Id = Guid.NewGuid(), SourceAttemptId = sourceAttemptId, FindingId = findingId,
            TargetRoundId = target.Id, RequestId = request.RequestId, Revision = history.Revision + 1, CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            ContractVersion = ContractVersion, SourceValidationSha256 = source.ValidationSha256, SourceDecisionEventSha256 = decisionRow.EventSha256,
            RequestJson = json, PreviousClaimSha256 = head.LastClaimSha256 };
        row.ClaimSha256 = ClaimHash(row); head.Revision = row.Revision; head.LastClaimSha256 = row.ClaimSha256;
        db.StageRuleFixClaims.Add(row); await db.SaveChangesAsync(token);
        var saved = await HistoryAsync(source, projectId, taskId, runId, executionId, findingId, token);
        var result = saved.History.SingleOrDefault(item => item.Id == row.Id) ?? throw new InvalidDataException("Заявление не сохранилось.");
        await attempts.DemandFreshAsync(projectId, taskId, target, token);
        await transaction.CommitAsync(token); return result;
    }
    public async Task<StageRuleFixClaimsView?> ReadAsync(Guid projectId, Guid taskId, Guid runId, Guid executionId,
        Guid sourceRoundId, Guid sourceAttemptId, Guid findingId, CancellationToken token)
    {
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(token) : null;
        var source = await SourceAsync(projectId, taskId, runId, executionId, sourceRoundId, sourceAttemptId, findingId, token);
        return source is null ? null : await HistoryAsync(source, projectId, taskId, runId, executionId, findingId, token);
    }
    private sealed record Source(StageRuleAttemptRoundView Round, StageRuleReportValidationView Receipt,
        StageRuleDecisionsView Decisions, string ValidationSha256);
    private async Task<Source?> SourceAsync(Guid project, Guid task, Guid run, Guid execution, Guid roundId, Guid attemptId, Guid finding, CancellationToken token)
    {
        var round = await attempts.ReadAsync(project, task, run, execution, roundId, token);
        if (round is null || round.Attempts.All(item => item.AttemptId != attemptId)) return null;
        var queued = await dispatch.ReadAsync(project, task, run, execution, roundId, token);
        if (queued is null) return null;
        if (queued.Attempts.Single(item => item.AttemptId == attemptId).Phase != "AnswerSaved") throw new InvalidOperationException("Исходный ответ не сохранён.");
        var receipt = await validations.ReadPinnedAsync(round, queued, attemptId, token);
        if (receipt is null) return null;
        if (receipt.Report is not { Outcome: RuleCheckOutcome.Violation } report) throw new InvalidOperationException("Нужен корректный исходный Violation report.");
        if (finding == Guid.Empty || report.Findings.All(item => item.Id != finding)) throw new ArgumentException("Находка не принадлежит исходному отчёту.");
        var disposition = await decisions.ReadPinnedAsync(receipt, token);
        var row = await db.StageRuleReportValidations.AsNoTracking().SingleAsync(item => item.AttemptId == attemptId, token);
        return new(round, receipt, disposition, row.ReceiptSha256);
    }
    private async Task<StageRuleAttemptRoundView> TargetAsync(Source source, Guid project, Guid task, Guid run, Guid execution,
        RecordStageRuleFixClaim request, StageRuleDecisionEventView decision, CancellationToken token)
    {
        var target = await attempts.ReadAsync(project, task, run, execution, request.TargetRoundId, token)
            ?? throw new InvalidOperationException("Связанный пакет не принадлежит тому же исполнению.");
        if (target.Id == source.Round.Id || target.BatchId != source.Round.BatchId || target.Plan.Hash != source.Round.Plan.Hash ||
            target.InputsSha256 != request.ExpectedTargetInputsSha256 || target.CreatedAt < decision.CreatedAt)
            throw new InvalidOperationException("Нужен новый пакет после NeedsFix того же плана и с выбранной редакцией материалов.");
        var identity = target.Attempts.Single(item => item.CheckId == source.Receipt.Report!.CheckId);
        var assignment = new StageRuleCheckerAssignment(identity.AttemptId, identity.CheckId, identity.RequirementKey,
            target.Plan.Requirements.Single(item => item.Key == identity.RequirementKey), target.InputsSha256, target.Inputs);
        var files = OpenCodeStageRuleChecker.Files(assignment).Where(item => item.Path != "rules/assignment.json").ToDictionary(item => item.Path, StringComparer.Ordinal);
        foreach (var item in request.Evidence)
            if (!files.TryGetValue(item.Path, out var file) || (long)item.Offset + item.Length > file.Content.Length)
                throw new ArgumentException("Ссылка не попадает в выбранные закреплённые материалы исправления.");
        return target;
    }
    private async Task<StageRuleFixClaimsView> HistoryAsync(Source source, Guid project, Guid task, Guid run, Guid execution, Guid finding, CancellationToken token)
    {
        var id = source.Receipt.AttemptId;
        var head = await db.StageRuleFixClaimHeads.AsNoTracking().SingleOrDefaultAsync(row => row.SourceAttemptId == id && row.FindingId == finding, token);
        var rows = await db.StageRuleFixClaims.AsNoTracking().Where(row => row.SourceAttemptId == id && row.FindingId == finding).OrderBy(row => row.Revision).ToArrayAsync(token);
        if (head is null && rows.Length != 0 || head is not null && (head.Revision <= 0 || head.Revision != rows.Length))
            throw new InvalidDataException("Неполная история заявлений; автоматический ремонт запрещён.");
        var history = new List<StageRuleFixClaimView>(); var previous = "";
        foreach (var row in rows)
        {
            if (row.Id == Guid.Empty || row.RequestId == Guid.Empty || row.Revision != history.Count + 1 || row.CreatedAt is <= 0 or > 253402300799999 ||
                row.ContractVersion != ContractVersion || row.SourceValidationSha256 != source.ValidationSha256 || row.PreviousClaimSha256 != previous || row.ClaimSha256 != ClaimHash(row))
                throw new InvalidDataException("Повреждено заявление или цепочка истории.");
            RecordStageRuleFixClaim request; StageRuleAttemptRoundView target;
            try
            {
                request = RuleReviewJson.Read<RecordStageRuleFixClaim>(row.RequestJson); Validate(request);
                var decision = source.Decisions.History.Where(item => item.Revision <= request.ExpectedDecisionRevision && item.FindingId == finding).LastOrDefault();
                if (request.ExpectedDecisionRevision > source.Decisions.Revision || decision?.Kind != StageRuleHumanDecisionKind.NeedsFix)
                    throw new ArgumentException("Нет закреплённого исходного NeedsFix.");
                var decisionRow = await db.StageRuleDecisionEvents.AsNoTracking().SingleAsync(item => item.Id == decision.Id, token);
                if (row.SourceDecisionEventSha256 != decisionRow.EventSha256) throw new ArgumentException("Подменено исходное решение.");
                target = await TargetAsync(source, project, task, run, execution, request, decision, token);
                // Saved claims require a real durable dispatch, but no longer require it to be current or its files live.
                if (await dispatch.ReadAsync(project, task, run, execution, target.Id, token) is null) throw new InvalidOperationException("Потеряна исходная постановка связанного пакета.");
            }
            catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException)
            { throw new InvalidDataException("Повреждён источник или запрос сохранённого заявления.", error); }
            if (row.RequestId != request.RequestId || request.ExpectedRevision != row.Revision - 1 || request.TargetRoundId != row.TargetRoundId ||
                request.ExpectedSourceAnswerSha256 != source.Receipt.AnswerSha256 || RuleReviewJson.Write(request) != row.RequestJson)
                throw new InvalidDataException("Заявление не соответствует закреплённому запросу.");
            var targetIdentity = target.Attempts.Single(item => item.CheckId == source.Receipt.Report!.CheckId);
            history.Add(new(row.Id, row.RequestId, row.Revision, DateTimeOffset.FromUnixTimeMilliseconds(row.CreatedAt), target.Id,
                targetIdentity.AttemptId, target.InputsSha256, request.ExpectedDecisionRevision, request.Description, request.Evidence));
            previous = row.ClaimSha256;
        }
        if (head is not null && head.LastClaimSha256 != previous) throw new InvalidDataException("Head заявлений не совпадает с историей.");
        return new(project, task, run, execution, source.Round.Id, id, finding, source.Receipt.Report!.RequirementKey,
            source.Round.InputsSha256, source.Receipt.AnswerSha256, head?.Revision ?? 0, history.AsReadOnly());
    }
    private static void Validate(RecordStageRuleFixClaim request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.RequestId == Guid.Empty || request.ExpectedRevision < 0 || request.ExpectedDecisionRevision <= 0 || request.TargetRoundId == Guid.Empty ||
            !Hash(request.ExpectedSourceAnswerSha256) || !Hash(request.ExpectedTargetInputsSha256) || string.IsNullOrWhiteSpace(request.Description) || request.Description.Length > 16000 ||
            request.Evidence is null || request.Evidence.Count is < 1 or > 100 || request.Evidence.Any(item => item is null || string.IsNullOrEmpty(item.Path) || item.Offset < 0 || item.Length <= 0) ||
            request.Evidence.Distinct().Count() != request.Evidence.Count)
            throw new ArgumentException("Нужны RequestId, редакции, hashes, описание исправления и 1–100 точных неповторяющихся ссылок.");
    }
    private static bool Hash(string? value) => value is { Length: 64 } && value.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');
    private static string ClaimHash(StageRuleFixClaimRecord row) => RuleReviewInputs.Hash(RuleReviewJson.Write(new
        { row.Id, row.SourceAttemptId, row.FindingId, row.TargetRoundId, row.RequestId, row.Revision, row.CreatedAt, row.ContractVersion,
            row.SourceValidationSha256, row.SourceDecisionEventSha256, row.RequestJson, row.PreviousClaimSha256 }));
}
