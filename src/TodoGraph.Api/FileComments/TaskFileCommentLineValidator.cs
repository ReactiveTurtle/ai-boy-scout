using ModuleContracts.GitWorkspaces;
using TodoGraph.Api.RepositoryReviews;

namespace TodoGraph.Api.FileComments;

internal static class TaskFileCommentLineValidator
{
    public static TaskFileCommentLineContext Read(GitDiffFile file, TaskFileCommentLine selector)
    {
        var line = ReviewLineValidator.Read(file, new(selector.Side, selector.Number));
        return new(line.Side, line.Number, line.Text);
    }
}
