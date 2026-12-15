namespace TodoGraph.Application.Projects.Commands;

public sealed record UpdateProjectTaskDescriptionCommand(Guid ProjectId, Guid TaskId, string Description)
{
    public IReadOnlyList<CreateProjectTaskImage> AdditionalImages { get; init; } = [];
}
