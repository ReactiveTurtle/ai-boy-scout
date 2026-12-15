using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using ModuleContracts.GitWorkspaces;

namespace ModuleContracts.Plugins;

/// <summary>Existing host review store/queue. Consumers never write its database or grant reviewer edit rights.</summary>
public interface IRepositoryCommentReviews
{
    Task<JsonObject> StartAsync(Guid projectId, Guid commentId, StartCommentReview request, CancellationToken token);
    Task<string> DirectoryAsync(Guid projectId, Guid commentId, CancellationToken token);
    Task<CommentReviewProposal> CaptureAsync(Guid projectId, Guid commentId, long expectedRevision, long replySequence, bool requireCurrentVersion, CancellationToken token);
}

public sealed record StartCommentReview(Guid RequestId, long ExpectedRevision, string Model, string? Variant = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ConversationJson = null);
public sealed record CommentReviewProposal(Guid CommentId, long Revision, long ReplySequence, string Directory, string ContextJson,
    string Proposal, string Comparison, string? FileId, GitDiffVersion? FileVersion);
