using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Domain.RuleReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;
using TodoGraph.Infrastructure.RuleReviews;

namespace TodoGraph.Api.RuleReviews;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PrepareStageRuleFindingRecheck([property: JsonRequired] Guid RequestId, [property: JsonRequired] int ExpectedClaimRevision,
    [property: JsonRequired] string ExpectedInputsSha256);
public sealed record StageRuleFindingRecheckJobView(Guid RecheckId, Guid ClaimId, Guid RequestId, DateTimeOffset CreatedAt,
    string ContractVersion, string InputContractVersion, string ReportContractVersion, string InputsSha256);
public sealed record StageRuleFindingRecheckInputState(Guid ClaimId, int ClaimRevision, string InputsSha256);

/// <summary>Explicit immutable prepared identity only. No queue, chat, model, result, closure or permission to advance.</summary>
public sealed class StageRuleFindingRecheckJobs(TodoGraphDbContext db, StageRuleFindingRecheckMaterials materials)
{
    public const string ContractVersion = "stage-rule-finding-recheck-job-v1";
    public async Task<StageRuleFindingRecheckInputState?> ReadInputStateAsync(Guid projectId, Guid taskId, Guid runId, Guid executionId,
        Guid sourceRoundId, Guid sourceAttemptId, Guid findingId, Guid claimId, CancellationToken token)
    {
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(token) : null;
        var input = await materials.ReadAsync(projectId, taskId, runId, executionId, sourceRoundId, sourceAttemptId, findingId, claimId, token);
        if (input is null) return null;
        var existing = await db.StageRuleFindingRechecks.AsNoTracking().SingleOrDefaultAsync(row => row.ClaimId == claimId, token);
        if (existing is not null) View(existing, input);
        return new(claimId, input.Claim.Revision, input.InputsSha256); // Selection only, not current/fresh permission.
    }
    public async Task<StageRuleFindingRecheckJobView?> PrepareAsync(Guid projectId, Guid taskId, Guid runId, Guid executionId,
        Guid sourceRoundId, Guid sourceAttemptId, Guid findingId, Guid claimId, PrepareStageRuleFindingRecheck request, CancellationToken token)
    {
        Validate(request); var json = RuleReviewJson.Write(request);
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var input = await materials.ReadAsync(projectId, taskId, runId, executionId, sourceRoundId, sourceAttemptId, findingId, claimId, token);
        if (input is null) return null;
        var existing = await db.StageRuleFindingRechecks.AsNoTracking().SingleOrDefaultAsync(row => row.RequestId == request.RequestId, token);
        if (existing is not null)
        {
            if (existing.ClaimId != claimId || existing.RequestJson != json) throw new InvalidOperationException("RequestId уже использован для другого задания.");
            return View(existing, input); // No current/live checks and no reactivation on exact replay.
        }
        var prepared = await db.StageRuleFindingRechecks.AsNoTracking().SingleOrDefaultAsync(row => row.ClaimId == claimId, token);
        if (prepared is not null) { View(prepared, input); throw new InvalidOperationException("Для заявления уже подготовлено задание; новый RecheckId не создан."); }
        if (request.ExpectedClaimRevision != input.Claim.Revision || request.ExpectedInputsSha256 != input.InputsSha256)
            throw new InvalidOperationException("Выбрана другая редакция заявления или материалов.");
        await materials.DemandCurrentAsync(input, token);
        var row = new StageRuleFindingRecheckJobRecord { Id = Guid.NewGuid(), ClaimId = claimId, RequestId = request.RequestId,
            CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), ContractVersion = ContractVersion,
            InputContractVersion = StageRuleFindingRecheckInputs.ContractVersion, ReportContractVersion = StageRuleFindingRecheckReports.ContractVersion,
            InputsSha256 = input.InputsSha256, RequestJson = json };
        row.JobSha256 = JobHash(row); db.StageRuleFindingRechecks.Add(row); await db.SaveChangesAsync(token);
        var saved = await LoadAsync(projectId, taskId, runId, executionId, sourceRoundId, sourceAttemptId, findingId, claimId, token)
            ?? throw new InvalidDataException("Подготовленное задание не сохранилось.");
        if (saved.View.RecheckId != row.Id) throw new InvalidDataException("Сохранилось другое задание.");
        await materials.DemandCurrentAsync(saved.Inputs, token);
        await transaction.CommitAsync(token); return saved.View;
    }
    public async Task<StageRuleFindingRecheckJobView?> ReadAsync(Guid projectId, Guid taskId, Guid runId, Guid executionId,
        Guid sourceRoundId, Guid sourceAttemptId, Guid findingId, Guid claimId, CancellationToken token) =>
        (await LoadAsync(projectId, taskId, runId, executionId, sourceRoundId, sourceAttemptId, findingId, claimId, token))?.View;
    public async Task<StageRuleFindingRecheckAssignment?> ReadAssignmentAsync(Guid projectId, Guid taskId, Guid runId, Guid executionId,
        Guid sourceRoundId, Guid sourceAttemptId, Guid findingId, Guid claimId, CancellationToken token) =>
        await LoadAsync(projectId, taskId, runId, executionId, sourceRoundId, sourceAttemptId, findingId, claimId, token) is { } pinned
            ? new(pinned.View.RecheckId, pinned.Inputs) : null;
    private sealed record Pinned(StageRuleFindingRecheckJobView View, StageRuleFindingRecheckInputs Inputs);
    private async Task<Pinned?> LoadAsync(Guid projectId, Guid taskId, Guid runId, Guid executionId,
        Guid sourceRoundId, Guid sourceAttemptId, Guid findingId, Guid claimId, CancellationToken token)
    {
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(token) : null;
        var input = await materials.ReadAsync(projectId, taskId, runId, executionId, sourceRoundId, sourceAttemptId, findingId, claimId, token);
        if (input is null) return null;
        var row = await db.StageRuleFindingRechecks.AsNoTracking().SingleOrDefaultAsync(item => item.ClaimId == claimId, token);
        return row is null ? null : new(View(row, input), input);
    }
    private static StageRuleFindingRecheckJobView View(StageRuleFindingRecheckJobRecord row, StageRuleFindingRecheckInputs input)
    {
        input.DemandIntegrity();
        if (row.Id == Guid.Empty || row.ClaimId != input.Claim.Id || row.RequestId == Guid.Empty || row.CreatedAt is <= 0 or > 253402300799999 ||
            row.ContractVersion != ContractVersion || row.InputContractVersion != StageRuleFindingRecheckInputs.ContractVersion ||
            row.ReportContractVersion != StageRuleFindingRecheckReports.ContractVersion || row.InputsSha256 != input.InputsSha256 || row.JobSha256 != JobHash(row))
            throw new InvalidDataException("Повреждено или подменено подготовленное задание перепроверки; ремонт запрещён.");
        PrepareStageRuleFindingRecheck request;
        try { request = RuleReviewJson.Read<PrepareStageRuleFindingRecheck>(row.RequestJson); Validate(request); }
        catch (Exception error) when (error is JsonException or ArgumentException)
        { throw new InvalidDataException("Повреждён запрос подготовленного задания.", error); }
        if (request.RequestId != row.RequestId || request.ExpectedClaimRevision != input.Claim.Revision ||
            request.ExpectedInputsSha256 != input.InputsSha256 || RuleReviewJson.Write(request) != row.RequestJson)
            throw new InvalidDataException("Задание не соответствует своему закреплённому запросу.");
        return new(row.Id, row.ClaimId, row.RequestId, DateTimeOffset.FromUnixTimeMilliseconds(row.CreatedAt), row.ContractVersion,
            row.InputContractVersion, row.ReportContractVersion, row.InputsSha256);
    }
    private static void Validate(PrepareStageRuleFindingRecheck request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.RequestId == Guid.Empty || request.ExpectedClaimRevision <= 0 || request.ExpectedInputsSha256 is not { Length: 64 } hash ||
            !hash.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f')) throw new ArgumentException("Нужны RequestId, положительная редакция заявления и точный SHA256 контекста.");
    }
    private static string JobHash(StageRuleFindingRecheckJobRecord row) => RuleReviewInputs.Hash(RuleReviewJson.Write(new
        { row.Id, row.ClaimId, row.RequestId, row.CreatedAt, row.ContractVersion, row.InputContractVersion, row.ReportContractVersion, row.InputsSha256, row.RequestJson }));
}
