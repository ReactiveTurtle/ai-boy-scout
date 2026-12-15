using System.Text.Json;
using System.Text.Json.Serialization;

namespace TodoGraph.Domain.Processes;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ReviewCommentOutcome { Planned, Addressed, Rejected, NeedsClarification }
public sealed record ReviewCommentResponse(Guid CommentId, ReviewCommentOutcome Outcome, string Explanation, string Evidence, string Prevention);
public sealed record ReviewArtifactDetails(IReadOnlyList<Guid> CommentIds, IReadOnlyList<ReviewCommentResponse> Responses)
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public string ToJson() => JsonSerializer.Serialize(this, Options);
    public static ReviewArtifactDetails? FromJson(string? value) => value is null ? null : JsonSerializer.Deserialize<ReviewArtifactDetails>(value, Options);
    public ReviewArtifactDetails CopyValidated()
    {
        if (CommentIds is null || Responses is null || CommentIds.Count == 0 || CommentIds.Any(id => id == Guid.Empty) || CommentIds.Distinct().Count() != CommentIds.Count)
            throw new ArgumentException("A review artifact needs unique submitted comment IDs.");
        foreach (var response in Responses)
            if (response is null || !CommentIds.Contains(response.CommentId) || !Enum.IsDefined(response.Outcome) ||
                string.IsNullOrWhiteSpace(response.Explanation) || string.IsNullOrWhiteSpace(response.Evidence) || string.IsNullOrWhiteSpace(response.Prevention))
                throw new ArgumentException("Each review response needs its comment ID, outcome, explanation, evidence and prevention.");
        if (Responses.Select(item => item.CommentId).Distinct().Count() != Responses.Count)
            throw new ArgumentException("A review artifact cannot answer one comment twice.");
        return new(Array.AsReadOnly(CommentIds.ToArray()), Array.AsReadOnly(Responses.ToArray()));
    }
}
