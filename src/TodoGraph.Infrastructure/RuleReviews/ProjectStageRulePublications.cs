using Microsoft.EntityFrameworkCore;
using TodoGraph.Application.Processes;
using TodoGraph.Domain.RuleReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.RuleReviews;

public sealed record ResolvedProjectStageRuleVersion(ProjectStageRuleVersionRecord Version, RuleCollectionInput Input,
    RuleCollectionApproval Approval, IReadOnlyList<CollectedProjectRule> Rules);

/// <summary>Shared publication provenance and freshness checks, independent of agent transport or HTTP.</summary>
public static class ProjectStageRulePublications
{
    public static string Fingerprint(RuleCollectionInput input) => RuleReviewInputs.Hash(RuleReviewJson.Write(input with { Fingerprint = "" }));
    public static HashSet<Guid> StageIds(RuleCollectionInput input) => ProcessTextCodec.Read(input.ProcessSourceText).Blocks.SelectMany(block => block.Stages).Select(stage => stage.Id).ToHashSet();
    public static RuleCollectionInput ReadInput(ProjectRuleCollectionRecord row)
    {
        var input = RuleReviewJson.Read<RuleCollectionInput>(row.InputJson);
        if (input.ProcessId != row.ProcessId || input.Sources is null || input.Sources.Any(source => source.Sha256 != RuleReviewInputs.Hash(source.Content)) || Fingerprint(input) != input.Fingerprint)
            throw new InvalidDataException("Повреждены закреплённые материалы сборщика.");
        return input;
    }

    public static async Task<ResolvedProjectStageRuleVersion> ResolveAsync(TodoGraphDbContext db, ProjectStageRuleVersionRecord version, CancellationToken token)
    {
        var collection = await db.ProjectRuleCollections.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == version.ProjectId && row.Id == version.CollectionId, token)
            ?? throw new InvalidDataException("Отсутствует исходный сбор подтверждённой версии.");
        var input = ReadInput(collection);
        if (collection.Status != "Draft" || version.ProcessId != input.ProcessId || version.CollectionRevision != collection.Revision ||
            version.InputFingerprint != input.Fingerprint || collection.DraftJson is null)
            throw new InvalidDataException("Повреждено происхождение подтверждённой версии.");
        var draft = RuleReviewJson.Read<RuleCollectionDraft>(collection.DraftJson);
        var approval = RuleReviewJson.Read<RuleCollectionApproval>(version.ApprovalJson);
        if (draft.CollectionId != collection.Id || approval.RequestId != version.RequestId || approval.ExpectedCollectionRevision != version.CollectionRevision ||
            (long)approval.ExpectedBindingRevision + 1 != version.Number)
            throw new InvalidDataException("Повреждена identity решения подтверждённой версии.");
        return new(version, input, approval, RuleCollectionApprovals.Resolve(input, StageIds(input), draft, approval));
    }

    public static async Task<(string Freshness, string? Reason)> FreshnessAsync(TodoGraphDbContext db, Guid projectId, RuleCollectionInput input, CancellationToken token)
    {
        try
        {
            // Do not reuse a handler's tracked definition, loaded before the run-creation transaction.
            var process = await db.Processes.AsNoTracking().Include(item => item.Blocks).ThenInclude(block => block.Stages).SingleOrDefaultAsync(item => item.Id == input.ProcessId, token);
            var directory = await db.Projects.AsNoTracking().Where(project => project.Id == projectId).Select(project => project.FullPath).SingleOrDefaultAsync(token);
            if (process is null || directory is null || process.DefinitionRevision != input.ProcessRevision || ProcessTextCodec.Write(process) != input.ProcessSourceText ||
                !Path.GetFullPath(directory).Equals(input.Directory, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) || input.ContractVersion != RuleCollection.ContractVersion)
                return ("Stale", "Определение процесса, каталог проекта или контракт изменились после сбора.");
            var sources = input.Sources.Select(source => new RuleSource(source.Path, source.Content, source.Sha256)).ToArray();
            return await RuleReviewInputs.SourcesCurrentAsync(input.Directory, sources, token) ? ("Current", null) : ("Stale", "Источники изменились после сбора; показан исторический черновик.");
        }
        catch (Exception error) when (error is IOException or ArgumentException or InvalidOperationException or UnauthorizedAccessException)
        { return ("Unavailable", error.Message); }
    }
}
