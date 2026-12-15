using Microsoft.EntityFrameworkCore;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.RuleReviews;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Infrastructure.RuleReviews;

public static class RuleReviewRuntime
{
    public static async Task<ReviewInputSnapshot> CaptureAsync(TodoGraphDbContext db, TaskRuleReviewRecord requirement, ProcessRun run, CancellationToken token)
    {
        var projectDirectory = await db.Projects.AsNoTracking().Where(project => project.Id == requirement.ProjectId).Select(project => project.FullPath).SingleAsync(token);
        var task = await db.RepositoryWorkspaces.AsNoTracking().Where(work => work.ProjectId == requirement.ProjectId && work.Id == requirement.TaskId)
            .Select(work => new { work.ParentBranch, work.WorktreePath }).SingleOrDefaultAsync(token)
            ?? await db.Projects.AsNoTracking().Where(project => project.Id == requirement.ProjectId).SelectMany(project => project.Tasks)
                .Where(task => task.Id == requirement.TaskId).Select(task => new { task.ParentBranch, task.WorktreePath }).SingleAsync(token);
        var set = await db.ProjectRuleSets.AsNoTracking().SingleAsync(set => set.Id == requirement.RuleSetId && set.ProjectId == requirement.ProjectId, token);
        var directory = run.WorkingDirectory ?? task.WorktreePath ?? projectDirectory;
        var sources = RuleReviewJson.Read<RuleSource[]>(set.SourcesJson);
        if (!await RuleReviewInputs.SourcesCurrentAsync(directory, sources, token)) throw new InvalidOperationException("Источники правил изменились. Утвердите и примените новую версию правил.");
        var latest = run.LatestMarkdownArtifactIds().ToHashSet();
        var documents = run.Artifacts.Where(item => latest.Contains(item.Id) && item.DocumentType is ArtifactDocumentType.Requirements or ArtifactDocumentType.EngineeringDecisions)
            .Select(item => new ReviewInputFile(item.DocumentType + "/" + item.Name, item.Content, RuleReviewInputs.Hash(item.Content))).ToArray();
        return await RuleReviewInputs.CaptureAsync(directory, task.ParentBranch ?? "", RuleReviewJson.Read<string[]>(requirement.InputPathsJson), sources, documents, requirement.Model, requirement.Variant, token);
    }

    public static async Task<RuleReviewGateResult> EvaluateLiveAsync(TodoGraphDbContext db, TaskRuleReviewRecord requirement, ProcessRun run, CancellationToken token)
    {
        try
        {
            var input = await CaptureAsync(db, requirement, run, token);
            var generation = await db.RuleReviewGenerations.AsNoTracking().SingleOrDefaultAsync(x => x.Id == requirement.CurrentGenerationId, token);
            return await new RuleReviewRepository(db).EvaluateAsync(requirement, true, generation?.Fingerprint == input.Fingerprint, token);
        }
        catch (Exception error) when (error is ArgumentException or IOException or InvalidOperationException)
        { return new([new("InputUnavailable", null, error.Message)], false); }
    }

    public static async Task AttachConstraintAsync(TodoGraphDbContext db, Guid taskId, ProcessRun run, CancellationToken token)
    {
        var requirement = await db.TaskRuleReviews.AsNoTracking().SingleOrDefaultAsync(x => x.TaskId == taskId, token);
        if (requirement is null) return;
        // Preliminary structural guard only. Fresh input validation occurs in DemandSaveAsync in the write transaction.
        var coverage = await new RuleReviewRepository(db).EvaluateAsync(requirement, true, true, token);
        run.SetRuleReviewConstraint(RuleReviewJson.Read<RuleReviewBinding>(requirement.BindingJson), coverage);
    }

    public static async Task DemandSaveAsync(TodoGraphDbContext db, Guid taskId, ProcessRunRecord? stored, ProcessRun incoming, CancellationToken token)
    {
        var requirement = await db.TaskRuleReviews.AsNoTracking().SingleOrDefaultAsync(x => x.TaskId == taskId, token);
        if (requirement is null || incoming.Status is ProcessRunStatus.Stopping or ProcessRunStatus.Stopped) return;
        var binding = RuleReviewJson.Read<RuleReviewBinding>(requirement.BindingJson);
        if (!RuleReviewProcessBoundary.Matches(binding, incoming.Snapshot))
        {
            // A replacement may be stored in a held state so the human can bind its actual graph.
            // It cannot execute or advance: both the worker and all subsequent saves remain fenced.
            if (stored is null && incoming.Status == ProcessRunStatus.Running && incoming.StageExecutions.Count == 1) return;
            throw new RuleReviewPendingException("Новый процесс не имеет подтверждённой привязки обязательного ревью. Обязательство задачи сохранено.");
        }
        var advanced = stored is not null && stored.CurrentStageExecutionId != incoming.CurrentStageExecutionId;
        var completed = incoming.Status == ProcessRunStatus.Completed && stored?.Status != ProcessRunStatus.Completed;
        if (!completed && !(advanced && incoming.CurrentStageId is { } id && binding.ProtectedStageIds.Contains(id))) return;
        var gate = await EvaluateLiveAsync(db, requirement, incoming, token);
        RuleReviewProcessBoundary.Demand(binding, incoming.Snapshot, gate, completed ? null : incoming.CurrentStageId, true);
        var generation = await db.RuleReviewGenerations.AsNoTracking().SingleAsync(x => x.Id == requirement.CurrentGenerationId, token);
        db.RuleReviewGateReceipts.Add(new() { Id = Guid.NewGuid(), TaskId = taskId, RunId = incoming.Id,
            SourceExecutionId = stored!.CurrentStageExecutionId, TargetStageId = completed ? null : incoming.CurrentStageId,
            GenerationId = generation.Id, GenerationRevision = generation.Revision, RequirementRevision = requirement.Revision,
            InputFingerprint = generation.Fingerprint, AllowedWithExceptions = gate.AllowedWithExceptions, CheckedAt = DateTimeOffset.UtcNow });
    }

    public static async Task EnrollNewTasksAsync(TodoGraphDbContext db, IReadOnlyList<(Guid ProjectId, Guid TaskId)> newTasks, CancellationToken token)
    {
        foreach (var group in newTasks.GroupBy(task => task.ProjectId))
        {
            var policy = await db.ProjectRuleReviewPolicies.AsNoTracking().SingleOrDefaultAsync(x => x.ProjectId == group.Key && x.Enabled, token);
            if (policy is null) continue;
            foreach (var task in group)
                if (!db.TaskRuleReviews.Local.Any(x => x.TaskId == task.TaskId))
                    db.TaskRuleReviews.Add(new() { TaskId = task.TaskId, ProjectId = task.ProjectId, RuleSetId = policy.RuleSetId,
                        BindingJson = policy.BindingJson, Model = policy.Model, Variant = policy.Variant, InputPathsJson = policy.InputPathsJson });
        }
    }
}
