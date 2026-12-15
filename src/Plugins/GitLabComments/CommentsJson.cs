using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;

namespace TodoGraph.GitLabCommentsPlugin;

internal static class CommentsJson
{
    internal static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web) { TypeInfoResolver = CommentsJsonContext.Default };
    internal static readonly JsonSerializerOptions General = new() { TypeInfoResolver = CommentsJsonContext.Default };
    internal static JsonNode? Node<T>(T value) => JsonSerializer.SerializeToNode(value, Options);
    internal static IResult Result<T>(T value) => Results.Json(value, Options);
    internal static async Task<IResult> ResultAsync<T>(Task<T> value) => Result(await value);
}
internal sealed record BindingFingerprint(string Url, long ProjectId, long Iid, string SourceBranch, string TargetBranch, string HeadSha, string State);
internal sealed record NoteFingerprint(long Id, long AuthorId, string Author, string Body, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, JsonElement? Position);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(JsonObject))]
[JsonSerializable(typeof(JsonElement))]
[JsonSerializable(typeof(BindingFingerprint))]
[JsonSerializable(typeof(NoteFingerprint[]))]
[JsonSerializable(typeof(Subscription))]
[JsonSerializable(typeof(SubscriptionView))]
[JsonSerializable(typeof(IEnumerable<SubscriptionView>))]
[JsonSerializable(typeof(SubscriptionView[]))]
[JsonSerializable(typeof(SubscribeRequest))]
[JsonSerializable(typeof(MarkRequest))]
[JsonSerializable(typeof(TrackingRequest))]
[JsonSerializable(typeof(LocalMark))]
[JsonSerializable(typeof(ReviewSnapshot))]
[JsonSerializable(typeof(Discussion))]
[JsonSerializable(typeof(ReviewDiff))]
[JsonSerializable(typeof(CodeContextRequest))]
[JsonSerializable(typeof(CodeContextView))]
[JsonSerializable(typeof(DiscussionCodeContext))]
[JsonSerializable(typeof(WorktreeMrBinding))]
[JsonSerializable(typeof(WorktreeMrView))]
[JsonSerializable(typeof(MrSearchView))]
[JsonSerializable(typeof(GitLabAccountView))]
[JsonSerializable(typeof(ReviewRequest))]
[JsonSerializable(typeof(ReviewJobView))]
[JsonSerializable(typeof(ReviewAnswer))]
[JsonSerializable(typeof(ReviewFixRequest))]
[JsonSerializable(typeof(ReviewFixControl))]
[JsonSerializable(typeof(ReviewFixEntry[]))]
[JsonSerializable(typeof(IReadOnlyList<ReviewFixEntry>))]
[JsonSerializable(typeof(AcceptedReviewProposal))]
[JsonSerializable(typeof(ReplyRequest))]
[JsonSerializable(typeof(ReplyReceipt))]
[JsonSerializable(typeof(ReplyAcknowledgement))]
[JsonSerializable(typeof(NoteDeleteRequest))]
[JsonSerializable(typeof(NoteDeleteReceipt))]
[JsonSerializable(typeof(NoteDeleteAcknowledgement))]
[JsonSerializable(typeof(ResolutionRequest))]
[JsonSerializable(typeof(ResolutionReceipt))]
[JsonSerializable(typeof(ResolutionControl))]
[JsonSerializable(typeof(BatchPreviewRequest))]
[JsonSerializable(typeof(BatchControlRequest))]
[JsonSerializable(typeof(ReviewBatch))]
internal partial class CommentsJsonContext : JsonSerializerContext;
