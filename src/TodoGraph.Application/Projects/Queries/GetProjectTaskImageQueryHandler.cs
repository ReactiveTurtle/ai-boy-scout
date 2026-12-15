namespace TodoGraph.Application.Projects.Queries;

public sealed record ProjectTaskImageContentDto(string FileName, string ContentType, byte[] Content);

public sealed class GetProjectTaskImageQueryHandler(IProjectRepository projects)
{
    public async Task<ProjectTaskImageContentDto?> Handle(
        Guid projectId,
        Guid taskId,
        Guid imageId,
        CancellationToken cancellationToken)
    {
        var project = await projects.GetByIdAsync(projectId, cancellationToken);
        var task = project?.Tasks.SingleOrDefault(item => item.Id == taskId);
        var image = task?.Images.SingleOrDefault(item => item.Id == imageId);
        return image is null ? null : new ProjectTaskImageContentDto(image.FileName, image.ContentType, image.Content);
    }
}
