namespace TodoGraph.Application.Projects.Queries;

public sealed class ListArchivedProjectTasksQueryHandler(IProjectRepository projects)
{
    public async Task<IReadOnlyList<ProjectTaskDto>?> Handle(
        ListArchivedProjectTasksQuery query,
        CancellationToken cancellationToken)
    {
        var tasks = await projects.ListTasksAsync(query.ProjectId, cancellationToken);
        return tasks?.Where(task => task.IsArchived).OrderByDescending(task => task.UpdatedAt).ThenBy(task => task.Id)
            .Select(task => ProjectTaskDto.From(query.ProjectId, task)).ToArray();
    }
}
