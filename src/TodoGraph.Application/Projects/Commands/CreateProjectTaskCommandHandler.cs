using TodoGraph.Domain.Projects;

namespace TodoGraph.Application.Projects.Commands;

public sealed class CreateProjectTaskCommandHandler(IProjectRepository projects)
{
    public async Task<ProjectTaskDto?> Handle(CreateProjectTaskCommand command, CancellationToken cancellationToken)
    {
        var project = await projects.GetByIdAsync(command.ProjectId, cancellationToken);
        if (project is null) return null;

        ArgumentNullException.ThrowIfNull(command.Images);
        var images = command.Images
            .Select(image => ProjectTaskImage.Create(image.FileName, image.ContentType, image.Content))
            .ToArray();
        var task = project.CreateTask(command.Description, images);
        await projects.SaveChangesAsync(cancellationToken);
        return ProjectTaskDto.From(project.Id, task);
    }
}
