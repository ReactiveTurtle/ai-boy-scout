using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TodoGraph.Api.TaskAnalysis;

internal sealed record AnalysisEntryCursor(int Index, int Offset);
internal sealed record AnalysisEntryFragment(int Index, string SourcePointer, int Offset, int End, int TotalCharacters, string Text, string RepresentationSha256);
internal sealed record AnalysisEntryPage(string Section, int TotalSourceEntries, AnalysisEntryFragment? Entry, AnalysisEntryCursor? Next);

/// <summary>A bounded, derived view. JSON pointers always refer to the unchanged, SHA-verified source.</summary>
internal static partial class TaskAnalysisEntries
{
    public const string Representation = "json-entry-v1";

    internal static string Project(JsonElement root)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            Write(writer, root, "");
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    internal static string ProjectString(string value, string pointer, string? decodedPointer = null) => InlineData().Replace(value, match =>
        $"[inline-base64 omitted; sourcePointer={pointer}; " + (string.IsNullOrEmpty(decodedPointer) ? "" : $"decodedPointer={decodedPointer}; ") +
        $"stringOffset={match.Index}; stringLength={match.Length}; " +
        $"mediaType={match.Groups[1].Value}; sha256={Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(match.Value)))}; original retained]");

    public static void DemandSection(string path, string section)
    {
        if (path == "todograph.json" && section is "executions" or "definitions" or "artifacts" or "logs") return;
        if (path.StartsWith("sessions/", StringComparison.Ordinal) && path.EndsWith("/transcript.json", StringComparison.Ordinal) && section == "messages") return;
        throw new ArgumentException("Коллекция недоступна для этого alias. Для иных материалов используйте analysis_read.");
    }

    public static AnalysisEntryPage Read(JsonElement root, string path, string section, string executionId, int index, int offset, int length)
    {
        DemandSection(path, section);
        JsonElement records;
        string pointer;
        Func<JsonElement, bool> matches = _ => true;
        if (path == "todograph.json" && section is "executions" or "definitions" or "artifacts" or "logs")
        {
            records = Array(root, section); pointer = "/" + section;
            if (executionId.Length > 0)
            {
                if (!Guid.TryParse(executionId, out var id)) throw new ArgumentException("Некорректный executionId.");
                var execution = Array(root, "executions").EnumerateArray().SingleOrDefault(item => Id(item, "id") == id);
                if (execution.ValueKind == JsonValueKind.Undefined) throw new ArgumentException("Исполнение отсутствует в закреплённом материале.");
                matches = section switch
                {
                    "executions" => item => Id(item, "id") == id,
                    "definitions" => item => Id(item, "runId") == Id(execution, "processRunId") && Id(item, "stageId") == Id(execution, "stageId"),
                    _ => item => Id(item, "stageExecutionId") == id,
                };
            }
        }
        else if (path.StartsWith("sessions/", StringComparison.Ordinal) && path.EndsWith("/transcript.json", StringComparison.Ordinal) && section == "messages")
        {
            if (executionId.Length > 0) throw new ArgumentException("Для messages выберите fileId связанной сессии и пустой executionId.");
            if (!root.TryGetProperty("data", out var data)) throw new InvalidDataException("Неизвестный формат transcript; используйте analysis_read.");
            records = Array(data, "messages"); pointer = "/data/messages";
        }
        else throw new ArgumentException("Коллекция недоступна для этого alias. Для иных материалов используйте analysis_read.");

        var total = records.GetArrayLength();
        if (index > total) throw new ArgumentException("Индекс за пределами коллекции.");
        while (index < total && !matches(records[index])) index++;
        if (index == total)
        {
            if (offset != 0) throw new ArgumentException("У отсутствующей записи нет смещения.");
            return new(section, total, null, null);
        }
        var sourcePointer = pointer + "/" + index;
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
            Write(writer, records[index], sourcePointer);
        var bytes = buffer.ToArray();
        var hash = Convert.ToHexString(SHA256.HashData(bytes));
        var text = Encoding.UTF8.GetString(bytes);
        if (offset > text.Length) throw new ArgumentException("Смещение за пределами представления записи.");
        var end = offset + Math.Min(length, text.Length - offset);
        var nextIndex = index + 1;
        while (nextIndex < total && !matches(records[nextIndex])) nextIndex++;
        AnalysisEntryCursor? next = end < text.Length ? new(index, end) : nextIndex < total ? new(nextIndex, 0) : null;
        return new(section, total, new(index, sourcePointer, offset, end, text.Length, text[offset..end], hash), next);
    }

    private static JsonElement Array(JsonElement root, string name) => root.ValueKind == JsonValueKind.Object &&
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Array ? value :
        throw new InvalidDataException("Ожидаемая коллекция отсутствует; используйте analysis_read, не считайте источник пустым.");
    private static Guid? Id(JsonElement item, string name) => item.ValueKind == JsonValueKind.Object &&
        item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.TryGetGuid(out var id) ? id : null;

    private static void Write(Utf8JsonWriter writer, JsonElement value, string pointer)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in value.EnumerateObject())
                {
                    writer.WritePropertyName(property.Name);
                    Write(writer, property.Value, pointer + "/" + property.Name.Replace("~", "~0").Replace("/", "~1"));
                }
                writer.WriteEndObject(); break;
            case JsonValueKind.Array:
                writer.WriteStartArray(); var index = 0;
                foreach (var child in value.EnumerateArray()) Write(writer, child, pointer + "/" + index++);
                writer.WriteEndArray(); break;
            case JsonValueKind.String:
                writer.WriteStringValue(ProjectString(value.GetString()!, pointer));
                break;
            default: value.WriteTo(writer); break;
        }
    }

    // Data URI payloads do not contain literal line breaks. Do not consume following prose as image bytes.
    [GeneratedRegex(@"data:([a-z0-9.+-]+/[a-z0-9.+-]+)(?:;[a-z0-9=.+-]+)*;base64,[a-z0-9+/]+={0,2}", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InlineData();
}
