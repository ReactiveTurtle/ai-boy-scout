using Microsoft.EntityFrameworkCore;
using TodoGraph.Domain.Processes;

namespace TodoGraph.Infrastructure.Persistence;

public static class BuiltInDefaultProcessSeeder
{
    public static async Task SeedAsync(TodoGraphDbContext context, CancellationToken cancellationToken = default)
    {
        var process = await context.Processes
            .Include(item => item.Blocks)
            .ThenInclude(block => block.Stages)
            .SingleOrDefaultAsync(item => item.IsBuiltInDefault, cancellationToken);
        if (process is null)
        {
            context.Processes.Add(ProcessTemplateLoader.CreateDefault());
            await context.SaveChangesAsync(cancellationToken);
            return;
        }

        // One-time transition of legacy built-in roles. Subsequent startups preserve the editable definition.
        var stages = process.Blocks.SelectMany(block => block.Stages).ToArray();
        if (stages.All(stage => stage.Role == ProcessStageRole.Standard)) return;
        var instructionsByRole = new Dictionary<ProcessStageRole, string>
        {
            [ProcessStageRole.WorktreeSetup] = "worktree",
            [ProcessStageRole.GitLabReviewFix] = "review",
            [ProcessStageRole.GitLabReviewCommit] = "commit",
        };
        foreach (var block in process.Blocks)
        {
            foreach (var stage in block.Stages)
                if (instructionsByRole.TryGetValue(stage.Role, out var key))
                    block.UpdateStageInstructions(stage.Id, ProcessTemplateLoader.StageText(key).Instructions);
            var review = block.Stages.SingleOrDefault(stage => stage.Role == ProcessStageRole.GitLabReviewFix);
            var commit = block.Stages.SingleOrDefault(stage => stage.Role == ProcessStageRole.GitLabReviewCommit);
            if (review is not null && commit is not null && review.Position < commit.Position && commit.BackwardLink is null)
                block.SetBackwardLink(commit.Id, review.Id, int.MaxValue);
            var mr = block.Stages.SingleOrDefault(stage => stage.Title == "Запрос GitLab merge request");
            if (mr is not null && block.Stages.All(stage => stage.Title != "Внутреннее ревью артефактов"))
            {
                var text = ProcessTemplateLoader.StageText("artifact-review");
                var internalReview = block.AddStage(text.Title, text.Instructions);
                var order = block.Stages.Where(stage => stage.Id != internalReview.Id).SelectMany(stage =>
                    stage.Id == mr.Id ? new[] { internalReview.Id, stage.Id } : new[] { stage.Id }).ToArray();
                block.ReorderStages(order);
            }
        }
        process.ClearLegacyStageRoles();
        await context.SaveChangesAsync(cancellationToken);
    }
}
