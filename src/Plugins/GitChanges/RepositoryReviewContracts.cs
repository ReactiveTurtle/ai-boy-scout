using System.Text.Json;
using System.Text.Json.Serialization;
using ModuleContracts.GitWorkspaces;

namespace TodoGraph.GitChangesPlugin;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record ReviewLine(string Side, int Number, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? EndNumber = null);
public sealed record ReviewLineContext(string Side, int Number, string Text, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? EndNumber = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AddRepositoryComment(Guid RequestId, string Directory, string Comparison, string FileId, GitDiffVersion ExpectedVersion, string Text, ReviewLine? Line = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ContextLines = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DecideRepositoryComment(Guid RequestId, long ExpectedRevision, bool Resolved);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record StartRepositoryReview(Guid RequestId, string Directory, string Model, string? Variant = null);
public sealed record RepositoryReviewTarget(DateTimeOffset ObservedAt, string Comparison, string BaseRef, string? BaseCommit, GitDiffVersion SnapshotVersion,
    string FileId, string Path, string? OldPath, string Status, string Source, string FileKind, string? Limitation, GitDiffVersion FileVersion, ReviewLineContext? Line);
public sealed record RepositoryCommentReply(long Sequence, Guid JobId, Guid CommentId, string Status, string? Reply, string? Error, Guid? ChatId, DateTimeOffset? CompletedAt);
public sealed record RepositoryCommentView(Guid Id, string Text, DateTimeOffset CreatedAt, bool Resolved, long Revision,
    RepositoryReviewTarget Target, RepositoryCommentReply? LatestReply);
public sealed record RepositoryCommentDetail(RepositoryCommentView Comment, string? Patch);
public sealed record RepositoryCommentFileSummary(string Path, int TotalCount, int OpenCount);
public sealed record RepositoryCommentFilePage(IReadOnlyList<RepositoryCommentView> Items, long? NextBefore, int TotalCount);
public sealed record RepositoryReviewState(IReadOnlyList<RepositoryCommentView> Items, long? NextBefore, int OpenCount, int TotalCount,
    RepositoryReviewJobView? ActiveJob, RepositoryReviewJobView? LatestJob);
public sealed record RepositoryReviewReceipt(Guid JobId, Guid RequestId, IReadOnlyList<Guid> CommentIds, DateTimeOffset CreatedAt);
public sealed record RepositoryReviewJobView(Guid Id, string Status, string Model, DateTimeOffset CreatedAt, DateTimeOffset? CompletedAt,
    int Total, int Completed, int Failed, int NeedsAttention);
public sealed record RepositoryReplyPage(IReadOnlyList<RepositoryCommentReply> Items, long? NextBefore);
public sealed record RepositoryDecisionReceipt(Guid CommentId, Guid RequestId, bool Resolved, long Revision);
public sealed record RepositoryReviewAnswer(Guid CommentId, string Outcome, string Reply);

internal static class ReviewJson
{
    internal static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
        { TypeInfoResolver = RepositoryReviewJsonContext.Default, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };
    internal static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);
    internal static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json, Options) ?? throw new InvalidOperationException("Сохранённые данные ревью недоступны.");
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(AddRepositoryComment))]
[JsonSerializable(typeof(DecideRepositoryComment))]
[JsonSerializable(typeof(StartRepositoryReview))]
[JsonSerializable(typeof(RepositoryReviewTarget))]
[JsonSerializable(typeof(RepositoryReviewState))]
[JsonSerializable(typeof(RepositoryCommentDetail))]
[JsonSerializable(typeof(RepositoryCommentFileSummary[]))]
[JsonSerializable(typeof(RepositoryCommentFilePage))]
[JsonSerializable(typeof(RepositoryReplyPage))]
[JsonSerializable(typeof(RepositoryDecisionReceipt))]
[JsonSerializable(typeof(RepositoryReviewReceipt))]
[JsonSerializable(typeof(RepositoryReviewAnswer))]
[JsonSerializable(typeof(SelectedReviewRequest))]
[JsonSerializable(typeof(ReviewInput))]
[JsonSerializable(typeof(ReviewMigrationData))]
[JsonSerializable(typeof(GitDiffVersion))]
[JsonSerializable(typeof(System.Text.Json.Nodes.JsonObject))]
internal partial class RepositoryReviewJsonContext : JsonSerializerContext;
