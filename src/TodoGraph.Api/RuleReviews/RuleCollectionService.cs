using Microsoft.EntityFrameworkCore;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.RuleReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;
using TodoGraph.Infrastructure.RuleReviews;
using static TodoGraph.Infrastructure.RuleReviews.ProjectStageRulePublications;

namespace TodoGraph.Api.RuleReviews;

public sealed record RequestRuleCollection(Guid RequestId, Guid ProcessId, int ExpectedRevision,
    IReadOnlyList<ExpectedRuleSource> Sources, string Model, string? Variant);
public sealed record RuleCollectionSummary(Guid Id, Guid ProcessId, string Status, int Revision, DateTimeOffset CreatedAt, string? Error);
public sealed record RuleCollectionSourceView(string Path, string ScopePath, string Sha256, int Characters);
public sealed record RuleCollectionStageView(Guid Id, string Title);
public sealed record RuleCollectionView(RuleCollectionSummary Collection, int ProcessRevision, string Model, string? Variant,
    string Fingerprint, IReadOnlyList<RuleCollectionSourceView> Sources, IReadOnlyList<RuleCollectionStageView> Stages,
    RuleCollectionDraft? Draft, string Freshness, string? FreshnessReason, string? ChatUrl);

public sealed partial class RuleCollectionService(TodoGraphDbContext db, IProjectRepository projects, IProcessRepository processes)
{
    public static string ChatTitle(Guid id) => $"Сбор правил проекта · {id:N}";

    public async Task<RuleCollectionSummary> RequestAsync(Guid projectId, RequestRuleCollection request, CancellationToken token)
    {
        if (request.RequestId == Guid.Empty || request.ProcessId == Guid.Empty || request.ExpectedRevision < 0 ||
            string.IsNullOrWhiteSpace(request.Model) || request.Model.Length > 256 || request.Model.Any(char.IsWhiteSpace) ||
            request.Model.IndexOf('/') is var separator && (separator < 1 || separator == request.Model.Length - 1) ||
            request.Variant is { } variant && (string.IsNullOrWhiteSpace(variant) || variant.Length > 128 || variant.Any(char.IsWhiteSpace)))
            throw new ArgumentException("Нужны identity запроса, процесс/редакция и профиль модели provider/model.");
        ArgumentNullException.ThrowIfNull(request.Sources);
        if (request.Sources.Count is < 1 or > 50 || request.Sources.Any(source => source is null || string.IsNullOrWhiteSpace(source.Sha256)) ||
            request.Sources.Select(source => source.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != request.Sources.Count)
            throw new ArgumentException("Выберите и просмотрите 1–50 уникальных источников.");
        foreach (var source in request.Sources) RuleReviewInputs.Relative(source.Path);
        var project = await projects.GetByIdAsync(projectId, token) ?? throw new ArgumentException("Проект не найден.");
        var requestJson = RuleReviewJson.Write(request);
        var old = await db.ProjectRuleCollections.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId && row.RequestId == request.RequestId, token);
        if (old is not null) return Replay(old, requestJson);
        var process = await processes.GetByIdAsync(request.ProcessId, token) ?? throw new ArgumentException("Процесс не найден.");
        if (process.DefinitionRevision != request.ExpectedRevision) throw new InvalidOperationException("Процесс изменился. Обновите выбор перед сбором.");
        var sources = await RuleReviewInputs.SourcesAsync(project.FullPath, request.Sources.Select(source => source.Path).ToArray(), token);
        if (sources.Any(source => request.Sources.Single(expected => expected.Path == source.Path).Sha256 != source.Sha256))
            throw new InvalidOperationException("Источники изменились после просмотра. Прочитайте новые редакции.");
        if (sources.Sum(source => (long)source.Content.Length) > 2 * 1024 * 1024) throw new ArgumentException("Выбранные источники превышают 2 млн символов. Ничего не обрезано; уточните набор.");
        var pinned = sources.Select(source => new RuleCollectionSource(source.Path, ScopeFor(source.Path), source.Content, source.Sha256)).ToArray();
        var input = new RuleCollectionInput(Path.GetFullPath(project.FullPath), process.Id, process.DefinitionRevision, ProcessTextCodec.Write(process),
            pinned, request.Model, request.Variant, RuleCollection.ContractVersion, "");
        input = input with { Fingerprint = Fingerprint(input) };
        if (!await RuleReviewInputs.SourcesCurrentAsync(project.FullPath, sources, token)) throw new InvalidOperationException("Источник изменился во время закрепления входов.");
        var row = new ProjectRuleCollectionRecord { Id = Guid.NewGuid(), ProjectId = projectId, ProcessId = process.Id,
            RequestId = request.RequestId, RequestJson = requestJson, InputJson = RuleReviewJson.Write(input), CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
        db.ProjectRuleCollections.Add(row);
        try { await db.SaveChangesAsync(token); }
        catch (DbUpdateException error) when (error.InnerException is Microsoft.Data.Sqlite.SqliteException { SqliteErrorCode: 19 })
        {
            db.Entry(row).State = EntityState.Detached;
            var winner = await db.ProjectRuleCollections.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == projectId && item.RequestId == request.RequestId, token);
            if (winner is null) throw;
            return Replay(winner, requestJson);
        }
        return Summary(row);
    }

