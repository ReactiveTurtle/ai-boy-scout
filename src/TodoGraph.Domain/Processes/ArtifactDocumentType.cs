using System.Text.Json.Serialization;

namespace TodoGraph.Domain.Processes;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ArtifactDocumentType { Requirements, EngineeringDecisions, Supporting, ReviewFeedback, ReviewResolution }

public sealed record MarkdownCommentAnchor(int StartLine, int EndLine, string QuotedText)
{
    public static string[] Lines(string markdown) => markdown.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
    public static MarkdownCommentAnchor Validate(string markdown, MarkdownCommentAnchor anchor)
    {
        ArgumentNullException.ThrowIfNull(anchor.QuotedText);
        var lines = Lines(markdown);
        if (anchor.StartLine < 1 || anchor.EndLine < anchor.StartLine || anchor.EndLine > lines.Length)
            throw new ArgumentException("The selected Markdown line range is invalid.");
        var quote = string.Join('\n', lines[(anchor.StartLine - 1)..anchor.EndLine]);
        if (anchor.QuotedText != quote) throw new InvalidOperationException("The quoted lines do not match this document edition. Reload the document.");
        return new MarkdownCommentAnchor(anchor.StartLine, anchor.EndLine, quote);
    }
}
