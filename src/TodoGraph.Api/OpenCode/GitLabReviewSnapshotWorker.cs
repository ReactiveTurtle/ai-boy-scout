using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using TodoGraph.Application.GitLab;
using TodoGraph.Application.Processes;
using TodoGraph.Application.Projects;
using TodoGraph.Domain.Processes;

namespace TodoGraph.Api.OpenCode;

public sealed class GitLabReviewSnapshotWorker(
    IServiceScopeFactory scopeFactory,
    IOpenCodeSessionClient openCode,
    ProcessRunCancellation runCancellation,
    ILogger<GitLabReviewSnapshotWorker> logger) : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(60);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await SynchronizeWaitingRunsAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError("GitLab review synchronization iteration failed: {FailureType}", exception.GetType().Name);
            }

            try
            {
                await Task.Delay(PollInterval, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    private async Task SynchronizeWaitingRunsAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var projects = services.GetRequiredService<IProjectRepository>();
        var runs = services.GetRequiredService<IProcessRunRepository>();
        var settings = services.GetRequiredService<IGitLabUserSettingsRepository>();
        var reviews = services.GetRequiredService<GitLabReviewHandler>();
        if (await settings.GetUserIdAsync(cancellationToken) is null) return;

        foreach (var projectRow in await projects.ListAsync(cancellationToken))
        {
            var tasks = await projects.ListTasksAsync(projectRow.Id, cancellationToken);
            if (tasks is null) continue;

            foreach (var taskRow in tasks)
            {
                var run = await runs.GetForProjectTaskAsync(taskRow.Id, cancellationToken);
                if (run?.Status != ProcessRunStatus.WaitingForGitLabReview) continue;

                using var operation = runCancellation.Register(taskRow.Id, cancellationToken);
                var runToken = operation.Token;
                try
                {
                    run = await runs.GetForProjectTaskAsync(taskRow.Id, runToken);
                    if (run?.Status != ProcessRunStatus.WaitingForGitLabReview) continue;
                    var project = await projects.GetByIdAsync(projectRow.Id, runToken);
                    var task = project?.Tasks.SingleOrDefault(item => item.Id == taskRow.Id);
                    var stage = run.CurrentStageSnapshot;
                    if (project is null || task?.GitLabMergeRequestUrl is null ||
                        stage?.Role != ProcessStageRole.GitLabReviewFix ||
                        string.IsNullOrWhiteSpace(stage.Model) || string.IsNullOrWhiteSpace(stage.BasePrompt))
                        continue;

                    if (run.CurrentGitLabDiscussionId is { } discussionId && run.GitLabReviewDecisionText is { } decision)
                    {
                        var existingReview = await reviews.GetAsync(project.Id, task.Id, runToken);
                        var currentThread = existingReview?.Discussions.SingleOrDefault(item => item.DiscussionId == discussionId);
                        if (currentThread?.Status == GitLabReviewThreadStatus.Processing)
                            await reviews.CompleteProcessingAsync(project.Id, task.Id, discussionId, decision, runToken);
                    }

                    var snapshot = await openCode.PromptGitLabReviewSnapshotAsync(
                        project.Name,
                        task.WorktreePath ?? project.FullPath,
                        task.Id,
                        OpenCodeSessionClient.ReviewSessionTitlePrefix(task.Id) + OpenCodeSessionClient.BuildStageSessionTitle(
                            task.TaskNumber,
                            task.Title ?? task.Description,
                            "GitLab review sync",
                            1),
                        task.Description,
                        task.GitLabMergeRequestUrl,
                        stage.Model,
                        stage.Variant,
                        stage.BasePrompt,
                        chat => operation.TrackSession(chat.SessionId, task.WorktreePath ?? project.FullPath),
                        runToken);
                    runToken.ThrowIfCancellationRequested();
                    var reconciled = await reviews.ReconcileAsync(project.Id, task.Id, snapshot, runToken);
                    if (reconciled?.IsComplete == true)
                    {
                        await services.GetRequiredService<ProcessRunHandler>()
                            .CompleteGitLabReviewAsync(project.Id, task.Id, runToken);
                    }
                    else if (reconciled is not null)
                    {
                        await reviews.ResumeNextDiscussionAsync(project.Id, task.Id, runToken);
                    }
                }
                catch (OperationCanceledException) when (runToken.IsCancellationRequested)
                {
                    if (cancellationToken.IsCancellationRequested) throw;
                }
                catch (ProcessRunStoppedException) { }
                catch (Exception exception)
                {
                    logger.LogError(
                        "GitLab review snapshot failed for ProjectTask {ProjectTaskId}: {FailureType}",
                        taskRow.Id,
                        exception.GetType().Name);
                }
            }
        }
    }
}
