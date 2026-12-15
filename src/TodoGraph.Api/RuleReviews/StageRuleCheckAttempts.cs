using Microsoft.EntityFrameworkCore;
using TodoGraph.Domain.RuleReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;
using TodoGraph.Infrastructure.RuleReviews;

namespace TodoGraph.Api.RuleReviews;

/// <summary>Prepared immutable attempts only. No claim, native dispatch, results or transition permission.</summary>
public sealed class StageRuleCheckAttempts(TodoGraphDbContext db, StageRuleCheckService checks, StageRuleCheckMaterials materials)
{
    public const string ContractVersion = "stage-rule-check-input-v1";
    public const int MaxInputCharacters = 16 * 1024 * 1024;

    public async Task<StageRuleCheckInputState?> StateAsync(Guid projectId, Guid taskId, Guid runId, Guid executionId, CancellationToken token)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        if (await checks.ReadAsync(projectId, taskId, runId, executionId, token) is null) return null;
        return await materials.ReadAsync(projectId, taskId, runId, executionId, token);
    }

    public async Task<StageRuleAttemptRoundView?> CreateAsync(Guid projectId, Guid taskId, Guid runId, Guid executionId,
        CreateStageRuleAttempts request, CancellationToken token)
    {
        request = Validate(request);
        var requestJson = RuleReviewJson.Write(request);
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var batch = await checks.ReadAsync(projectId, taskId, runId, executionId, token);
        if (batch is null) return null;
        if (request.ExpectedPlanHash != batch.Plan.Hash) throw new InvalidOperationException("Ожидаемый план не совпадает с заданием.");
        var existing = await db.StageRuleAttemptRounds.AsNoTracking().SingleOrDefaultAsync(row => row.RequestId == request.RequestId, token);
        if (existing is not null)
        {
            if (existing.BatchId != batch.Id || existing.RequestJson != requestJson)
                throw new InvalidOperationException("RequestId уже закреплён за другим запросом попыток.");
            return await ViewAsync(existing, batch, projectId, taskId, token); // No live reads or reactivation on replay.
        }
        var state = await materials.ReadAsync(projectId, taskId, runId, executionId, token);
        if (state is null) return null;
        if (!state.CanCreate) throw new InvalidOperationException("Новые попытки допустимы только для текущего активного исполнения неархивной задачи.");
        if (state.StateHash != request.ExpectedStateHash) throw new InvalidOperationException("Материалы этапа изменились. Повторите выбор входов.");
        var files = await ReadFilesAsync(state.WorkingDirectory, request.Files, token);
        var inputs = new StageRuleAttemptInputs(ContractVersion, batch.Plan.Hash, state.StateHash, state.WorkingDirectory,
            request.Model, request.Variant, state.Materials, files);
        var inputsJson = RuleReviewJson.Write(inputs);
        if (inputsJson.Length > MaxInputCharacters) throw new InvalidOperationException("Снимок превышает 16 млн символов; данные не обрезаны.");
        var round = new StageRuleAttemptRoundRecord { Id = Guid.NewGuid(), BatchId = batch.Id, RequestId = request.RequestId,
            CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), RequestJson = requestJson, InputsJson = inputsJson, InputsSha256 = RuleReviewInputs.Hash(inputsJson) };
        var attempts = batch.Checks.Select(item => new StageRuleCheckAttemptRecord { Id = Guid.NewGuid(), RoundId = round.Id, CheckId = item.CheckId }).ToArray();
        round.RoundSha256 = RoundHash(round, attempts);
        db.StageRuleAttemptRounds.Add(round); db.StageRuleCheckAttempts.AddRange(attempts);
        await db.SaveChangesAsync(token);
        var persisted = await db.StageRuleAttemptRounds.AsNoTracking().SingleOrDefaultAsync(row => row.Id == round.Id, token)
            ?? throw new InvalidDataException("Запись пакета не сохранилась; операция отменена.");
        var view = await ViewAsync(persisted, batch, projectId, taskId, token);
        // SQLite holds the DB write transaction; files are external and must be re-read after actual persistence too.
        await ReadFilesAsync(state.WorkingDirectory, request.Files, token);
        await transaction.CommitAsync(token);
        return view;
    }

    public async Task<StageRuleAttemptRoundView?> ReadAsync(Guid projectId, Guid taskId, Guid runId, Guid executionId, Guid roundId, CancellationToken token)
    {
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(token) : null;
        var batch = await checks.ReadAsync(projectId, taskId, runId, executionId, token);
        if (batch is null) return null;
        var round = await db.StageRuleAttemptRounds.AsNoTracking().SingleOrDefaultAsync(row => row.Id == roundId && row.BatchId == batch.Id, token);
        return round is null ? null : await ViewAsync(round, batch, projectId, taskId, token);
    }

    internal async Task DemandFreshAsync(Guid projectId, Guid taskId, StageRuleAttemptRoundView round, CancellationToken token)
    {
        var state = await materials.ReadAsync(projectId, taskId, round.Plan.RunId, round.Plan.ExecutionId, token);
        if (state is null || !state.CanCreate || state.StateHash != round.Inputs.StateHash ||
            await db.TaskSupplements.AnyAsync(row => row.TaskId == taskId && row.BlocksExecution, token))
            throw new InvalidOperationException("Попытка остановлена, заменена или её DB-входы устарели.");
        await ReadFilesAsync(round.Inputs.WorkingDirectory, round.Inputs.Files.Select(file => new StageRuleSelectedFile(file.Path, file.Sha256)).ToArray(), token);
    }

    private async Task<StageRuleAttemptRoundView> ViewAsync(StageRuleAttemptRoundRecord round, StageRuleCheckBatchView batch,
        Guid projectId, Guid taskId, CancellationToken token)
    {
        if (round.Id == Guid.Empty || round.RequestId == Guid.Empty || round.BatchId != batch.Id || round.CreatedAt is <= 0 or > 253402300799999 ||
            round.InputsJson.Length > MaxInputCharacters || RuleReviewInputs.Hash(round.InputsJson) != round.InputsSha256)
            throw new InvalidDataException("Повреждён сохранённый пакет попыток; пересоздание запрещено.");
        var rows = await db.StageRuleCheckAttempts.AsNoTracking().Where(row => row.RoundId == round.Id).ToArrayAsync(token);
        if (rows.Length != batch.Checks.Count || rows.Any(row => row.Id == Guid.Empty) ||
            !rows.Select(row => row.CheckId).ToHashSet().SetEquals(batch.Checks.Select(item => item.CheckId)) ||
            rows.Select(row => row.CheckId).Distinct().Count() != rows.Length || round.RoundSha256 != RoundHash(round, rows))
            throw new InvalidDataException("Набор попыток неполон или подменён; автоматический ремонт запрещён.");
        StageRuleAttemptInputs inputs; CreateStageRuleAttempts request;
        try { inputs = RuleReviewJson.Read<StageRuleAttemptInputs>(round.InputsJson); request = Validate(RuleReviewJson.Read<CreateStageRuleAttempts>(round.RequestJson)); }
        catch (Exception error) when (error is ArgumentException or System.Text.Json.JsonException)
        { throw new InvalidDataException("Повреждён формат сохранённых входов.", error); }
        if (inputs.ContractVersion != ContractVersion || inputs.PlanHash != batch.Plan.Hash || request.ExpectedPlanHash != batch.Plan.Hash ||
            request.RequestId != round.RequestId || request.ExpectedStateHash != inputs.StateHash || inputs.Model != request.Model || inputs.Variant != request.Variant ||
            inputs.Materials.ValueKind != System.Text.Json.JsonValueKind.Object || RuleReviewInputs.Hash(RuleReviewJson.Write(inputs.Materials)) != inputs.StateHash ||
            inputs.Files is null || inputs.Files.Length != request.Files.Length)
            throw new InvalidDataException("Сохранённый пакет не совпадает с identity/профилем запроса.");
        var data = inputs.Materials;
        if (!Matches("projectId", projectId) || !Matches("taskId", taskId) || !Matches("runId", batch.Plan.RunId) || !Matches("executionId", batch.Plan.ExecutionId) ||
            !data.TryGetProperty("workingDirectory", out var directory) || directory.GetString() != inputs.WorkingDirectory)
            throw new InvalidDataException("Материалы относятся к другому исполнению или каталогу.");
        bool Matches(string key, Guid id) => data.TryGetProperty(key, out var value) && value.TryGetGuid(out var saved) && saved == id;
        for (var i = 0; i < inputs.Files.Length; i++)
            if (inputs.Files[i] is not { Content: not null } file || file.Path != request.Files[i].Path || file.Sha256 != request.Files[i].Sha256 || RuleReviewInputs.Hash(file.Content) != file.Sha256)
                throw new InvalidDataException("Повреждена закреплённая редакция файла.");
        return new(round.Id, round.RequestId, round.BatchId, DateTimeOffset.FromUnixTimeMilliseconds(round.CreatedAt), round.InputsSha256, batch.Plan, inputs,
            batch.Checks.Select(item => new StageRuleAttemptIdentity(rows.Single(row => row.CheckId == item.CheckId).Id, item.CheckId, item.RequirementKey)).ToArray());
    }

    private static CreateStageRuleAttempts Validate(CreateStageRuleAttempts request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.RequestId == Guid.Empty || !Hash(request.ExpectedPlanHash) || !Hash(request.ExpectedStateHash) ||
            string.IsNullOrWhiteSpace(request.Model) || request.Model.Length > 300 || request.Model != request.Model.Trim() || request.Model.Any(char.IsControl) ||
            request.Variant is { } variant && (string.IsNullOrWhiteSpace(variant) || variant.Length > 100 || variant != variant.Trim() || variant.Any(char.IsControl)))
            throw new ArgumentException("Нужны RequestId, ожидаемые hash и явный корректный профиль модели.");
        if (request.Files is null || request.Files.Length > 50 || request.Files.Any(file => file is null || !Hash(file.Sha256)) ||
            request.Files.Select(file => file.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != request.Files.Length)
            throw new ArgumentException("Выберите 0–50 уникальных файлов с ожидаемым SHA256; [] означает отсутствие файлов.");
        foreach (var file in request.Files)
        {
            if (RuleReviewInputs.Relative(file.Path) == ".") throw new ArgumentException("Разрешён выбор отдельных файлов, не всего каталога.");
            if (file.Path.Split('/').Any(part => part != part.TrimEnd(' ', '.') || part.Any(char.IsControl)))
                throw new ArgumentException("Путь содержит неоднозначные файловые сегменты.");
        }
        return request with { Files = request.Files.OrderBy(file => file.Path, StringComparer.Ordinal).ToArray() };
    }
    private static bool Hash(string? value) => value is { Length: 64 } && value.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static async Task<RuleSource[]> ReadFilesAsync(string directory, StageRuleSelectedFile[] selected, CancellationToken token)
    {
        if (selected.Length == 0) return [];
        // SourcesAsync validates each child segment; the allowed root and its ancestors must not redirect either.
        for (DirectoryInfo? root = new(directory); root is not null; root = root.Parent)
            if ((root.Attributes & FileAttributes.ReparsePoint) != 0) throw new InvalidOperationException("Корень входов содержит reparse point.");
        var sources = await RuleReviewInputs.SourcesAsync(directory, selected.Select(file => file.Path).ToArray(), token);
        if (sources.Where((file, i) => file.Sha256 != selected[i].Sha256).Any())
            throw new InvalidOperationException("Выбранный файл изменился; снимок не сохранён.");
        return sources;
    }
    private static string RoundHash(StageRuleAttemptRoundRecord round, IReadOnlyList<StageRuleCheckAttemptRecord> attempts) =>
        RuleReviewInputs.Hash(RuleReviewJson.Write(new { round.Id, round.BatchId, round.RequestId, round.CreatedAt, round.RequestJson, round.InputsSha256,
            attempts = attempts.OrderBy(row => row.CheckId).Select(row => new { row.Id, row.CheckId }).ToArray() }));
}
