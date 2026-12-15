using Microsoft.EntityFrameworkCore;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Domain.RuleReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;
using TodoGraph.Infrastructure.RuleReviews;

namespace TodoGraph.Api.RuleReviews;

public sealed record StageRuleCheckBatchView(Guid Id, DateTimeOffset CreatedAt, StageRuleCheckPlan Plan, IReadOnlyList<StageRuleCheckAssignment> Checks);

/// <summary>Explicit host-owned assignment storage only. No agents, attempt states or transition permissions.</summary>
public sealed class StageRuleCheckService(TodoGraphDbContext db, IProjectRepository projects, IProcessRunRepository runs)
{
    public async Task<StageRuleCheckBatchView?> CreateAsync(Guid projectId, Guid taskId, Guid runId, Guid executionId,
        string expectedPlanHash, CancellationToken token)
    {
        if (string.IsNullOrWhiteSpace(expectedPlanHash)) throw new ArgumentException("Нужен ожидаемый hash плана проверок.");
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var context = await LoadAsync(projectId, taskId, runId, executionId, token);
        if (context is null) return null;
        var (task, run, currentRunId, plan) = context;
        if (expectedPlanHash != plan.Hash) throw new InvalidOperationException("План проверок изменился или не принадлежит выбранному исполнению.");
        var existing = await db.StageRuleCheckBatches.AsNoTracking().SingleOrDefaultAsync(row => row.ExecutionId == executionId, token);
        if (existing is not null) return await ViewAsync(existing, plan, token); // No reactivation or silent repair on replay.
        if (task.IsArchived || currentRunId != run.Id || run.CurrentStageExecutionId != executionId ||
            run.Status is not (ProcessRunStatus.Running or ProcessRunStatus.WaitingForUser or ProcessRunStatus.Blocked))
            throw new InvalidOperationException("Новые задания допустимы только для текущего активного исполнения неархивной задачи.");
        var assignments = plan.Requirements.Select(rule => new StageRuleCheckAssignment(rule.Key, Guid.NewGuid())).ToArray();
        plan.DemandExactAssignments(expectedPlanHash, assignments);
        var batch = new StageRuleCheckBatchRecord { Id = Guid.NewGuid(), RunId = run.Id, ExecutionId = executionId,
            PlanHash = plan.Hash, ContractVersion = plan.ContractVersion, CreatedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
        batch.AssignmentsSha256 = AssignmentHash(batch, assignments);
        db.StageRuleCheckBatches.Add(batch);
        db.StageRuleCheckJobs.AddRange(assignments.Select(item => new StageRuleCheckJobRecord { Id = item.CheckId, BatchId = batch.Id, RequirementKey = item.RequirementKey }));
        await db.SaveChangesAsync(token);
        // Read the actual rows too: an ignored/partial insert must not be published as complete.
        var view = await ViewAsync(batch, plan, token);
        await transaction.CommitAsync(token);
        return view;
    }

    public async Task<StageRuleCheckBatchView?> ReadAsync(Guid projectId, Guid taskId, Guid runId, Guid executionId, CancellationToken token)
    {
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(token) : null;
        var context = await LoadAsync(projectId, taskId, runId, executionId, token);
        if (context is null) return null;
        var batch = await db.StageRuleCheckBatches.AsNoTracking().SingleOrDefaultAsync(row => row.ExecutionId == executionId, token);
        return batch is null ? null : await ViewAsync(batch, context.Plan, token);
    }

    private sealed record AssignmentContext(IProcessWorkContext Task, ProcessRun Run, Guid? CurrentRunId, StageRuleCheckPlan Plan);
    private async Task<AssignmentContext?> LoadAsync(Guid projectId, Guid taskId, Guid runId, Guid executionId, CancellationToken token)
    {
        var task = await projects.GetWorkContextAsync(projectId, taskId, token);
        if (task is null) return null;
        var current = await runs.GetForProjectTaskAsync(taskId, token);
        var run = current?.Id == runId ? current : (await runs.ListSupersededAsync(taskId, token)).SingleOrDefault(run => run.Id == runId);
        if (run is null || run.StageExecutions.All(execution => execution.Id != executionId)) return null;
        return new(task, run, current?.Id, StageRuleCheckPlan.ForExecution(run, executionId));
    }
    private async Task<StageRuleCheckBatchView> ViewAsync(StageRuleCheckBatchRecord batch, StageRuleCheckPlan plan, CancellationToken token)
    {
        if (batch.Id == Guid.Empty || batch.RunId != plan.RunId || batch.ExecutionId != plan.ExecutionId || batch.PlanHash != plan.Hash ||
            batch.ContractVersion != plan.ContractVersion || batch.CreatedAt is <= 0 or > 253402300799999)
            throw new InvalidDataException("Повреждена identity сохранённого набора заданий; автоматическое пересоздание запрещено.");
        var rows = await db.StageRuleCheckJobs.AsNoTracking().Where(row => row.BatchId == batch.Id).ToArrayAsync(token);
        var assignments = rows.Select(row => new StageRuleCheckAssignment(row.RequirementKey, row.Id)).ToArray();
        try { plan.DemandExactAssignments(batch.PlanHash, assignments); }
        catch (ArgumentException error) { throw new InvalidDataException("Сохранённый набор заданий неполон или содержит чужие пункты; автоматическое исправление запрещено.", error); }
        if (batch.AssignmentsSha256 != AssignmentHash(batch, assignments))
            throw new InvalidDataException("Повреждены сохранённые identity заданий; автоматическая замена CheckId запрещена.");
        return new(batch.Id, DateTimeOffset.FromUnixTimeMilliseconds(batch.CreatedAt), plan,
            Array.AsReadOnly(plan.Requirements.Select(rule => assignments.Single(item => item.RequirementKey == rule.Key)).ToArray()));
    }
    private static string AssignmentHash(StageRuleCheckBatchRecord batch, IReadOnlyList<StageRuleCheckAssignment> assignments) =>
        RuleReviewInputs.Hash(RuleReviewJson.Write(new { batch.Id, batch.RunId, batch.ExecutionId, batch.PlanHash, batch.ContractVersion, batch.CreatedAt,
            checks = assignments.OrderBy(item => item.RequirementKey, StringComparer.Ordinal).ToArray() }));
}
