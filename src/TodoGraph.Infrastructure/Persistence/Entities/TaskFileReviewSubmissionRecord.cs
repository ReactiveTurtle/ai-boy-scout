namespace TodoGraph.Infrastructure.Persistence.Entities;

// Task-owned receipt: replacing a process never permits replaying its original user action.
public sealed class TaskFileReviewSubmissionRecord
{
    public Guid TaskId { get; set; }
    public Guid RequestId { get; set; }
    public Guid ProjectId { get; set; }
    public Guid RunId { get; set; }
    public Guid StageExecutionId { get; set; }
    public Guid InteractionId { get; set; }
    public Guid FeedbackArtifactId { get; set; }
    public string RequestJson { get; set; } = "";
    public DateTimeOffset SubmittedAt { get; set; }
}
