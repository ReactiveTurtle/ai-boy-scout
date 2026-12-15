using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.RuleReviews;

namespace TodoGraph.Api.RuleReviews;

public sealed record StageRuleCheckInputState(string StateHash, string WorkingDirectory, bool CanCreate, JsonElement Materials);

/// <summary>Relevant persisted editions, not an OpenCode transcript or a live application observation.</summary>
public sealed class StageRuleCheckMaterials(TodoGraphDbContext db, IProjectRepository projects, IProcessRunRepository runs)
{
    public async Task<StageRuleCheckInputState?> ReadAsync(Guid projectId, Guid taskId, Guid runId, Guid executionId, CancellationToken token)
    {
        var project = await projects.GetByIdAsync(projectId, token); var task = await projects.GetWorkContextAsync(projectId, taskId, token);
        if (task is null) return null;
        var current = await runs.GetForProjectTaskAsync(taskId, token);
        var run = current?.Id == runId ? current : (await runs.ListSupersededAsync(taskId, token)).SingleOrDefault(item => item.Id == runId);
        var execution = run?.StageExecutions.SingleOrDefault(item => item.Id == executionId);
        if (run is null || execution is null) return null;
        var stageHash = run.Snapshot.Blocks.SelectMany(block => block.Stages).Single(stage => stage.StageId == execution.StageId).StageHash;
        var stage = run.Snapshot.StageSnapshots.Single(stage => stage.Hash == stageHash);
        var directory = Path.GetFullPath(run.WorkingDirectory ?? task.WorktreePath ?? project!.FullPath);
        var comments = await db.ArtifactComments.AsNoTracking().Where(item => item.ProcessRunId == runId).OrderBy(item => item.Id).ToArrayAsync(token);
        var materials = JsonSerializer.SerializeToElement(new
        {
            projectId, taskId, runId, executionId, workingDirectory = directory,
            project = new { project!.Name, project.FullPath },
            task = new { task.Title, task.TaskNumber, task.Description, task.InitialDescription, task.ParentBranch, task.WorktreePath,
                task.WorktreeBranch, task.GitLabMergeRequestUrl, task.IsArchived,
                images = task.Images.OrderBy(item => item.Id).Select(item => new { item.Id, item.FileName, item.ContentType, item.Role, item.Content }) },
            run = new { run.Snapshot.ProcessId, run.Snapshot.Name, run.Snapshot.DefinitionRevision, run.Status, run.CurrentStageExecutionId,
                run.CurrentUserPrompt, run.PendingUserResponse, run.Error, run.PendingInteractionId, run.LastUserAction,
                run.CurrentArtifactId, run.CurrentGitLabDiscussionId, run.CurrentGitLabDiscussionThroughSequence,
                run.CurrentStageResumeLogSequence },
            execution = new { execution.Id, execution.BlockId, execution.StageId, execution.Sequence, execution.ExecutionNumber, execution.OpenCodeChat },
            stage,
            logs = run.TaskLog.OrderBy(item => item.Sequence), artifacts = run.Artifacts.OrderBy(item => item.Id), comments,
        }, RuleReviewJson.Options);
        var text = RuleReviewJson.Write(materials);
        if (text.Length > StageRuleCheckAttempts.MaxInputCharacters) throw new InvalidOperationException("Материалы превышают лимит снимка; данные не обрезаны.");
        return new(RuleReviewInputs.Hash(text), directory,
            !task.IsArchived && current?.Id == runId && run.CurrentStageExecutionId == executionId &&
            run.Status is ProcessRunStatus.Running or ProcessRunStatus.WaitingForUser or ProcessRunStatus.Blocked, materials);
    }
}
