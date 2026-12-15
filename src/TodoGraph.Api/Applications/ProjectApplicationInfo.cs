namespace TodoGraph.Api.Applications;

public sealed record ProjectApplicationInfo(Guid ProjectId, string ProjectName, ApplicationProfile Profile,
    string ProfileUrl, string Instructions, ProjectApplicationTaskAccess[] Tasks, ProjectApplicationHandle? LaunchHandle);

public sealed record ProjectApplicationTaskAccess(Guid TaskId, string TaskLabel, string? WorktreePath,
    bool IsArchived, string StatusUrl, string StartUrl, string StopUrl);
