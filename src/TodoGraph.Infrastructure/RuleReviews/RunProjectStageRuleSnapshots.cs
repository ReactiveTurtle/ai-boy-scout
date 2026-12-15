using Microsoft.EntityFrameworkCore;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.RuleReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.RuleReviews;

public static class RunProjectStageRuleSnapshots
{
    public static async Task<RuleCollectionInput?> CaptureAsync(TodoGraphDbContext db, Guid taskId, ProcessRun run, CancellationToken token)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("Закрепление правил требует транзакции создания запуска.");
        if (run.ProjectStageRules is not null) throw new InvalidOperationException("Новый запуск не принимает переданный извне проектный снимок.");
        var projectId = await ProjectIdAsync(db, taskId, token);
        var binding = await db.ProjectStageRuleBindings.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId && row.ProcessId == run.Snapshot.ProcessId, token);
        var snapshot = new RunProjectStageRules(run.Id, projectId, run.Snapshot.ProcessId, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), null, [], []);
        RuleCollectionInput? input = null;
        if (binding is not null)
        {
            var version = await db.ProjectStageRuleVersions.AsNoTracking().SingleOrDefaultAsync(row => row.ProjectId == projectId && row.ProcessId == run.Snapshot.ProcessId && row.Id == binding.VersionId, token);
            if (version is null || version.Number != binding.Revision) throw new InvalidDataException("Повреждён указатель проектной версии правил.");
            var resolved = await ProjectStageRulePublications.ResolveAsync(db, version, token); input = resolved.Input;
            await DemandFreshAsync(db, projectId, input, token);
            var definition = await db.Processes.AsNoTracking().Include(process => process.Blocks.OrderBy(block => block.Position))
                .ThenInclude(block => block.Stages.OrderBy(stage => stage.Position)).SingleAsync(process => process.Id == run.Snapshot.ProcessId, token);
            if (run.Snapshot.DefinitionRevision != input.ProcessRevision || !run.Snapshot.HasSameDefinition(definition.CaptureSnapshot()))
                throw new InvalidOperationException("Запуск относится к другой редакции процесса. Обновите выбор перед запуском.");
            snapshot = snapshot with { Version = new(version.Id, version.Number, version.CollectionId, version.CollectionRevision, input.ProcessRevision, input.Fingerprint),
                Sources = input.Sources.Select(source => new RunRuleSourceEdition(source.Path, source.ScopePath, source.Sha256, source.Content.Length)).ToArray(), Rules = resolved.Rules };
        }
        run.PinProjectStageRules(snapshot);
        var json = RuleReviewJson.Write(run.ProjectStageRules);
        db.RunProjectStageRules.Add(new() { ProcessRunId = run.Id, SnapshotJson = json });
        return input;
    }

    public static async Task RestoreAsync(TodoGraphDbContext db, Guid taskId, ProcessRun run, string? expectedHash, CancellationToken token)
    {
        var record = await db.RunProjectStageRules.AsNoTracking().SingleOrDefaultAsync(row => row.ProcessRunId == run.Id, token);
        if (record is null && expectedHash is null) return; // Legacy unknown; never consult today's publication.
        if (record is null || expectedHash is null) throw new InvalidDataException("Отсутствует закреплённый проектный снимок или его hash.");
        run.PinProjectStageRules(await ReadAsync(db, taskId, run, record, expectedHash, token));
    }

    public static async Task DemandUnchangedAsync(TodoGraphDbContext db, Guid taskId, ProcessRun incoming, string? expectedHash, CancellationToken token)
    {
        var record = await db.RunProjectStageRules.AsNoTracking().SingleOrDefaultAsync(row => row.ProcessRunId == incoming.Id, token);
        if (record is null && expectedHash is null)
        {
            if (incoming.ProjectStageRules is not null) throw new InvalidOperationException("Нельзя дополнить старый запуск новым проектным набором.");
            return;
        }
        if (record is null || expectedHash is null) throw new InvalidDataException("Отсутствует закреплённый проектный снимок или его hash.");
        _ = await ReadAsync(db, taskId, incoming, record, expectedHash, token);
        if (incoming.ProjectStageRules is null || RuleReviewJson.Write(incoming.ProjectStageRules) != record.SnapshotJson)
            throw new InvalidOperationException("Закреплённый проектный набор запуска нельзя заменить или удалить.");
    }

    private static async Task<RunProjectStageRules> ReadAsync(TodoGraphDbContext db, Guid taskId, ProcessRun run, RunProjectStageRulesRecord record, string expectedHash, CancellationToken token)
    {
        if (expectedHash != RuleReviewInputs.Hash(record.SnapshotJson)) throw new InvalidDataException("Повреждён hash проектного снимка запуска.");
        var snapshot = RuleReviewJson.Read<RunProjectStageRules>(record.SnapshotJson).CopyFor(run.Id, run.Snapshot);
        if (snapshot.ProjectId != await ProjectIdAsync(db, taskId, token)) throw new InvalidDataException("Проектный снимок не принадлежит проекту задачи.");
        return snapshot;
    }

    public static async Task DemandFreshAsync(TodoGraphDbContext db, Guid projectId, RuleCollectionInput input, CancellationToken token)
    {
        var (freshness, reason) = await ProjectStageRulePublications.FreshnessAsync(db, projectId, input, token);
        if (freshness != "Current") throw new InvalidOperationException("Новый запуск запрещён: проектный набор правил устарел или недоступен. Выполните новый сбор и подтверждение. " + reason);
    }
    private static async Task<Guid> ProjectIdAsync(TodoGraphDbContext db, Guid taskId, CancellationToken token) =>
        await db.RepositoryWorkspaces.AsNoTracking().Where(x => x.Id == taskId).Select(x => (Guid?)x.ProjectId).SingleOrDefaultAsync(token)
        ?? await db.Projects.AsNoTracking().Where(project => project.Tasks.Any(task => task.Id == taskId)).Select(project => project.Id).SingleAsync(token);
}
