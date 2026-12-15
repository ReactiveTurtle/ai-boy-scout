using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TodoGraph.Api.Materials;

/// <summary>Best-effort secret removal, not a claim that arbitrary prose is safe to publish.</summary>
public static class MaterialsRedaction
{
    private static readonly Regex SecretKey = new("^(?:password|pwd|secret|api[-_]?key|access[-_]?token|refresh[-_]?token|authorization|cookie|set-cookie|connectionstring)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex Assignment = new("(?i)(password|pwd|secret|api[-_]?key|access[-_]?token|refresh[-_]?token|authorization)\\s*[:=]\\s*(?:\"[^\"]*\"|'[^']*'|[^\\s;,}]+)");
    public static string Text(string text) => Regex.Replace(Assignment.Replace(text, "$1=[redacted]"),
        @"(?i)(https?|postgres(?:ql)?|amqps?)://[^\s/@]+:[^\s/@]+@", "$1://[redacted]@");

    public static string Events(string text) => string.Join("\n", text.Split('\n').Select(line =>
    {
        if (!line.StartsWith("data:", StringComparison.Ordinal)) return Text(line);
        try { return "data: " + Sanitize(JsonNode.Parse(line[5..].Trim())!).ToJsonString(MaterialsJson.Options); }
        catch (System.Text.Json.JsonException) { return "data: [unparseable event payload omitted]"; }
    }));

    public static JsonNode Sanitize(JsonNode node)
    {
        var clone = node.DeepClone();
        Visit(clone);
        return clone;
    }
    private static void Visit(JsonNode node)
    {
        if (node is JsonObject obj)
        {
            foreach (var key in obj.Select(kv => kv.Key).ToArray())
            {
                if (key == "native") { obj[key] = "[omitted provider-native opaque payload]"; continue; }
                if (SecretKey.IsMatch(key)) { obj[key] = "[redacted]"; continue; }
                if (obj[key] is JsonValue value && value.TryGetValue<string>(out var text)) obj[key] = Text(text);
                else if (obj[key] is { } child) Visit(child);
            }
        }
        else if (node is JsonArray array)
            for (var i = 0; i < array.Count; i++)
            {
                if (array[i] is JsonValue value && value.TryGetValue<string>(out var text)) array[i] = Text(text);
                else if (array[i] is { } child) Visit(child);
            }
    }
}
