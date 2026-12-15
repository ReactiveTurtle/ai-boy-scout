using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace TodoGraph.Api.OpenCode;

/// <summary>Lossless, bounded wire projection; the persisted assessment input is never changed.</summary>
public static class OpenCodeRefreshContext
{
    public const int DirectBytes = 48 * 1024;
    public const int PacketBytes = 64 * 1024;
    public const int NoteBytes = 16 * 1024;
    private const int RecordBytes = 12 * 1024;
    public static readonly JsonSerializerOptions Json = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    public static string Text(JsonNode node) => node.ToJsonString(Json);
    public static int Bytes(string text) => Encoding.UTF8.GetByteCount(text);
    public static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    public sealed record Plan(string SourceHash, JsonObject StageIndex, IReadOnlyList<JsonObject> Packets);

    public static Plan Create(string inputJson)
    {
        var original = JsonNode.Parse(inputJson)!.AsObject();
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var derived = new JsonArray();
        void Count(JsonNode? node, string path)
        {
            if (node is JsonObject obj)
            {
                // This property is a computed duplicate, not independent evidence.
                if (obj["agentPrompt"] is JsonValue agent && obj["basePrompt"] is JsonValue prompt && obj["instructions"] is JsonValue instructions &&
                    agent.TryGetValue<string>(out var a) && prompt.TryGetValue<string>(out var p) && instructions.TryGetValue<string>(out var i) && a == p + "\n\n" + i)
                {
                    derived.Add(path);
                    obj.Remove("agentPrompt");
                }
                foreach (var pair in obj.ToArray()) Count(pair.Value, path + "/" + Escape(pair.Key));
            }
            else if (node is JsonArray array)
                for (var i = 0; i < array.Count; i++) Count(array[i], path + "/" + i);
            else if (node is JsonValue value && value.TryGetValue<string>(out var text) && text.Length >= 256)
                counts[text] = counts.GetValueOrDefault(text) + 1;
        }
        Count(original, "/input");
        var texts = new JsonObject();
        var ids = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (text, count) in counts.Where(pair => pair.Value > 1))
        {
            var id = "t" + ids.Count;
            ids.Add(text, id);
            texts[id] = new JsonObject { ["text"] = text, ["usages"] = new JsonArray() };
        }
        JsonNode? Share(JsonNode? node, string path)
        {
            if (node is JsonValue value && value.TryGetValue<string>(out var text) && ids.TryGetValue(text, out var id))
            {
                texts[id]!["usages"]!.AsArray().Add(path);
                return new JsonObject { ["sharedText"] = id };
            }
            if (node is JsonObject obj)
                return new JsonObject(obj.Select(pair => new KeyValuePair<string, JsonNode?>(pair.Key, Share(pair.Value, path + "/" + Escape(pair.Key)))));
            if (node is JsonArray array)
                return new JsonArray(array.Select((item, index) => Share(item, path + "/" + index)).ToArray());
            return node?.DeepClone();
        }
        var wire = new JsonObject { ["input"] = Share(original, "/input"), ["sharedTexts"] = texts, ["derivedAgentPrompts"] = derived };
        var records = new List<JsonObject>();
        void Split(JsonNode? node, string path)
        {
            if (Bytes(node?.ToJsonString(Json) ?? "null") <= RecordBytes)
            {
                records.Add(new JsonObject { ["path"] = path, ["value"] = node?.DeepClone() });
                return;
            }
            if (node is JsonObject obj)
                foreach (var pair in obj) Split(pair.Value, path + "/" + Escape(pair.Key));
            else if (node is JsonArray array)
                for (var i = 0; i < array.Count; i++) Split(array[i], path + "/" + i);
            else if (node is JsonValue value && value.TryGetValue<string>(out var text))
            {
                var offset = 0;
                // At most 4 bytes per Rune, at most 6 JSON bytes per escaped control character.
                // A conservative UTF-16 slice also bounds JSON quoting; never cut a surrogate pair.
                while (offset < text.Length)
                {
                    var count = Math.Min(RecordBytes / 12, text.Length - offset);
                    if (offset + count < text.Length && char.IsHighSurrogate(text[offset + count - 1])) count--;
                    records.Add(new JsonObject { ["path"] = path, ["offset"] = offset, ["value"] = text.Substring(offset, count) });
                    offset += count;
                }
            }
            else throw new InvalidOperationException("Нельзя разбить значение контекста оценки.");
        }
        Split(wire, "");
        var packets = Pack(records.Select(record => (JsonNode)record).ToArray(), PacketBytes);
        var target = original["updatedDefinition"]!;
        var snapshots = target["stageSnapshots"]!.AsArray().ToDictionary(s => s!["hash"]!.GetValue<string>());
        var index = new JsonObject { ["processId"] = target["processId"]!.DeepClone(), ["stages"] = new JsonArray() };
        foreach (var block in target["blocks"]!.AsArray().OrderBy(b => b!["position"]!.GetValue<int>()))
            foreach (var stage in block!["stages"]!.AsArray().OrderBy(s => s!["position"]!.GetValue<int>()))
                index["stages"]!.AsArray().Add(new JsonObject
                {
                    ["stageId"] = stage!["stageId"]!.DeepClone(), ["hash"] = stage["stageHash"]!.DeepClone(),
                    ["title"] = snapshots[stage["stageHash"]!.GetValue<string>()]!["title"]?.DeepClone(),
                });
        if (Bytes(Text(index)) > PacketBytes / 2)
            throw new InvalidOperationException("Индекс этапов слишком велик для безопасной оценки. Новый запуск не создан.");
        return new(Hash(inputJson), index, packets);
    }

    public static IReadOnlyList<JsonObject> Pack(IReadOnlyList<JsonNode> records, int budget)
    {
        var packets = new List<JsonObject>();
        var values = new JsonArray();
        var size = 32;
        foreach (var record in records)
        {
            var bytes = Bytes(Text(record)) + 1;
            if (bytes + 32 > budget) throw new InvalidOperationException("Часть оценки превышает безопасный размер; данные не обрезаны.");
            if (size + bytes > budget)
            {
                packets.Add(new JsonObject { ["records"] = values });
                values = new JsonArray();
                size = 32;
            }
            values.Add(record.DeepClone());
            size += bytes;
        }
        if (values.Count > 0) packets.Add(new JsonObject { ["records"] = values });
        return packets;
    }

    private static string Escape(string value) => value.Replace("~", "~0").Replace("/", "~1");
}
