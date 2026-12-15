namespace TodoGraph.Api.Applications;

public sealed class ApplicationInstancesRunningException(Guid projectId) : InvalidOperationException(StopRequiredMessage)
{
    public const string StopRequiredMessage = "Перед изменением скриптов остановите экземпляры приложения этого проекта.";
    public Guid ProjectId { get; } = projectId;
}

public sealed record ApplicationRunningInstance(Guid TaskId, string WorktreePath, string[] Services);
