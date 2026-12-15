using Microsoft.EntityFrameworkCore;
using Microsoft.Data.Sqlite;
using TodoGraph.Application.Processes;
using TodoGraph.Domain.Processes;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.Persistence.Repositories;

public sealed class EfProcessRepository(TodoGraphDbContext context) : IProcessRepository
{
    private readonly Dictionary<Guid, (int Revision, string Text)> baselines = [];
    private readonly Dictionary<Guid, (string Origin, string Summary, string? SessionId)> changes = [];

    public async Task AddAsync(Process process, CancellationToken cancellationToken)
    {
        ProcessDefinition.From(process).ValidateBudget();
        process.AdvanceDefinitionRevision();
        context.Processes.Add(process);
        context.ProcessVersions.Add(Version(process, "manual", "Создан процесс", null));
        await context.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Process>> ListAsync(CancellationToken cancellationToken)
    {
        var processes = await context.Processes.AsNoTracking().Where(process => !process.IsDeleted)
            .Include(process => process.Blocks)
            .ThenInclude(block => block.Stages)
            .OrderBy(process => process.Name)
            .ToArrayAsync(cancellationToken);
        foreach (var process in processes) RestoreOrder(process);
        return processes;
    }

    public async Task<bool> DeleteAsync(Guid processId, CancellationToken cancellationToken)
    {
        // Do not delete task/version history. Only catalog visibility changes.
        var changed = await context.Processes
            .Where(process => process.Id == processId && !process.IsBuiltInDefault && !process.IsDeleted)
            .ExecuteUpdateAsync(update => update.SetProperty(process => process.IsDeleted, true), cancellationToken);
        if (changed == 1) return true;
        if (await context.Processes.AnyAsync(process => process.Id == processId && process.IsBuiltInDefault, cancellationToken))
            throw new InvalidOperationException("Встроенный процесс по умолчанию нельзя удалить.");
        return false;
    }

    // By-ID reads remain available to historical task consumers.
    public async Task<Process?> GetByIdAsync(Guid processId, CancellationToken cancellationToken)
    {
        var process = await context.Processes
            .Include(item => item.Blocks)
            .ThenInclude(block => block.Stages)
            .SingleOrDefaultAsync(item => item.Id == processId, cancellationToken);
        if (process is not null)
        {
            RestoreOrder(process);
            baselines.TryAdd(process.Id, (process.DefinitionRevision, ProcessTextCodec.Write(process)));
        }
        return process;
    }

    public async Task SaveChangesAsync(CancellationToken cancellationToken)
    {
        foreach (var process in context.ChangeTracker.Entries<Process>().Select(entry => entry.Entity).ToArray())
        {
            if (!baselines.TryGetValue(process.Id, out var baseline)) continue;
            var text = ProcessTextCodec.Write(process);
            if (text == baseline.Text) continue;
            ProcessDefinition.From(process).ValidateBudget();
            await ValidateDefinitionIdsAsync(process.Id, ProcessDefinition.From(process), cancellationToken);
            if (baseline.Revision == 0)
                context.ProcessVersions.Add(new ProcessVersionRecord
                {
                    ProcessId = process.Id, Revision = 0, CreatedAt = DateTimeOffset.UtcNow,
                    Origin = "baseline", Summary = "Исходная версия до включения журнала", SourceText = baseline.Text,
                });
            process.AdvanceDefinitionRevision();
            var change = changes.GetValueOrDefault(process.Id, ("manual", "Изменение настроек процесса", null));
            context.ProcessVersions.Add(Version(process, change.Origin, change.Summary, change.SessionId));
        }
        try { await context.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateConcurrencyException error)
        {
            throw new InvalidOperationException("Процесс изменён другой сессией. Обновите описание перед применением.", error);
        }
        catch (DbUpdateException error) when (error.InnerException is SqliteException { SqliteExtendedErrorCode: 1555 or 2067 } &&
            error.Entries.Any(entry => entry.Entity is ProcessVersionRecord))
        {
            // EF may insert the immutable version before checking the aggregate's concurrency token.
            // The transaction rolls back; an already occupied version is the same stale-write conflict.
            throw new InvalidOperationException("Процесс изменён другой сессией. Обновите описание перед применением.", error);
        }
        foreach (var process in context.ChangeTracker.Entries<Process>().Select(entry => entry.Entity))
            baselines[process.Id] = (process.DefinitionRevision, ProcessTextCodec.Write(process));
        changes.Clear();
    }

    public async Task SaveDefinitionAsync(Process process, string origin, string summary, string? sessionId, CancellationToken cancellationToken)
    {
        var persistedRevision = await context.Processes.AsNoTracking().Where(item => item.Id == process.Id)
            .Select(item => (int?)item.DefinitionRevision).SingleOrDefaultAsync(cancellationToken);
        if (persistedRevision != process.DefinitionRevision)
            throw new InvalidOperationException("Процесс изменён другой сессией. Обновите описание перед применением.");
        changes[process.Id] = (origin, summary, sessionId);
        await SaveChangesAsync(cancellationToken);
    }

    public async Task ValidateDefinitionIdsAsync(Guid processId, ProcessDefinition definition, CancellationToken cancellationToken)
    {
        var blockIds = definition.Blocks.Select(block => block.Id).ToArray();
        var stageIds = definition.Blocks.SelectMany(block => block.Stages).Select(stage => stage.Id).ToArray();
        if (await context.Processes.AsNoTracking().Where(other => other.Id != processId)
                .SelectMany(other => other.Blocks).AnyAsync(block => blockIds.Contains(block.Id), cancellationToken) ||
            await context.Processes.AsNoTracking().Where(other => other.Id != processId)
                .SelectMany(other => other.Blocks).SelectMany(block => block.Stages)
                .AnyAsync(stage => stageIds.Contains(stage.Id), cancellationToken))
            throw new ArgumentException("Идентификаторы блока или этапа уже принадлежат другому процессу. Создайте новые UUID.");
    }

    public async Task<IReadOnlyList<ProcessVersionDto>> ListVersionsAsync(Guid processId, CancellationToken cancellationToken) =>
        await context.ProcessVersions.AsNoTracking().Where(version => version.ProcessId == processId)
            .OrderByDescending(version => version.Revision).Take(50)
            .Select(version => new ProcessVersionDto(version.Revision, version.CreatedAt, version.Origin, version.Summary, version.SessionId))
            .ToArrayAsync(cancellationToken);

    public async Task<ProcessVersionDocumentDto?> GetVersionAsync(Guid processId, int revision, CancellationToken cancellationToken)
    {
        var version = await context.ProcessVersions.AsNoTracking().SingleOrDefaultAsync(
            version => version.ProcessId == processId && version.Revision == revision, cancellationToken);
        return version is null ? null : new(new(version.Revision, version.CreatedAt, version.Origin, version.Summary, version.SessionId), version.SourceText);
    }

    private static ProcessVersionRecord Version(Process process, string origin, string summary, string? sessionId) => new()
    {
        ProcessId = process.Id, Revision = process.DefinitionRevision, CreatedAt = DateTimeOffset.UtcNow,
        Origin = origin, Summary = summary, SessionId = sessionId, SourceText = ProcessTextCodec.Write(process),
    };

    private static void RestoreOrder(Process process)
    {
        foreach (var block in process.Blocks)
        {
            block.ReorderStages(block.Stages.OrderBy(stage => stage.Position).Select(stage => stage.Id).ToArray());
        }

        process.ReorderBlocks(process.Blocks.OrderBy(block => block.Position).Select(block => block.Id).ToArray());
    }
}
