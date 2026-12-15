using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TodoGraph.Api.TaskAnalysis;

/// <summary>Typed, content-addressed JSONL; never a summary. The unchanged source remains authoritative.</summary>
public sealed class TaskAnalysisCompactProjection
{
    public const string Format = "typed-records-v2";
    private const int UnitLimit = 7000;
    private static readonly JsonSerializerOptions Json = new(TaskAnalysisEvidence.Json)
        { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private readonly StringBuilder output = new();
    private readonly Dictionary<string, string> emitted = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> stringCounts = new(StringComparer.Ordinal);
    private sealed record Location(string SourcePointer, string DecodedPointer = "")
    {
        public Location Child(string key) => DecodedPointer.Length == 0 ? this with { SourcePointer = SourcePointer + "/" + Escape(key) } :
            this with { DecodedPointer = DecodedPointer + "/" + Escape(key) };
    }

    public static string Build(string text, bool json)
    {
        var builder = new TaskAnalysisCompactProjection();
        if (json)
        {
            try
            {
                using var document = JsonDocument.Parse(text);
                builder.CountStrings(document.RootElement, 0);
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var property in document.RootElement.EnumerateObject().OrderBy(p => Priority(p.Name)))
                    {
                        var location = new Location("/" + Escape(property.Name));
                        if (property.Value.ValueKind == JsonValueKind.Array)
                        {
                            var index = 0;
                            foreach (var item in property.Value.EnumerateArray()) builder.Record(builder.Normalize(item, location.Child((index++).ToString()), 0), location.Child((index - 1).ToString()));
                            // Preserve even empty arrays and the root collection's type.
                            builder.Record(new object?[] { "collection", "array", property.Name, index }, location);
                        }
                        else builder.Record(builder.Normalize(property.Value, location, 0), location);
                    }
                    builder.Record(new object?[] { "root", "object" }, new(""));
                }
                else builder.Record(builder.Normalize(document.RootElement, new(""), 0), new(""));
                return builder.output.ToString();
            }
            catch (JsonException) { builder = new(); /* Preserve malformed/nonstandard JSON as text, never empty. */ }
        }
        builder.Record(builder.Text(text, new("")), new("")); return builder.output.ToString();
    }

    private object? Normalize(JsonElement value, Location location, int encodedDepth) => value.ValueKind switch
    {
        JsonValueKind.Object => Sequence("object", value.EnumerateObject().Select(p => (object?)new object?[] { p.Name, Normalize(p.Value, location.Child(p.Name), encodedDepth) }).ToArray(), location),
        JsonValueKind.Array => Sequence("array", value.EnumerateArray().Select((item, index) => Normalize(item, location.Child(index.ToString()), encodedDepth)).ToArray(), location),
        JsonValueKind.String => String(value.GetString()!, location, encodedDepth),
        _ => value.Clone(),
    };

    private object String(string value, Location location, int encodedDepth)
    {
        if (value.Length >= 256 && encodedDepth < 8 && value.AsSpan().TrimStart() is var span && span.Length > 0 && span[0] is '{' or '[')
        {
            try
            {
                using var json = JsonDocument.Parse(value);
                return Intern(new object?[] { "encoded-json", Hash(value), value.Length,
                    Normalize(json.RootElement, location with { DecodedPointer = location.DecodedPointer + "::json" }, encodedDepth + 1) }, location);
            }
            catch (JsonException) { /* A string which is not JSON is still evidence. */ }
        }
        return Text(TaskAnalysisEntries.ProjectString(value, location.SourcePointer, location.DecodedPointer), location);
    }

    private object Text(string value, Location location)
    {
        if (value.Length < 256) return value;
        if (value.Length <= 4000 && Serialize(value).Length <= 4000)
        {
            var occurrences = stringCounts.GetValueOrDefault(Hash(value), 1);
            var node = new object?[] { "text", value };
            var body = Serialize(node); var id = Hash(body);
            var reference = new object[] { "ref", id };
            var recordSize = Serialize(new { format = Format, kind = "block", id, firstLocation = location, node }).Length + 1;
            if (occurrences > 1 && recordSize + Serialize(reference).Length * occurrences < Serialize(value).Length * occurrences)
                return Emit(node, location);
            return value;
        }
        var parts = new List<object?>();
        for (var offset = 0; offset < value.Length;)
        {
            var end = Math.Min(value.Length, offset + 4000);
            if (end < value.Length)
            {
                if (char.IsHighSurrogate(value[end - 1])) end--;
                var boundary = value.LastIndexOf('\n', end - 1, end - offset);
                if (boundary > offset + (end - offset) / 2) end = boundary + 1;
            }
            // Escapes can expand UTF-16 text. Every emitted unit must fit whole in a packet.
            while (Serialize(new object?[] { "text", value[offset..end] }).Length > 5500)
            { end = offset + (end - offset) / 2; if (end < value.Length && char.IsHighSurrogate(value[end - 1])) end--; }
            parts.Add(Emit(new object?[] { "text", value[offset..end] }, location)); offset = end;
        }
        return Intern(new object?[] { "string-parts", value.Length, Hash(value), Sequence("parts", parts.ToArray(), location) }, location);
    }

    private object Sequence(string kind, object?[] values, Location location)
    {
        var node = new object?[] { kind, values };
        if (Serialize(node).Length <= 5500) return Intern(node, location);
        var chunks = new List<object?>(); var group = new List<object?>(); var characters = 0;
        foreach (var value in values)
        {
            var size = Serialize(value).Length + 1;
            if (size > 5500) throw new InvalidDataException("Не удалось ограничить структурную запись; данные не обрезаны.");
            if (group.Count > 0 && characters + size > 5000)
            { chunks.Add(Emit(new object?[] { kind, group.ToArray() }, location)); group.Clear(); characters = 0; }
            group.Add(value); characters += size;
        }
        if (group.Count > 0) chunks.Add(Emit(new object?[] { kind, group.ToArray() }, location));
        return Sequence(kind + "-parts", chunks.ToArray(), location);
    }

    private object Intern(object node, Location location) => Serialize(node).Length >= 1024 ? Emit(node, location) : node;
    private object Emit(object node, Location location)
    {
        var content = Serialize(node); var id = Hash(content);
        if (emitted.TryGetValue(id, out var existing))
        { if (existing != content) throw new InvalidDataException("Коллизия идентификатора структурного блока."); }
        else
        {
            emitted.Add(id, content);
            Line(new { format = Format, kind = "block", id, firstLocation = location, node });
        }
        return new object[] { "ref", id };
    }
    private void Record(object? node, Location location) => Line(new { format = Format, kind = "record", location, node });
    private void Line(object value)
    {
        var line = Serialize(value);
        if (line.Length > UnitLimit) throw new InvalidDataException("Структурная запись превышает лимит; источник сохранён без обрезания.");
        output.Append(line).Append('\n');
    }
    private static string Serialize(object? value) => JsonSerializer.Serialize(value, Json);
    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static string Escape(string value) => value.Replace("~", "~0").Replace("/", "~1");
    private void CountStrings(JsonElement value, int encodedDepth)
    {
        if (value.ValueKind == JsonValueKind.Object) { foreach (var property in value.EnumerateObject()) CountStrings(property.Value, encodedDepth); }
        else if (value.ValueKind == JsonValueKind.Array) { foreach (var child in value.EnumerateArray()) CountStrings(child, encodedDepth); }
        else if (value.ValueKind == JsonValueKind.String && value.GetString() is { Length: >= 256 } text)
        {
            if (encodedDepth < 8 && text.AsSpan().TrimStart() is var span && span.Length > 0 && span[0] is '{' or '[')
            {
                try { using var json = JsonDocument.Parse(text); CountStrings(json.RootElement, encodedDepth + 1); return; }
                catch (JsonException) { }
            }
            var hash = Hash(text); stringCounts[hash] = stringCounts.GetValueOrDefault(hash) + 1;
        }
    }
    private static int Priority(string name) => name switch
    { "project" or "task" or "asOf" or "schemaVersion" => 0, "runs" or "history" or "executions" or "logs" or "comments" or "inboxReplies" or "gitLab" or "toolWork" => 1,
      "artifacts" => 2, "definitions" => 4, "refreshes" => 5, _ => 3 };
}
