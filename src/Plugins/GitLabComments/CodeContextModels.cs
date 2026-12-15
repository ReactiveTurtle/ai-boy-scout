namespace TodoGraph.GitLabCommentsPlugin;

public sealed record CodeFileEvidence(string State, string Path, string Revision, string? ContentHash,
    int? FirstLine, string? Excerpt, string? Warning, string DifferenceState = "NotCompared", string? Difference = null);
public sealed record CodeAnchorEvidence(IReadOnlyList<long> NoteIds, string Side,
    CodeFileEvidence Commented, CodeFileEvidence OriginalResult, CodeFileEvidence Published,
    CodeFileEvidence LocalHead, CodeFileEvidence Index, CodeFileEvidence Working, ReviewDiff? OriginalDiff);
public sealed record DiscussionCodeContext(string DiscussionId, string Version, string Binding, string Directory,
    string WorktreeRevision, string WorktreeToken, DateTimeOffset ObservedAt, IReadOnlyList<CodeAnchorEvidence> Anchors, string? Warning);
public sealed record CodeContextView(DiscussionCodeContext Snapshot, bool? IsCurrent, string? Warning);
[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record CodeContextRequest(string Directory, string ExpectedWorktreeRevision, string DiscussionId,
    string ExpectedVersion, string ExpectedBinding);

internal sealed record CodeText(string State, string Path, string Revision, string? Text, string? Warning)
{
    public const int MaxBytes = 256 * 1024;
    public const int MaxLines = 10000;
    internal static readonly System.Text.UTF8Encoding Utf8 = new(false, true);
    public string? Hash => Text is null ? null : TodoGraph.PluginSupport.PluginGit.Digest(Normalized!);
    public string? Normalized => Text?.Replace("\r\n", "\n");
    public static bool SafePath(string? path) => !string.IsNullOrWhiteSpace(path) && path.Length < 4096 &&
        !System.IO.Path.IsPathFullyQualified(path) && !path.Contains('\\') && !path.Any(char.IsControl) && !path.Contains(':') &&
        !path.Split('/').Any(part => part is "" or "." or ".." || part.Equals(".git", StringComparison.OrdinalIgnoreCase));
    public static bool Sha(string? sha) => sha is { Length: 40 or 64 } && sha.All(Uri.IsHexDigit);
    public static CodeText Ready(string path, string revision, string text)
    {
        if (Utf8.GetByteCount(text) > MaxBytes || text.Contains('\0') || text.Count(c => c == '\n') > MaxLines)
            return Unknown(path, revision, "Файл бинарный либо превышает лимит 256 КиБ/10000 строк; неполные данные не используются.");
        return new("Ready", path, revision, text, null);
    }
    public static CodeText Unknown(string path, string revision, string reason) => new("Unknown", path, revision, null, reason);
}
