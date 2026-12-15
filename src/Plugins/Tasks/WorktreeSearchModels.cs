using System.Text.Json.Serialization;

namespace TodoGraph.TasksPlugin;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record StartWorktreeSearch(Guid RequestId, int ExpectedRevision, string Model, string? Variant);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SearchCommand(Guid RequestId, string Action);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record SearchReply(Guid RequestId, long DecisionId, string OptionId);
internal sealed record SearchContext(string Key, string Title, IReadOnlyList<SearchTree> Worktrees);
internal sealed record SearchTree(int Id, string Directory, string? Branch);
internal sealed record SearchCandidate(string Directory, string? Branch, string Reason);
internal sealed record SearchReplyIntent(Guid RequestId, long DecisionId, string OptionId, string Digest);
internal sealed record WorktreeSearch(Guid RequestId, Guid ProjectId, string IssueId, string Key, string Title,
    string AccountKey, string BaseUrl, int ExpectedRevision, string Directory, string Model, string? Variant,
    string Digest, DateTimeOffset CreatedAt, string State = "Queued", string? Message = null,
    string? PluginId = null, DateTimeOffset? CatalogAt = null, IReadOnlyList<SearchTree>? Trees = null,
    Guid? ChatId = null, bool ChatCreationStarted = false, bool InputStarted = false,
    IReadOnlyList<SearchCandidate>? Candidates = null, MonitorProblem? Problem = null, DateTimeOffset? CheckedAt = null, SearchReplyIntent? ReplyIntent = null);
internal sealed record WorktreeSearchStatus(Guid RequestId, Guid ProjectId, string IssueId, int ExpectedRevision,
    string State, string? Message, string Model, string? Variant, string? PluginId, DateTimeOffset? CatalogAt,
    IReadOnlyList<SearchCandidate> Candidates, MonitorProblemView? Problem);
internal sealed record WorktreeSearchView(WorktreeSearchStatus? Search);
// Board-owned progress only. Candidate paths/context/chat identity stay behind the
// original project-addressed search read; page polling never queries other owners.
internal sealed record WorktreeSearchSummary(Guid RequestId, Guid ProjectId, string IssueId, string State,
    string? Message, int CandidateCount, MonitorProblemView? Problem);
