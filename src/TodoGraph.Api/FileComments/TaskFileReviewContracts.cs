using System.Text.Json.Serialization;

namespace TodoGraph.Api.FileComments;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SubmitTaskFileReview(Guid RequestId, Guid ExpectedRunId, Guid StageExecutionId,
    Guid InteractionId, IReadOnlyList<Guid> CommentIds);

// Immutable submission acknowledgement, not an acknowledgement of agent delivery, completion or approval.
public sealed record TaskFileReviewReceipt(Guid RequestId, Guid RunId, Guid StageExecutionId, Guid InteractionId,
    Guid FeedbackArtifactId, IReadOnlyList<Guid> CommentIds, DateTimeOffset SubmittedAt);
