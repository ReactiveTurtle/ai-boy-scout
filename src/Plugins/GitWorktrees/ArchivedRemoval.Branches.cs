using TodoGraph.PluginSupport;

namespace TodoGraph.GitWorktreesPlugin;

public sealed partial class ArchivedRemoval
{
    internal static bool DeleteBranchRequested(QueuedRemoval job) => job.Archive?.DeleteBranchOnCompletion ?? job.Request.DeleteBranch;
    private static async Task DemandBranchDeletion(QueuedRemoval job, bool allowSource, CancellationToken token)
    {
        var branch = job.Request.ExpectedBranch;
        if (branch is null || (await PluginGit.Run(job.Repository, ["check-ref-format", "refs/heads/" + branch], token)).Code != 0)
            throw new InvalidOperationException("Для удаления нужна подтверждённая локальная ветка.");
        if (!await ArchiveBranches.BranchExists(job.Repository, branch, token) ||
            await PluginGit.Required(job.Repository, ["rev-parse", "--verify", "refs/heads/" + branch], token) != job.Request.ExpectedHead)
            throw new InvalidOperationException("Локальная ветка изменилась или уже отсутствует. Удаление не выполняется.");
        var inventory = (await PluginGit.Required(job.Repository, ["worktree", "list", "--porcelain", "-z"], token)).Split("\0\0", StringSplitOptions.RemoveEmptyEntries);
        foreach (var record in inventory)
        {
            var fields = record.Split('\0', StringSplitOptions.RemoveEmptyEntries);
            if (fields.Contains("branch refs/heads/" + branch) && (!allowSource || !PluginGit.Same(fields.Single(field => field.StartsWith("worktree ", StringComparison.Ordinal))[9..], job.Request.Directory)))
                throw new InvalidOperationException("Ветка используется другой рабочей копией. Она не будет удалена.");
        }
    }
    private async Task<ArchiveDeleteResult> DeleteRequestedBranch(QueuedRemoval job, ArchiveDeleteResult outcome, CancellationToken token)
    {
        if (!outcome.Removed || !DeleteBranchRequested(job)) return outcome;
        await DemandCurrent(job, token); await DemandBranchDeletion(job, false, token);
        // Compare-and-delete, not branch -D: never delete a tip advanced since the
        // explicit worktree/HEAD selection. No remote ref or other branch is touched.
        await PluginGit.Required(job.Repository, ["-c", "core.hooksPath=/dev/null", "update-ref", "-d", "refs/heads/" + job.Request.ExpectedBranch, job.Request.ExpectedHead!], token);
        if (await ArchiveBranches.HasBranchConfig(job.Repository, job.Request.ExpectedBranch!, token))
            await PluginGit.Required(job.Repository, ["config", "--local", "--remove-section", "branch." + job.Request.ExpectedBranch], token);
        if (await ArchiveBranches.BranchExists(job.Repository, job.Request.ExpectedBranch!, token)) throw new IOException("Удаление ветки не подтверждено; новый ref не трогается повторно.");
        return outcome with { BranchDeleted = true };
    }
}
