namespace TodoGraph.Application.Projects.Commands;

public sealed class SetProjectTaskArchiveCommandHandler(IProjectRepository projects)
{
    public async Task<ProjectTaskDto?> Handle(SetProjectTaskArchiveCommand command, CancellationToken cancellationToken)
    {
        var project = await projects.GetByIdAsync(command.ProjectId, cancellationToken);
        var task = project?.Tasks.SingleOrDefault(item => item.Id == command.TaskId);
        if (project is null || task is null) return null;

        if (command.IsArchived) task.Archive();
        else task.RestoreFromArchive();
        await projects.SaveChangesAsync(cancellationToken);
        return ProjectTaskDto.From(project.Id, task);
    }
}
