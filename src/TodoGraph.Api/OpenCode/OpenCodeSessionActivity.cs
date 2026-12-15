using System.Text.Json;

namespace TodoGraph.Api.OpenCode;

public sealed record OpenCodeActivityPreview(string Text, bool IsTruncated);
public sealed record OpenCodeToolActivity(string Name, string Status, string? Title, OpenCodeActivityPreview? Output);
public sealed record OpenCodeSessionActivity(OpenCodeActivityPreview? Reasoning, OpenCodeActivityPreview? Output, OpenCodeToolActivity? Tool, IReadOnlyList<OpenCodeActivityPreview> Recent)
{
    private const int PreviewLength = 8000;

    public static OpenCodeSessionActivity FromMessages(JsonElement messages)
    {
        OpenCodeActivityPreview? reasoning = null;
        OpenCodeActivityPreview? output = null;
        OpenCodeToolActivity? tool = null;
        var recent = new List<OpenCodeActivityPreview>(3);
        if (messages.ValueKind != JsonValueKind.Array)
            throw new JsonException("Expected OpenCode session messages.");

        // OpenCode returns messages in chronological order. A resumed prompt starts a new turn.
        foreach (var message in messages.EnumerateArray())
        {
            if (!message.TryGetProperty("info", out var info)) continue;
            var role = Text(info, "role");
            if (role == "user")
            {
                reasoning = null;
                output = null;
                tool = null;
                recent.Clear();
                continue;
            }
            if (role != "assistant" || !message.TryGetProperty("parts", out var parts) || parts.ValueKind != JsonValueKind.Array)
                continue;

            foreach (var part in parts.EnumerateArray())
            {
                OpenCodeActivityPreview? preview = null;
                switch (Text(part, "type"))
                {
                    case "reasoning":
                        if (Preview(Text(part, "text")) is { } thought) preview = reasoning = thought;
                        break;
                    case "text":
                        // Synthetic context is not agent output.
                        if (part.TryGetProperty("synthetic", out var synthetic) && synthetic.ValueKind == JsonValueKind.True) break;
                        if (Preview(Text(part, "text")) is { } text) preview = output = text;
                        break;
                    case "tool" when part.TryGetProperty("state", out var state):
                        var status = Text(state, "status") ?? "pending";
                        tool = new OpenCodeToolActivity(Text(part, "tool") ?? "tool", status,
                            Preview(Text(state, "title"))?.Text,
                            Preview(status == "error" ? Text(state, "error") : Text(state, "output")));
                        preview = tool.Output ?? new OpenCodeActivityPreview(tool.Title ?? tool.Name, false);
                        break;
                }
                if (preview is not null)
                {
                    if (recent.Count == 3) recent.RemoveAt(0);
                    recent.Add(preview);
                }
            }
        }
        return new(reasoning, output, tool, recent);
    }

    private static string? Text(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() : null;

    private static OpenCodeActivityPreview? Preview(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (text.Length <= PreviewLength) return new(text, false);
        var start = text.Length - PreviewLength;
        if (char.IsLowSurrogate(text[start])) start++;
        return new(text[start..], true);
    }
}

public sealed record ProcessRunAgentActivity(Guid RunId, Guid? StageExecutionId, OpenCodeSessionActivity? Activity);
