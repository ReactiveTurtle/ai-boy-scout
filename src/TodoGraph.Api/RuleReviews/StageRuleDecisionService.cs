using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Domain.RuleReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;
using TodoGraph.Infrastructure.RuleReviews;

namespace TodoGraph.Api.RuleReviews;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DecideStageRuleReport([property: JsonRequired] Guid RequestId, [property: JsonRequired] int ExpectedRevision,
    [property: JsonRequired] string ExpectedAnswerSha256, [property: JsonRequired] Guid? FindingId,
    [property: JsonRequired] string Kind, [property: JsonRequired] string Reason);
public sealed record StageRuleDecisionEventView(Guid Id, Guid AttemptId, Guid RequestId, int Revision, Guid? FindingId,
    StageRuleHumanDecisionKind Kind, string Reason, DateTimeOffset CreatedAt);
public sealed record StageRuleDecisionSubjectView(Guid? FindingId, StageRuleDecisionEventView? CurrentDecision);
public sealed record StageRuleDecisionsView(Guid AttemptId, Guid RoundId, string AnswerSha256, string InputsSha256, int Revision,
    IReadOnlyList<StageRuleDecisionSubjectView> Subjects, IReadOnlyList<StageRuleDecisionEventView> History);

/// <summary>Trusted operator actions, not proof of human identity, model output, fixes or transition permission.</summary>
public sealed class StageRuleDecisionService(TodoGraphDbContext db, StageRuleReportValidations validations, StageRuleCheckAttempts attempts)
{
    public async Task<StageRuleDecisionEventView?> DecideAsync(Guid projectId, Guid taskId, Guid runId, Guid executionId,
        Guid roundId, Guid attemptId, DecideStageRuleReport request, CancellationToken token)
    {
        var kind = Validate(request); var requestJson = RuleReviewJson.Write(request);
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var source = await SourceAsync(projectId, taskId, runId, executionId, roundId, attemptId, token);
        if (source is null) return null;
        if (request.ExpectedAnswerSha256 != source.View.AnswerSha256) throw new InvalidOperationException("Решение относится к другому ответу.");
        var existing = await db.StageRuleDecisionEvents.AsNoTracking().SingleOrDefaultAsync(row => row.RequestId == request.RequestId, token);
        if (existing is not null && (existing.AttemptId != attemptId || existing.RequestJson != requestJson))
            throw new InvalidOperationException("RequestId уже использован для другого решения.");
        var current = await ReadHistoryAsync(source, token);
        if (existing is not null) return current.History.Single(item => item.Id == existing.Id); // No reactivation or moving an old decision to the head.
        if (current.Revision != request.ExpectedRevision) throw new InvalidOperationException("Решения изменились; обновите текущую редакцию.");
        if (source.View.StructuralStatus != "WellFormed" || source.View.Report is not { } report)
            throw new InvalidOperationException("Невалидный отчёт нельзя принять решением оператора.");
        StageRuleHumanDecisions.Demand(report, request.FindingId, kind, request.Reason);
        if (!await db.StageRuleDispatchRounds.AnyAsync(row => row.RoundId == roundId && row.IsCurrent, token))
            throw new InvalidOperationException("Пакет проверок заменён.");
        var round = await attempts.ReadAsync(projectId, taskId, runId, executionId, roundId, token) ?? throw new InvalidDataException("Отсутствует пакет попыток.");
        await attempts.DemandFreshAsync(projectId, taskId, round, token);
        if (current.Revision == int.MaxValue) throw new InvalidOperationException("Исчерпана редакция журнала решений.");
        var head = await db.StageRuleDecisionHeads.SingleOrDefaultAsync(row => row.AttemptId == attemptId, token);
        if (head is null) { head = new() { AttemptId = attemptId }; db.StageRuleDecisionHeads.Add(head); }
        var row = new StageRuleDecisionEventRecord { Id = Guid.NewGuid(), AttemptId = attemptId, RequestId = request.RequestId,
            Revision = current.Revision + 1, FindingId = request.FindingId, Kind = request.Kind, Reason = request.Reason,
            CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), ValidationSha256 = source.ReceiptSha256, RequestJson = requestJson,
            PreviousEventSha256 = head.LastEventSha256 };
        row.EventSha256 = EventHash(row); head.Revision = row.Revision; head.LastEventSha256 = row.EventSha256;
        db.StageRuleDecisionEvents.Add(row); await db.SaveChangesAsync(token);
        var saved = await ReadHistoryAsync(source, token); var result = saved.History.SingleOrDefault(item => item.Id == row.Id)
            ?? throw new InvalidDataException("Событие решения не сохранилось.");
        await attempts.DemandFreshAsync(projectId, taskId, round, token);
        await transaction.CommitAsync(token); return result;
    }
    public async Task<StageRuleDecisionsView?> ReadAsync(Guid projectId, Guid taskId, Guid runId, Guid executionId,
        Guid roundId, Guid attemptId, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var source = await SourceAsync(projectId, taskId, runId, executionId, roundId, attemptId, token);
        return source is null ? null : await ReadHistoryAsync(source, token);
    }
    internal async Task<StageRuleDecisionsView> ReadPinnedAsync(StageRuleReportValidationView receipt, CancellationToken token)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("Pinned read requires a caller-owned transaction.");
        var row = await db.StageRuleReportValidations.AsNoTracking().SingleAsync(item => item.AttemptId == receipt.AttemptId, token);
        return await ReadHistoryAsync(new(receipt, row.ReceiptSha256), token);
    }
    private sealed record Source(StageRuleReportValidationView View, string ReceiptSha256);
    private async Task<Source?> SourceAsync(Guid projectId, Guid taskId, Guid runId, Guid executionId, Guid roundId, Guid attemptId, CancellationToken token)
    {
        var receipt = await validations.ReadAsync(projectId, taskId, runId, executionId, roundId, attemptId, token);
        if (receipt is null) return null;
        var row = await db.StageRuleReportValidations.AsNoTracking().SingleAsync(row => row.AttemptId == attemptId, token);
        return new(receipt, row.ReceiptSha256);
    }
    private async Task<StageRuleDecisionsView> ReadHistoryAsync(Source source, CancellationToken token)
    {
        var id = source.View.AttemptId; var head = await db.StageRuleDecisionHeads.AsNoTracking().SingleOrDefaultAsync(row => row.AttemptId == id, token);
        var rows = await db.StageRuleDecisionEvents.AsNoTracking().Where(row => row.AttemptId == id).OrderBy(row => row.Revision).ToArrayAsync(token);
        if (head is null && rows.Length != 0 || head is not null && (head.Revision <= 0 || head.Revision != rows.Length))
            throw new InvalidDataException("Повреждена полнота истории решений; автоматический ремонт запрещён.");
        var history = new List<StageRuleDecisionEventView>(); var previous = "";
        foreach (var row in rows)
        {
            if (row.Id == Guid.Empty || row.RequestId == Guid.Empty || row.Revision != history.Count + 1 || row.CreatedAt is <= 0 or > 253402300799999 ||
                row.ValidationSha256 != source.ReceiptSha256 || row.PreviousEventSha256 != previous || row.EventSha256 != EventHash(row))
                throw new InvalidDataException("Повреждено событие или цепочка решений.");
            DecideStageRuleReport request; StageRuleHumanDecisionKind kind;
            try
            {
                request = RuleReviewJson.Read<DecideStageRuleReport>(row.RequestJson); kind = Validate(request);
                if (source.View.StructuralStatus != "WellFormed" || source.View.Report is null) throw new ArgumentException("Нет структурно корректного источника решения.");
                StageRuleHumanDecisions.Demand(source.View.Report, row.FindingId, kind, row.Reason);
            }
            catch (Exception error) when (error is JsonException or ArgumentException)
            { throw new InvalidDataException("Повреждено содержимое сохранённого решения.", error); }
            if (request.RequestId != row.RequestId || request.ExpectedRevision != row.Revision - 1 || request.ExpectedAnswerSha256 != source.View.AnswerSha256 ||
                request.FindingId != row.FindingId || request.Kind != row.Kind || request.Reason != row.Reason || RuleReviewJson.Write(request) != row.RequestJson)
                throw new InvalidDataException("Событие не соответствует своему закреплённому запросу.");
            history.Add(new(row.Id, row.AttemptId, row.RequestId, row.Revision, row.FindingId, kind, row.Reason, DateTimeOffset.FromUnixTimeMilliseconds(row.CreatedAt)));
            previous = row.EventSha256;
        }
        if (head is not null && head.LastEventSha256 != previous) throw new InvalidDataException("Head не совпадает с историей решений.");
        StageRuleDecisionSubjectView Subject(Guid? findingId) => new(findingId, history.LastOrDefault(item => item.FindingId == findingId));
        var subjects = source.View.Report?.Outcome switch
        {
            RuleCheckOutcome.NotApplicable => new[] { Subject(null) },
            RuleCheckOutcome.Violation => source.View.Report.Findings.Select(item => Subject(item.Id)).ToArray(),
            _ => [],
        };
        return new(id, source.View.RoundId, source.View.AnswerSha256, source.View.InputsSha256, head?.Revision ?? 0, subjects, history.AsReadOnly());
    }
    private static StageRuleHumanDecisionKind Validate(DecideStageRuleReport request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.RequestId == Guid.Empty || request.ExpectedRevision < 0 || string.IsNullOrWhiteSpace(request.ExpectedAnswerSha256) ||
            string.IsNullOrWhiteSpace(request.Reason) || request.Reason.Length > 16000 || request.FindingId == Guid.Empty)
            throw new ArgumentException("Нужны RequestId, редакция, hash ответа, точный subject и непустое основание.");
        return StageRuleHumanDecisions.Kind(request.Kind);
    }
    private static string EventHash(StageRuleDecisionEventRecord row) => RuleReviewInputs.Hash(RuleReviewJson.Write(new
        { row.Id, row.AttemptId, row.RequestId, row.Revision, row.FindingId, row.Kind, row.Reason, row.CreatedAt, row.ValidationSha256, row.RequestJson, row.PreviousEventSha256 }));
}
