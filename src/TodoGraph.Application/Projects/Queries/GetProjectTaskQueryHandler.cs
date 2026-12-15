namespace TodoGraph.Application.Projects.Queries;

public sealed class GetProjectTaskQueryHandler(IProjectRepository projects)
{
    public async Task<ProjectTaskDto?> Handle(Guid projectId, Guid taskId, CancellationToken cancellationToken)
    {
        var project = await projects.GetByIdAsync(projectId, cancellationToken);
        var task = project?.Tasks.SingleOrDefault(item => item.Id == taskId);
        return project is null || task is null ? null : ProjectTaskDto.From(project.Id, task);
    }
}
