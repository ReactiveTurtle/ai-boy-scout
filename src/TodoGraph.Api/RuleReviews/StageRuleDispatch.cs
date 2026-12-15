using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;
using TodoGraph.Infrastructure.RuleReviews;

namespace TodoGraph.Api.RuleReviews;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DispatchStageRules([property: JsonRequired] string ExpectedInputsSha256);
public sealed record StageRuleDispatchAttemptView(Guid AttemptId, string RequirementKey, string Phase, Guid? ChatId, string? Error, string? AnswerText);
public sealed record StageRuleDispatchView(Guid RoundId, bool IsCurrent, DateTimeOffset CreatedAt, IReadOnlyList<StageRuleDispatchAttemptView> Attempts);
internal sealed record StageRuleDispatchWork(Guid ProjectId, Guid TaskId, StageRuleAttemptRoundView Round, StageRuleAttemptDispatchRecord Entry);

public sealed class StageRuleDispatch(TodoGraphDbContext db, StageRuleCheckAttempts attempts)
{
    public const string ContractVersion = "stage-rule-dispatch-v1";
    public static string ChatTitle(Guid id) => $"Проверка правила этапа · {id:N}";
    public async Task<StageRuleDispatchView?> QueueAsync(Guid projectId, Guid taskId, Guid runId, Guid executionId, Guid roundId,
        string expectedInputsSha256, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(expectedInputsSha256)) throw new ArgumentException("Нужен hash закреплённых входов.");
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var round = await attempts.ReadAsync(projectId, taskId, runId, executionId, roundId, token);
        if (round is null) return null;
        if (expectedInputsSha256 != round.InputsSha256) throw new InvalidOperationException("Запрос относится к другим входам.");
        var existing = await db.StageRuleDispatchRounds.AsNoTracking().SingleOrDefaultAsync(row => row.RoundId == roundId, token);
        if (existing is not null) return await ViewAsync(existing, round, token);
        await attempts.DemandFreshAsync(projectId, taskId, round, token);
        await db.StageRuleDispatchRounds.Where(row => row.BatchId == round.BatchId && row.IsCurrent).ExecuteUpdateAsync(update => update.SetProperty(row => row.IsCurrent, false), token);
        var manifest = new StageRuleDispatchRoundRecord { RoundId = round.Id, BatchId = round.BatchId, IsCurrent = true,
            CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), InputsSha256 = round.InputsSha256, ContractVersion = ContractVersion };
        manifest.AssignmentsSha256 = ManifestHash(manifest, round.Attempts.Select(item => item.AttemptId));
        db.StageRuleDispatchRounds.Add(manifest);
        db.StageRuleAttemptDispatches.AddRange(round.Attempts.Select(item => new StageRuleAttemptDispatchRecord { AttemptId = item.AttemptId, RoundId = round.Id }));
        await db.SaveChangesAsync(token);
        var persisted = await db.StageRuleDispatchRounds.AsNoTracking().SingleOrDefaultAsync(row => row.RoundId == roundId, token)
            ?? throw new InvalidDataException("Постановка не сохранилась.");
        var view = await ViewAsync(persisted, round, token);
        await attempts.DemandFreshAsync(projectId, taskId, round, token);
        await transaction.CommitAsync(token); return view;
    }
    public async Task<StageRuleDispatchView?> ReadAsync(Guid projectId, Guid taskId, Guid runId, Guid executionId, Guid roundId, CancellationToken token)
    {
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(token) : null;
        var round = await attempts.ReadAsync(projectId, taskId, runId, executionId, roundId, token);
        if (round is null) return null;
        var manifest = await db.StageRuleDispatchRounds.AsNoTracking().SingleOrDefaultAsync(row => row.RoundId == roundId, token);
        return manifest is null ? null : await ViewAsync(manifest, round, token);
    }
    internal async Task<StageRuleDispatchWork?> LoadWorkAsync(Guid id, CancellationToken token)
    {
        var entry = await db.StageRuleAttemptDispatches.AsNoTracking().SingleOrDefaultAsync(row => row.AttemptId == id, token);
        if (entry is null) return null;
        var identity = await (from round in db.StageRuleAttemptRounds.AsNoTracking() join batch in db.StageRuleCheckBatches.AsNoTracking() on round.BatchId equals batch.Id
            join run in db.ProcessRuns.AsNoTracking() on batch.RunId equals run.Id where round.Id == entry.RoundId
            select new { batch.RunId, batch.ExecutionId, ProjectTaskId = run.WorkspaceId ?? run.ProjectTaskId!.Value }).SingleAsync(token);
        var projectId = await TodoGraph.Infrastructure.Persistence.WorkContextQueries.ProjectIdAsync(db, identity.ProjectTaskId, token);
        var input = await attempts.ReadAsync(projectId, identity.ProjectTaskId, identity.RunId, identity.ExecutionId, entry.RoundId, token)
            ?? throw new InvalidDataException("Входы dispatcher отсутствуют.");
        var manifest = await db.StageRuleDispatchRounds.AsNoTracking().SingleAsync(row => row.RoundId == entry.RoundId, token);
        await ViewAsync(manifest, input, token);
        if (!manifest.IsCurrent) throw new UnauthorizedAccessException("Пакет проверок заменён.");
        return new(projectId, identity.ProjectTaskId, input, entry);
    }
    private async Task<StageRuleDispatchView> ViewAsync(StageRuleDispatchRoundRecord manifest, StageRuleAttemptRoundView round, CancellationToken token)
    {
        var rows = await db.StageRuleAttemptDispatches.AsNoTracking().Where(row => row.RoundId == round.Id).ToArrayAsync(token);
        if (manifest.RoundId != round.Id || manifest.BatchId != round.BatchId || manifest.ContractVersion != ContractVersion || manifest.InputsSha256 != round.InputsSha256 ||
            manifest.CreatedAt is <= 0 or > 253402300799999 || rows.Length != round.Attempts.Count ||
            !rows.Select(row => row.AttemptId).ToHashSet().SetEquals(round.Attempts.Select(item => item.AttemptId)) ||
            manifest.AssignmentsSha256 != ManifestHash(manifest, rows.Select(row => row.AttemptId)))
            throw new InvalidDataException("Сохранённая постановка неполна или повреждена; ремонт запрещён.");
        foreach (var row in rows)
        {
            if (row.Epoch < 0 || row.Phase is not ("Queued" or "CreatingChat" or "Ready" or "Sending" or "AnswerSaved" or "Blocked" or "NeedsReconciliation") ||
                row.ChatId == Guid.Empty || row.Phase is "Ready" or "Sending" or "AnswerSaved" && row.ChatId is null ||
                row.Phase == "AnswerSaved" && (row.AnswerText is null || row.AnswerText.Length > 100000 || row.AnswerSha256 != AnswerHash(row, round.InputsSha256, row.AnswerText)) ||
                row.Phase != "AnswerSaved" && (row.AnswerText is not null || row.AnswerSha256 is not null))
                throw new InvalidDataException("Повреждено состояние checker; автоматическая отправка запрещена.");
        }
        return new(round.Id, manifest.IsCurrent, DateTimeOffset.FromUnixTimeMilliseconds(manifest.CreatedAt), round.Attempts.Select(item =>
        {
            var row = rows.Single(row => row.AttemptId == item.AttemptId);
            return new StageRuleDispatchAttemptView(row.AttemptId, item.RequirementKey, row.Phase, row.ChatId, row.Error, row.AnswerText);
        }).ToArray());
    }
    private static string ManifestHash(StageRuleDispatchRoundRecord row, IEnumerable<Guid> ids) => RuleReviewInputs.Hash(RuleReviewJson.Write(new
        { row.RoundId, row.BatchId, row.CreatedAt, row.ContractVersion, row.InputsSha256, attempts = ids.Order().ToArray() }));
    internal static string AnswerHash(StageRuleAttemptDispatchRecord row, string inputHash, string answer) =>
        RuleReviewInputs.Hash(RuleReviewJson.Write(new { row.AttemptId, row.RoundId, row.ChatId, inputHash, answer }));
}
