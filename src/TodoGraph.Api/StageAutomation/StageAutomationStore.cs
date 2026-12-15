using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Application.Processes;
using TodoGraph.Domain.Processes;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Api.StageAutomation;

public sealed class StageAutomationStore(TodoGraphDbContext db, IProcessRepository processes)
{
    public async Task<StageAutomationView> ReadAsync(Guid projectId, CancellationToken token)
    {
        if (!await db.Projects.AnyAsync(item => item.Id == projectId, token)) throw new KeyNotFoundException();
        var row = await db.ProjectStageAutomation.AsNoTracking().SingleOrDefaultAsync(item => item.ProjectId == projectId, token);
        return row is null ? new(0, StageAutomationDefinition.Empty) : new(row.Revision, ReadDefinition(row.DefinitionJson));
    }

    public async Task<StageAutomationView> SaveAsync(Guid projectId, SaveStageAutomation request, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(request.Definition);
        request.Definition.Validate();
        foreach (var group in request.Definition.Bindings.GroupBy(binding => binding.ProcessId))
        {
            var process = await processes.GetByIdAsync(group.Key, token) ?? throw new ArgumentException("Процесс привязки не найден.");
            var ids = process.Blocks.SelectMany(block => block.Stages).Select(stage => stage.Id).ToHashSet();
            if (group.Any(binding => !ids.Contains(binding.StageId))) throw new ArgumentException("Этап не принадлежит выбранному процессу.");
        }
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(token) : null;
        if (!await db.Projects.AnyAsync(item => item.Id == projectId, token)) throw new KeyNotFoundException();
        var row = await db.ProjectStageAutomation.SingleOrDefaultAsync(item => item.ProjectId == projectId, token);
        if ((row?.Revision ?? 0) != request.ExpectedRevision) throw new InvalidOperationException("Настройка изменена в другом окне. Перечитайте её перед сохранением; ваш черновик не потерян.");
        if (row is null) { row = new() { ProjectId = projectId }; db.ProjectStageAutomation.Add(row); }
        row.DefinitionJson = JsonSerializer.Serialize(request.Definition, StageAutomationDefinition.Json);
        row.Revision++;
        await db.SaveChangesAsync(token);
        if (transaction is not null) await transaction.CommitAsync(token);
        return new(row.Revision, ReadDefinition(row.DefinitionJson));
    }

    public async Task<StageAutomationPlanRecord> CaptureAsync(Guid projectId, Guid taskId, ProcessRun run, CancellationToken token, Guid? manualInteractionId = null)
    {
        var execution = run.CurrentStageExecution ?? throw new InvalidOperationException("Нет исполнения этапа.");
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        await DemandCurrentAsync(projectId, taskId, run.Id, execution.Id, token, manualInteractionId);
        var existing = await db.StageAutomationPlans.AsNoTracking().SingleOrDefaultAsync(item => item.ExecutionId == execution.Id, token);
        if (existing is not null) { ReadPlan(existing); return existing; }
        var projectDirectory = await db.Projects.Where(item => item.Id == projectId).Select(item => item.FullPath).SingleAsync(token);
        projectDirectory = await db.RepositoryWorkspaces.Where(item => item.ProjectId == projectId && item.Id == taskId).Select(item => item.WorktreePath).SingleOrDefaultAsync(token) ?? projectDirectory;
        var configuration = await ReadAsync(projectId, token);
        // Never insert newly configured commands into work that was already dispatched before capture existed.
        var historical = execution.OpenCodeChat is not null || await db.ToolWorkTurns.AnyAsync(item => item.ExecutionId == execution.Id, token);
        var bindings = configuration.Definition.Bindings.Where(binding => binding.ProcessId == run.Snapshot.ProcessId && binding.StageId == execution.StageId).ToArray();
        StageScript[] Select(string phase) => historical ? [] : bindings.Where(binding => binding.Phase == phase)
            .Select(binding => configuration.Definition.Scripts.Single(script => script.Id == binding.ScriptId)).ToArray();
        var plan = new StageAutomationPlan(Select("Before"), Select("After"), historical);
        var row = new StageAutomationPlanRecord { ExecutionId = execution.Id, RunId = run.Id, TaskId = taskId, ProjectId = projectId,
            ConfigurationRevision = configuration.Revision, Directory = run.DirectoryForExecution(execution.Id, projectDirectory),
            DefinitionJson = JsonSerializer.Serialize(plan, StageAutomationDefinition.Json), CreatedAt = DateTimeOffset.UtcNow };
        row.Sha256 = Fingerprint(row);
        db.StageAutomationPlans.Add(row);
        foreach (var phase in new[] { "Before", "After" })
            foreach (var script in phase == "Before" ? plan.Before : plan.After)
                db.StageAutomationAttempts.Add(new() { Id = Guid.NewGuid(), ExecutionId = execution.Id, ScriptId = script.Id, Phase = phase });
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return row;
    }

