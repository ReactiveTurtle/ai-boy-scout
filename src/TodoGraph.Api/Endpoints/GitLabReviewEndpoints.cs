using TodoGraph.Application.GitLab;

namespace TodoGraph.Api.Endpoints;

public static class GitLabReviewEndpoints
{
    public static IEndpointRouteBuilder MapGitLabReviewEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGet("/api/projects/{projectId:guid}/tasks/{taskId:guid}/gitlab-review", async Task<IResult> (
            Guid projectId,
            Guid taskId,
            GitLabReviewHandler handler,
            CancellationToken cancellationToken) =>
        {
            var review = await handler.GetAsync(projectId, taskId, cancellationToken);
            return review is null ? Results.NoContent() : Results.Ok(review);
        });

        return endpoints;
    }
}
