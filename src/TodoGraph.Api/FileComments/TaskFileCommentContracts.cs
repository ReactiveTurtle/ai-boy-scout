using System.Text.Json.Serialization;
using ModuleContracts.GitWorkspaces;

namespace TodoGraph.Api.FileComments;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record SubmitTaskFileComment(Guid RequestId, Guid? ExpectedRunId, string FileId,
    GitDiffVersion ExpectedVersion, string Text, TaskFileCommentLine? Line = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record TaskFileCommentLine(string Side, int Number);
public sealed record TaskFileCommentLineContext(string Side, int Number, string Text);

// Historical context, not a claim that this version is still current or that the result is approved.
public sealed record TaskFileCommentTarget(Guid? RunId, DateTimeOffset ObservedAt, string BaseRef, string BaseCommit,
    GitDiffVersion SnapshotVersion, string FileId, string Path, string? OldPath, string Status, string Source,
    string FileKind, string? Limitation, GitDiffVersion FileVersion, TaskFileCommentLineContext? Line = null);

public sealed record TaskFileCommentView(Guid Id, string Text, DateTimeOffset CreatedAt, TaskFileCommentTarget Target);
public sealed record TaskFileCommentDetail(Guid Id, string Text, DateTimeOffset CreatedAt, TaskFileCommentTarget Target, string? Patch);
public sealed record TaskFileCommentPage(IReadOnlyList<TaskFileCommentView> Items, long? NextBefore);
