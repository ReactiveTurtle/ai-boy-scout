namespace TodoGraph.Application.Projects.Commands;

public sealed record SetProjectTaskArchiveCommand(Guid ProjectId, Guid TaskId, bool IsArchived);