    public async Task<IReadOnlyList<RuleCollectionSummary>> ListAsync(Guid projectId, CancellationToken token) =>
        (await db.ProjectRuleCollections.AsNoTracking().Where(row => row.ProjectId == projectId).OrderByDescending(row => row.CreatedAt)
            .ThenByDescending(row => row.Id).Take(20).ToArrayAsync(token)).Select(Summary).ToArray();

    public async Task<RuleCollectionView?> GetAsync(Guid projectId, Guid id, CancellationToken token)
    {
        var row = await db.ProjectRuleCollections.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == projectId && item.Id == id, token);
        if (row is null) return null;
        var input = ReadInput(row); var definition = ProcessTextCodec.Read(input.ProcessSourceText);
        var (freshness, reason) = await FreshnessAsync(db, projectId, input, token);
        return new(Summary(row), input.ProcessRevision, input.Model, input.Variant, input.Fingerprint,
            input.Sources.Select(source => new RuleCollectionSourceView(source.Path, source.ScopePath, source.Sha256, source.Content.Length)).ToArray(),
            definition.Blocks.SelectMany(block => block.Stages).Select(stage => new RuleCollectionStageView(stage.Id, stage.Title)).ToArray(),
            row.DraftJson is null ? null : RuleReviewJson.Read<RuleCollectionDraft>(row.DraftJson), freshness, reason,
            row.ChatId is { } chat ? $"/api/opencode/chats/{chat}" : null);
    }

    public async Task<object?> ReadSourceAsync(Guid projectId, Guid id, string path, int offset, int length, CancellationToken token)
    {
        var row = await db.ProjectRuleCollections.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == projectId && item.Id == id, token);
        if (row is null) return null;
        var source = ReadInput(row).Sources.SingleOrDefault(item => item.Path == path) ?? throw new ArgumentException("Источник не принадлежит этому сбору.");
        if (offset < 0 || offset > source.Content.Length || length is < 1 or > 16384) throw new ArgumentException("Недопустимый диапазон.");
        var end = offset + Math.Min(length, source.Content.Length - offset);
        return new { source.Path, source.Sha256, offset, end, totalCharacters = source.Content.Length, text = source.Content[offset..end] };
    }

    public async Task CancelAsync(Guid projectId, Guid id, int revision, CancellationToken token)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (await db.ProjectRuleCollections.Where(row => row.ProjectId == projectId && row.Id == id && row.Revision == revision &&
                (row.Status == "Queued" || row.Status == "CreatingChat" || row.Status == "Collecting" || row.Status == "NeedsReconciliation"))
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.Status, "Cancelled").SetProperty(row => row.Revision, row => row.Revision + 1)
                .SetProperty(row => row.CompletedAt, now), token) != 1) throw new InvalidOperationException("Сбор уже завершён либо его редакция изменилась.");
    }

    public async Task ReconcileAsync(Guid projectId, Guid id, int revision, Guid chatId, ModuleContracts.Sessions.IChatSessions chats, CancellationToken token)
    {
        var row = await db.ProjectRuleCollections.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == projectId && item.Id == id, token)
            ?? throw new ArgumentException("Сбор не принадлежит проекту.");
        var input = ReadInput(row);
        var chat = await chats.GetAsync(chatId, token) ?? throw new ArgumentException("Зарегистрированный чат не найден.");
        if (chat.Title != ChatTitle(id) || !Path.GetFullPath(chat.Directory).Equals(input.Directory, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new ArgumentException("Чат не принадлежит этому сбору и каталогу.");
        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        if (await db.ProjectRuleCollections.Where(item => item.Id == id && item.ProjectId == projectId && item.Revision == revision && item.Status == "NeedsReconciliation" && item.LeaseUntil <= now)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.ChatId, chatId).SetProperty(item => item.Status, "Collecting")
                .SetProperty(item => item.Error, (string?)null).SetProperty(item => item.Revision, item => item.Revision + 1), token) != 1)
            throw new InvalidOperationException("Сбор изменился либо ещё удерживается исполнителем.");
    }

    private static string ScopeFor(string path) => Path.GetFileName(path).Equals("AGENTS.md", StringComparison.OrdinalIgnoreCase) && path.Contains('/') ? path[..path.LastIndexOf('/')] : ".";
    private static RuleCollectionSummary Replay(ProjectRuleCollectionRecord row, string json) => row.RequestJson == json ? Summary(row)
        : throw new InvalidOperationException("Этот RequestId уже использован с другим содержимым.");
    private static RuleCollectionSummary Summary(ProjectRuleCollectionRecord row) => new(row.Id, row.ProcessId, row.Status, row.Revision, DateTimeOffset.FromUnixTimeMilliseconds(row.CreatedAt), row.Error);
}
