namespace TodoGraph.Application.Projects.Commands;

public sealed record CreateProjectTaskCommand(
    Guid ProjectId,
    string Description,
    IReadOnlyList<CreateProjectTaskImage> Images);

public sealed record CreateProjectTaskImage(string FileName, string ContentType, byte[] Content);
