using Microsoft.EntityFrameworkCore;
using TodoGraph.Application.Processes;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.RuleReviews;
using TodoGraph.Infrastructure.Persistence.Entities;
using TodoGraph.Infrastructure.RuleReviews;
using static TodoGraph.Infrastructure.RuleReviews.ProjectStageRulePublications;

namespace TodoGraph.Api.RuleReviews;

public sealed record ProjectStageRuleVersionSummary(Guid Id, Guid CollectionId, int Number, DateTimeOffset CreatedAt);
public sealed record ProjectStageOwnRules(Guid StageId, string Title, IReadOnlyList<ProcessStageRule> Rules);
public sealed record ProjectStageRuleVersionView(ProjectStageRuleVersionSummary Version, Guid ProcessId, int ProcessRevision,
    string InputFingerprint, RuleCollectionApproval Approval, IReadOnlyList<CollectedProjectRule> Rules,
    IReadOnlyList<ProjectStageOwnRules> OwnStageRules, string Freshness, string? FreshnessReason);
public sealed record ProjectStageRuleBindingView(int Revision, ProjectStageRuleVersionView? Current,
    IReadOnlyList<ProjectStageRuleVersionSummary> History);

public sealed partial class RuleCollectionService
{
    public async Task<ProjectStageRuleVersionView> ApproveAsync(Guid projectId, Guid collectionId, RuleCollectionApproval approval, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(approval);
        var json = RuleReviewJson.Write(approval);
        if (json.Length > 1024 * 1024) throw new ArgumentException("Решения подтверждения превышают лимит 1 млн символов.");
        // SQLite starts a serializable write transaction: input checks, history and CAS share one database boundary.
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var replay = await db.ProjectStageRuleVersions.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId && row.RequestId == approval.RequestId, token);
        if (replay is not null)
        {
            if (replay.CollectionId != collectionId || replay.ApprovalJson != json)
                throw new InvalidOperationException("Этот RequestId подтверждения уже использован с другим содержимым.");
            return await VersionViewAsync(replay, token); // Never repoint current to an old idempotent response.
        }
        var collection = await db.ProjectRuleCollections.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId && row.Id == collectionId, token)
            ?? throw new ArgumentException("Сбор не принадлежит проекту.");
        if (collection.Status != "Draft" || collection.DraftJson is null || collection.Revision != approval.ExpectedCollectionRevision)
            throw new InvalidOperationException("Нужен завершённый полный черновик с ожидаемой редакцией.");
        var input = ReadInput(collection);
        var draft = RuleReviewJson.Read<RuleCollectionDraft>(collection.DraftJson);
        if (draft.CollectionId != collectionId) throw new InvalidDataException("Черновик не принадлежит записи сбора.");
        RuleCollectionApprovals.Resolve(input, StageIds(input), draft, approval);
        var binding = await db.ProjectStageRuleBindings.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId && row.ProcessId == collection.ProcessId, token);
        if ((binding?.Revision ?? 0) != approval.ExpectedBindingRevision)
            throw new InvalidOperationException("Проектные привязки уже изменены. Обновите набор и рассмотрите новую редакцию.");
        var (freshness, reason) = await FreshnessAsync(db, projectId, input, token);
        if (freshness != "Current") throw new InvalidOperationException(reason ?? "Актуальность входов не подтверждена.");
        var revision = checked(approval.ExpectedBindingRevision + 1);
        var version = new ProjectStageRuleVersionRecord { Id = Guid.NewGuid(), ProjectId = projectId, ProcessId = collection.ProcessId,
            Number = revision, CollectionId = collectionId, CollectionRevision = collection.Revision, InputFingerprint = input.Fingerprint,
            RequestId = approval.RequestId, ApprovalJson = json, CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
        db.ProjectStageRuleVersions.Add(version);
        await db.SaveChangesAsync(token);
        if (binding is null)
        {
            db.ProjectStageRuleBindings.Add(new() { ProjectId = projectId, ProcessId = collection.ProcessId, VersionId = version.Id, Revision = revision });
            await db.SaveChangesAsync(token);
        }
        else if (await db.ProjectStageRuleBindings.Where(row => row.ProjectId == projectId && row.ProcessId == collection.ProcessId && row.Revision == approval.ExpectedBindingRevision)
            .ExecuteUpdateAsync(update => update.SetProperty(row => row.VersionId, version.Id).SetProperty(row => row.Revision, revision), token) != 1)
            throw new InvalidOperationException("Другая сессия уже подтвердила проектные привязки.");
        // Live files cannot join a SQLite transaction; recheck immediately before commit and expose freshness on every read.
        (freshness, reason) = await FreshnessAsync(db, projectId, input, token);
        if (freshness != "Current") throw new InvalidOperationException(reason ?? "Источники изменились при подтверждении.");
        await transaction.CommitAsync(token);
        return await VersionViewAsync(version, token);
    }

    public async Task<ProjectStageRuleBindingView> BindingAsync(Guid projectId, Guid processId, CancellationToken token)
    {
        // A read transaction prevents mixing a new pointer with an older history (or vice versa).
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var binding = await db.ProjectStageRuleBindings.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId && row.ProcessId == processId, token);
        var history = await db.ProjectStageRuleVersions.AsNoTracking().Where(row => row.ProjectId == projectId && row.ProcessId == processId)
            .OrderByDescending(row => row.Number).Take(20).ToArrayAsync(token);
        var current = binding is null ? null : await db.ProjectStageRuleVersions.AsNoTracking().SingleAsync(row => row.ProjectId == projectId && row.ProcessId == processId && row.Id == binding.VersionId, token);
        return new(binding?.Revision ?? 0, current is null ? null : await VersionViewAsync(current, token), history.Select(VersionSummary).ToArray());
    }

    public async Task<ProjectStageRuleVersionView?> VersionAsync(Guid projectId, Guid versionId, CancellationToken token)
    {
        var version = await db.ProjectStageRuleVersions.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId && row.Id == versionId, token);
        return version is null ? null : await VersionViewAsync(version, token);
    }

    private async Task<ProjectStageRuleVersionView> VersionViewAsync(ProjectStageRuleVersionRecord version, CancellationToken token)
    {
        var resolved = await ResolveAsync(db, version, token);
        var input = resolved.Input;
        var definition = ProcessTextCodec.Read(input.ProcessSourceText);
        var (freshness, reason) = await FreshnessAsync(db, version.ProjectId, input, token);
        return new(VersionSummary(version), input.ProcessId, input.ProcessRevision, input.Fingerprint, resolved.Approval, resolved.Rules,
            definition.Blocks.SelectMany(block => block.Stages).Select(stage => new ProjectStageOwnRules(stage.Id, stage.Title, stage.Rules)).ToArray(), freshness, reason);
    }
    private static ProjectStageRuleVersionSummary VersionSummary(ProjectStageRuleVersionRecord version) =>
        new(version.Id, version.CollectionId, version.Number, DateTimeOffset.FromUnixTimeMilliseconds(version.CreatedAt));
}
