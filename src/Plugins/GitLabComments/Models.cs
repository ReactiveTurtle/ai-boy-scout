using System.Text.Json;
using System.Text.Json.Serialization;

namespace TodoGraph.GitLabCommentsPlugin;

public sealed record ReviewNote(long Id, long AuthorId, string Author, string Body, DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt, bool Resolvable, bool? Resolved, JsonElement? Position);
public sealed record Discussion(string Id, string Version, bool? Resolved, IReadOnlyList<ReviewNote> Notes);
public sealed record ReviewSnapshot(string Url, long ProjectId, long Iid, string Title, string State,
    string SourceBranch, string TargetBranch, string HeadSha, DateTimeOffset CapturedAt, IReadOnlyList<Discussion> Discussions);
public sealed record LocalMark(string State, string Version, DateTimeOffset At, string Source = "Unknown", string? Reason = null,
    Guid? ReviewId = null, string? Binding = null, string? Revision = null);
public sealed record Subscription(Guid Id, Guid ProjectId, string Url, bool Enabled, DateTimeOffset? AttemptedAt,
    DateTimeOffset? SynchronizedAt, string? Error, IReadOnlyList<ReviewSnapshot> History, Dictionary<string, LocalMark> Marks,
    IReadOnlyList<ReviewJob>? Reviews = null, IReadOnlyList<ReplyReceipt>? Replies = null, IReadOnlyList<NoteDeleteReceipt>? Deletions = null,
    IReadOnlyDictionary<string, DiscussionCodeContext>? CodeContexts = null, IReadOnlyList<ResolutionReceipt>? Resolutions = null,
    IReadOnlyDictionary<string, CodeRefreshState>? CodeRefresh = null, IReadOnlyList<ReviewBatch>? Batches = null);
public sealed record SubscriptionView(Guid Id, Guid ProjectId, string Url, bool Enabled, DateTimeOffset? AttemptedAt,
    DateTimeOffset? SynchronizedAt, string? Error, ReviewSnapshot? Snapshot, IReadOnlyDictionary<string, LocalMark> Marks, int HistoryCount,
    string? ReviewBinding, IReadOnlyList<ReviewJobView> Reviews)
{
    public IReadOnlyList<ReplyReceipt> Replies { get; init; } = [];
    public IReadOnlyList<NoteDeleteReceipt> Deletions { get; init; } = [];
    public IReadOnlyList<ResolutionReceipt> Resolutions { get; init; } = [];
    public IReadOnlyDictionary<string, CodeContextView> CodeContexts { get; init; } = new Dictionary<string, CodeContextView>();
    public IReadOnlyDictionary<string, CodeRefreshState> CodeRefresh { get; init; } = new Dictionary<string, CodeRefreshState>();
    public IReadOnlyList<ReviewBatch> Batches { get; init; } = [];
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SubscribeRequest(string MergeRequestUrl, string? Directory = null, string? ExpectedWorktreeToken = null, string? ExpectedWorktreeRevision = null, MrDiscovery? Discovery = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MrDiscovery(long ProjectId, string ConnectionRevision, IReadOnlyList<string> Projects);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MarkRequest(string DiscussionId, string ExpectedVersion, string State, string? ExpectedBinding = null, string? ExpectedMarkRevision = null, Guid? RequestId = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TrackingRequest(bool Enabled);
