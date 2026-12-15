using System.Globalization;
using System.Text.Json;

namespace TodoGraph.Application.GitLab;

public sealed record GitLabReviewSnapshot(
    GitLabMergeRequestSnapshot MergeRequest,
    IReadOnlyList<GitLabDiscussionSnapshot> Discussions)
{
    private static readonly string[] RootProperties = ["mergeRequest", "discussions"];
    private static readonly string[] MergeRequestProperties = ["url", "state", "approvalsRequired", "approvedBy"];
    private static readonly string[] ApprovedUserProperties = ["userId", "username", "name"];
    private static readonly string[] DiscussionProperties = ["id", "resolved", "notes"];
    private static readonly string[] NoteProperties = ["id", "authorUserId", "body", "createdAt"];

    public static GitLabReviewSnapshot Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        RequireObjectProperties(root, RootProperties, "snapshot");

        var mergeRequestElement = root.GetProperty("mergeRequest");
        RequireObjectProperties(mergeRequestElement, MergeRequestProperties, "mergeRequest");
        var mergeRequestUrl = RequiredString(mergeRequestElement, "url");
        if (!Uri.TryCreate(mergeRequestUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new JsonException("The merge request URL must be absolute HTTP(S).");

        var state = RequiredString(mergeRequestElement, "state") switch
        {
            "opened" => GitLabMergeRequestState.Opened,
            "merged" => GitLabMergeRequestState.Merged,
            "closed" => GitLabMergeRequestState.Closed,
            var value => throw new JsonException($"Unknown GitLab merge request state '{value}'."),
        };
        var approvalsRequired = RequiredNonNegativeInt32(mergeRequestElement, "approvalsRequired");
        var approvedBy = ReadApprovedUsers(mergeRequestElement.GetProperty("approvedBy"));
        var mergeRequest = new GitLabMergeRequestSnapshot(mergeRequestUrl, state, approvalsRequired, approvedBy);

        var discussionsElement = root.GetProperty("discussions");
        if (discussionsElement.ValueKind != JsonValueKind.Array)
            throw new JsonException("Discussions must be an array.");
        var discussionIds = new HashSet<string>(StringComparer.Ordinal);
        var noteIds = new HashSet<string>(StringComparer.Ordinal);
        var discussions = new List<GitLabDiscussionSnapshot>();
        foreach (var discussionElement in discussionsElement.EnumerateArray())
        {
            RequireObjectProperties(discussionElement, DiscussionProperties, "discussion");
            var discussionId = RequiredString(discussionElement, "id");
            if (!discussionIds.Add(discussionId))
                throw new JsonException($"Duplicate discussion ID '{discussionId}'.");

            var notesElement = discussionElement.GetProperty("notes");
            if (notesElement.ValueKind != JsonValueKind.Array)
                throw new JsonException("Discussion notes must be an array.");
            var notes = new List<GitLabReviewNoteSnapshot>();
            foreach (var noteElement in notesElement.EnumerateArray())
            {
                RequireObjectProperties(noteElement, NoteProperties, "note");
                var noteId = RequiredString(noteElement, "id");
                if (!noteIds.Add(noteId))
                    throw new JsonException($"Duplicate note ID '{noteId}'.");

                var authorId = RequiredPositiveInt64(noteElement, "authorUserId");
                var body = RequiredString(noteElement, "body");
                var createdAtText = RequiredString(noteElement, "createdAt");
                var hasExplicitOffset = createdAtText.EndsWith('Z') ||
                    (createdAtText.LastIndexOfAny(['+', '-']) > createdAtText.IndexOf('T', StringComparison.Ordinal));
                if (!hasExplicitOffset ||
                    !DateTimeOffset.TryParse(createdAtText, CultureInfo.InvariantCulture, DateTimeStyles.None, out var createdAt))
                    throw new JsonException("A note createdAt value must be an ISO-8601 timestamp with an offset.");
                notes.Add(new GitLabReviewNoteSnapshot(noteId, authorId, body, createdAt));
            }

            discussions.Add(new GitLabDiscussionSnapshot(
                discussionId,
                RequiredBoolean(discussionElement, "resolved"),
                notes));
        }

        return new GitLabReviewSnapshot(mergeRequest, discussions);
    }

    private static IReadOnlyList<GitLabReviewApprovedUser> ReadApprovedUsers(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array)
            throw new JsonException("approvedBy must be an array.");

        var ids = new HashSet<long>();
        var users = new List<GitLabReviewApprovedUser>();
        foreach (var user in value.EnumerateArray())
        {
            RequireObjectProperties(user, ApprovedUserProperties, "approved user");
            var id = RequiredPositiveInt64(user, "userId");
            if (!ids.Add(id)) throw new JsonException($"Duplicate approved user ID '{id}'.");
            users.Add(new GitLabReviewApprovedUser(
                id,
                RequiredString(user, "username"),
                RequiredString(user, "name")));
        }

        return users;
    }

    private static void RequireObjectProperties(JsonElement value, IReadOnlyCollection<string> expected, string label)
    {
        if (value.ValueKind != JsonValueKind.Object)
            throw new JsonException($"The {label} must be an object.");
        var properties = value.EnumerateObject().Select(property => property.Name).ToArray();
        if (properties.Length != expected.Count || properties.Any(property => !expected.Contains(property, StringComparer.Ordinal)))
            throw new JsonException($"The {label} must contain exactly: {string.Join(", ", expected)}.");
    }

    private static string RequiredString(JsonElement value, string propertyName)
    {
        var property = value.GetProperty(propertyName);
        if (property.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(property.GetString()))
            throw new JsonException($"{propertyName} must be a non-empty string.");
        return property.GetString()!;
    }

    private static long RequiredPositiveInt64(JsonElement value, string propertyName)
    {
        if (!value.GetProperty(propertyName).TryGetInt64(out var result) || result <= 0)
            throw new JsonException($"{propertyName} must be a positive integer.");
        return result;
    }

    private static int RequiredNonNegativeInt32(JsonElement value, string propertyName)
    {
        if (!value.GetProperty(propertyName).TryGetInt32(out var result) || result < 0)
            throw new JsonException($"{propertyName} must be a non-negative integer.");
        return result;
    }

    private static bool RequiredBoolean(JsonElement value, string propertyName)
    {
        var property = value.GetProperty(propertyName);
        return property.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => throw new JsonException($"{propertyName} must be a boolean."),
        };
    }
}

public sealed record GitLabMergeRequestSnapshot(
    string Url,
    GitLabMergeRequestState State,
    int ApprovalsRequired,
    IReadOnlyList<GitLabReviewApprovedUser> ApprovedBy);

public sealed record GitLabReviewApprovedUser(long UserId, string Username, string Name);

public sealed record GitLabDiscussionSnapshot(
    string Id,
    bool Resolved,
    IReadOnlyList<GitLabReviewNoteSnapshot> Notes);

public sealed record GitLabReviewNoteSnapshot(
    string Id,
    long AuthorUserId,
    string Body,
    DateTimeOffset CreatedAt);
