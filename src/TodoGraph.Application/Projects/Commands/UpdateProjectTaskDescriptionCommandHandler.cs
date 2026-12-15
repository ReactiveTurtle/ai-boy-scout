using TodoGraph.Application.Processes;
using TodoGraph.Domain.Projects;

namespace TodoGraph.Application.Projects.Commands;

public sealed class UpdateProjectTaskDescriptionCommandHandler(
    IProjectRepository projects,
    IProcessRunRepository processRuns)
{
    public async Task<ProjectTaskDto?> Handle(UpdateProjectTaskDescriptionCommand command, CancellationToken cancellationToken)
    {
        var project = await projects.GetByIdAsync(command.ProjectId, cancellationToken);
        var task = project?.Tasks.SingleOrDefault(item => item.Id == command.TaskId);
        if (project is null || task is null) return null;

        var run = await processRuns.GetForProjectTaskAsync(task.Id, cancellationToken);
        if (run is not null) task.RestoreProcessRun(run);
        task.UpdateDescription(command.Description, command.AdditionalImages.Select(image =>
            ProjectTaskImage.Create(image.FileName, image.ContentType, image.Content)).ToArray());
        await projects.SaveChangesAsync(cancellationToken);
        return ProjectTaskDto.From(project.Id, task);
    }
}
