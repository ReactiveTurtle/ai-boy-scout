using TodoGraph.Domain.Projects;

namespace TodoGraph.Application.Projects;

public sealed record ProjectTaskDto(
    Guid Id,
    Guid ProjectId,
    string? Title,
    string Description,
    string InitialDescription,
    string? TaskNumber,
    string? ParentBranch,
    string? WorktreePath,
    string? WorktreeBranch,
    string? GitLabMergeRequestUrl,
    bool IsArchived,
    IReadOnlyList<ProjectTaskImageDto> Images)
{
    public DateTimeOffset? UpdatedAt { get; init; }
    public static ProjectTaskDto From(Guid projectId, ProjectTask task) =>
        new(
            task.Id,
            projectId,
            task.Title,
            task.Description,
            task.InitialDescription,
            task.TaskNumber,
            task.ParentBranch,
            task.WorktreePath,
            task.WorktreeBranch,
            task.GitLabMergeRequestUrl,
            task.IsArchived,
            task.Images.Select(image => new ProjectTaskImageDto(image.Id, image.FileName, image.ContentType) { Role = image.Role }).ToArray()) { UpdatedAt = task.UpdatedAt };
}

public sealed record ProjectTaskImageDto(Guid Id, string FileName, string ContentType)
{
    public TodoGraph.Domain.Processes.ArtifactRole? Role { get; init; }
}
