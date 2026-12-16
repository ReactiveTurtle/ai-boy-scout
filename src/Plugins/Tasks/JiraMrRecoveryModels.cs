using System.Text.Json.Serialization;

namespace TodoGraph.TasksPlugin;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record JiraMrReadTarget(string Stage, string? Url = null, string? Directory = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
internal sealed record StartJiraMrRecovery(Guid RequestId, int ExpectedRevision, JiraMrReadTarget Target);
internal sealed record JiraMrRecovery(Guid RequestId, Guid ProjectId, string IssueId, string IssueKey,
    JiraAccount Account, int ExpectedRevision, JiraMrReadTarget Target, string Digest, string State,
    string Message, MonitorProblem? Problem, DateTimeOffset CreatedAt, DateTimeOffset NextAt, SearchReplyIntent? ReplyIntent = null, bool ReplyObserved = false);
internal sealed record JiraMrRecoveryStatus(Guid RequestId, Guid ProjectId, string IssueId, int ExpectedRevision,
    JiraMrReadTarget Target, string State, string Message, MonitorProblemView? Problem, bool ReplyPending = false);
internal sealed record JiraMrRecoveryView(JiraMrRecoveryStatus? Recovery);