    public async Task DemandCurrentAsync(Guid projectId, Guid taskId, Guid runId, Guid executionId, CancellationToken token, Guid? manualInteractionId = null)
    {
        if (!await db.ProcessRuns.AnyAsync(item => item.Id == runId && (item.ProjectTaskId == taskId || item.WorkspaceId == taskId) && item.CurrentStageExecutionId == executionId &&
                (manualInteractionId == null ? item.Status == ProcessRunStatus.Running : item.Status == ProcessRunStatus.WaitingForUser && item.PendingInteractionId == manualInteractionId), token) ||
            !(await db.Projects.AnyAsync(item => item.Id == projectId && item.Tasks.Any(task => task.Id == taskId && !task.IsArchived), token) ||
              await db.RepositoryWorkspaces.AnyAsync(item => item.ProjectId == projectId && item.Id == taskId && !item.IsArchived, token)) ||
            await db.TaskSupplements.AnyAsync(item => item.TaskId == taskId && item.TargetRunId == runId && item.BlocksExecution, token))
            throw new ProcessRunStoppedException();
    }

    public async Task<object> HistoryAsync(Guid projectId, Guid taskId, CancellationToken token)
    {
        if (!await WorkContextQueries.OwnsAsync(db, projectId, taskId, token, includeArchived: true)) throw new KeyNotFoundException();
        var plans = await db.StageAutomationPlans.AsNoTracking().Where(item => item.ProjectId == projectId && item.TaskId == taskId).ToArrayAsync(token);
        var ids = plans.Select(item => item.ExecutionId).ToArray();
        var attempts = await db.StageAutomationAttempts.AsNoTracking().Where(item => ids.Contains(item.ExecutionId)).ToArrayAsync(token);
        var byExecution = attempts.ToLookup(item => item.ExecutionId);
        return plans.OrderByDescending(item => item.CreatedAt).Select(row =>
        {
            var plan = ReadPlan(row);
            var titles = plan.Before.Concat(plan.After).GroupBy(script => script.Id).ToDictionary(group => group.Key, group => group.First().Title);
            return new { row.ExecutionId, row.RunId, row.ConfigurationRevision, row.Directory, row.CreatedAt, historical = plan.Historical,
                attempts = byExecution[row.ExecutionId].OrderBy(item => item.Phase == "Before" ? 0 : 1)
                    .ThenBy(item => Array.FindIndex(item.Phase == "Before" ? plan.Before : plan.After, script => script.Id == item.ScriptId))
                    .Select(item => new { item.Id, item.ScriptId, title = titles[item.ScriptId],
                    item.Phase, item.State, item.ExitCode, item.Output, item.Error, item.StartedAt, item.CompletedAt }).ToArray() };
        }).ToArray();
    }

    public static StageAutomationDefinition ReadDefinition(string text)
    {
        var definition = JsonSerializer.Deserialize<StageAutomationDefinition>(text, StageAutomationDefinition.Json) ?? throw new InvalidOperationException("Отсутствует настройка скриптов.");
        definition.Validate(); return definition;
    }
    public static StageAutomationPlan ReadPlan(StageAutomationPlanRecord row)
    {
        if (row.Sha256 != Fingerprint(row)) throw new InvalidOperationException("Закреплённый план скриптов повреждён. Автоматическое выполнение запрещено.");
        return JsonSerializer.Deserialize<StageAutomationPlan>(row.DefinitionJson, StageAutomationDefinition.Json) ?? throw new InvalidOperationException("Нет плана скриптов.");
    }
    private static string Fingerprint(StageAutomationPlanRecord row) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        $"{row.ProjectId:N}|{row.TaskId:N}|{row.RunId:N}|{row.ExecutionId:N}|{row.ConfigurationRevision}|{row.Directory}\n{row.DefinitionJson}")));
}
