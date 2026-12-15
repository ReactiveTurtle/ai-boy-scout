using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using TodoGraph.Api.TaskAnalysis;

static class CompactProjectionChecks
{
    public static async Task RunAsync(string[] args)
    {
        var repeated = string.Join('\n', Enumerable.Repeat("Общий точный текст инструкции; это не журнал выполненных действий. 🎵", 90));
        var encoded = JsonSerializer.Serialize(new { repeated, rows = Enumerable.Range(0, 40).Select(i => new { id = i, instruction = repeated }) });
        var source = JsonSerializer.Serialize(new { definitions = Enumerable.Range(0, 30).Select(i => new { id = i, instructions = repeated }),
            refreshes = new[] { new { inputJson = encoded }, new { inputJson = encoded } }, unknown = new { @ref = "Do not interpret user tags", type = "ref", node = new[] { "ref", "user-supplied" } },
            logs = new[] { new { message = "UNIQUE_FAILURE_1", execution = "A" }, new { message = "UNIQUE_FAILURE_2", execution = "B" } },
            empty = Array.Empty<int>(), scalar = 123, music = "🎵" });
        var compact = TaskAnalysisCompactProjection.Build(source, true);
        Check(compact == TaskAnalysisCompactProjection.Build(source, true), "Representation/hash is deterministic");
        Check(compact.Length < source.Length / 3, "Repeated prompts/encoded contexts are not sent over and over");
        using var original = JsonDocument.Parse(source);
        ValidateUnits(compact);
        var restored = Restore(compact);
        Check(JsonNode.DeepEquals(restored, JsonNode.Parse(source)), "Every field/array occurrence/scalar survives typed representation including hostile tags and JSON-in-string");
        var malformed = "{invalid JSON remains literal evidence 🎵" + new string('x', 18000);
        Check(Restore(TaskAnalysisCompactProjection.Build(malformed, true))!.GetValue<string>() == malformed, "Malformed JSON remains full text, not an empty record");
        var large = JsonSerializer.Serialize(new { unknown = Enumerable.Range(0, 400).Select(i => new { id = i, value = new string((char)('a' + i % 20), 100) }) });
        var largeProjection = TaskAnalysisCompactProjection.Build(large, true); ValidateUnits(largeProjection);
        Check(JsonNode.DeepEquals(Restore(largeProjection), JsonNode.Parse(large)), "Large containers split into whole typed units without losing positions");
        var nestedImage = JsonSerializer.Serialize(new { encoded = JsonSerializer.Serialize(new { text = "data:image/png;base64,YWJj\nAFTER_URI " + new string('x', 300) }) });
        var imageProjection = TaskAnalysisCompactProjection.Build(nestedImage, true);
        Check(imageProjection.Contains("AFTER_URI") && imageProjection.Contains("decodedPointer=::json/text"), "Inline-image reference distinguishes decoded string position and retains following evidence");
        var output = Path.GetFullPath("artifacts/task-analysis-algorithm"); Directory.CreateDirectory(output);
        object? replay = null;
        if (args.Length >= 2)
        {
            var directory = args[1];
            using var manifest = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(directory, "manifest.json")));
            var entry = manifest.RootElement.GetProperty("files").EnumerateArray().Single(f => f.GetProperty("path").GetString() == "todograph.json");
            var bytes = await File.ReadAllBytesAsync(Path.Combine(directory, "todograph.json"));
            Check(Convert.ToHexString(SHA256.HashData(bytes)) == entry.GetProperty("sha256").GetString(), "Real replay SHA matches pinned snapshot");
            var raw = Encoding.UTF8.GetString(bytes); var clock = System.Diagnostics.Stopwatch.StartNew();
            var projection = TaskAnalysisCompactProjection.Build(raw, true); clock.Stop(); ValidateUnits(projection);
            replay = new { sourceCharacters = raw.Length, normalizedCharacters = projection.Length, ratio = raw.Length / (double)projection.Length,
                units = projection.Count(c => c == '\n'), preparationMilliseconds = clock.ElapsedMilliseconds,
                sourceSha256 = entry.GetProperty("sha256").GetString(), projectionSha256 = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(projection))),
                modelCalls = 0, sourceWrites = 0 };
            if (args.Contains("--all"))
            {
                long sourceCharacters = 0, normalizedCharacters = 0, units = 0; var files = 0;
                clock.Restart();
                foreach (var file in manifest.RootElement.GetProperty("files").EnumerateArray().Where(f => TaskAnalysisEvidence.TextMaterial(f.GetProperty("path").GetString()!)))
                {
                    var name = file.GetProperty("path").GetString()!;
                    var originalBytes = await File.ReadAllBytesAsync(Path.Combine(directory, name.Replace('/', Path.DirectorySeparatorChar)));
                    Check(Convert.ToHexString(SHA256.HashData(originalBytes)) == file.GetProperty("sha256").GetString(), "Every replay source SHA verified");
                    var originalText = Encoding.UTF8.GetString(originalBytes);
                    var prepared = TaskAnalysisCompactProjection.Build(originalText, name.EndsWith(".json", StringComparison.Ordinal));
                    ValidateUnits(prepared); sourceCharacters += originalText.Length; normalizedCharacters += prepared.Length; units += prepared.Count(c => c == '\n'); files++;
                }
                clock.Stop();
                await File.WriteAllTextAsync(Path.Combine(output, "compact-all-result.json"), JsonSerializer.Serialize(new { status = "PASS", files, sourceCharacters, normalizedCharacters,
                    reductionFactor = sourceCharacters / (double)normalizedCharacters, units, preparationMilliseconds = clock.ElapsedMilliseconds, modelCalls = 0, sourceWrites = 0 }, new JsonSerializerOptions { WriteIndented = true }));
                Console.WriteLine($"All-source replay: {files} files; {sourceCharacters} -> {normalizedCharacters} chars; {clock.ElapsedMilliseconds} ms; no model calls.");
            }
        }
        await File.WriteAllTextAsync(Path.Combine(output, "compact-result.json"), JsonSerializer.Serialize(new { status = "PASS", fixtureOriginal = source.Length, fixtureNormalized = compact.Length, replay }, new JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine("PASS: typed compact projection, exact duplicate sharing, JSON-in-string, occurrence/unknown-field preservation, Unicode and whole bounded units.");
        if (replay != null) Console.WriteLine(JsonSerializer.Serialize(replay));
    }

    private static void ValidateUnits(string text)
    {
        var ids = new HashSet<string>();
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            Check(line.Length <= 7000, "Unit fits whole in bounded model packet");
            using var row = JsonDocument.Parse(line); var root = row.RootElement;
            if (root.GetProperty("kind").GetString() == "block")
            {
                var id = root.GetProperty("id").GetString()!; Check(ids.Add(id), "A unique block is emitted only once");
                Check(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root.GetProperty("node").GetRawText()))) == id, "Shared node hash binds exact typed content");
            }
            // User string values can themselves look like ref tuples; never interpret inside [string/value,...].
            ReferencesTyped(root.GetProperty("node"), ids);
        }
    }

    private static void ReferencesTyped(JsonElement node, HashSet<string> ids)
    {
        if (node.ValueKind != JsonValueKind.Array) return;
        var tag = node[0].GetString()!;
        if (tag == "ref") Check(ids.Contains(node[1].GetString()!), "Reference target exists before use");
        else if (tag.StartsWith("object")) foreach (var child in node[1].EnumerateArray()) { if (tag == "object") ReferencesTyped(child[1], ids); else ReferencesTyped(child, ids); }
        else if (tag.StartsWith("array") || tag.StartsWith("parts")) foreach (var child in node[1].EnumerateArray()) ReferencesTyped(child, ids);
        else if (tag == "encoded-json" || tag == "string-parts") ReferencesTyped(node[3], ids);
    }

    private static JsonNode? Restore(string text)
    {
        var blocks = new Dictionary<string, JsonElement>(); var records = new List<JsonElement>();
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            using var parsed = JsonDocument.Parse(line); var row = parsed.RootElement;
            if (row.GetProperty("kind").GetString() == "block") blocks[row.GetProperty("id").GetString()!] = row.GetProperty("node").Clone();
            else records.Add(row.Clone());
        }
        JsonElement Resolve(JsonElement node) => node.ValueKind == JsonValueKind.Array && node[0].GetString() == "ref" ? Resolve(blocks[node[1].GetString()!]) : node;
        IEnumerable<JsonElement> Values(JsonElement raw, string tag)
        {
            var node = Resolve(raw);
            foreach (var child in node[1].EnumerateArray())
            { if (node[0].GetString() == tag) yield return child; else foreach (var value in Values(child, tag)) yield return value; }
        }
        JsonNode? Decode(JsonElement raw)
        {
            var node = Resolve(raw);
            if (node.ValueKind != JsonValueKind.Array) return JsonNode.Parse(node.GetRawText());
            var tag = node[0].GetString()!;
            if (tag is "string" or "text") return JsonValue.Create(node[1].GetString());
            if (tag == "value") return JsonNode.Parse(node[1].GetRawText());
            if (tag == "encoded-json") return JsonValue.Create(Decode(node[3])!.ToJsonString());
            if (tag == "string-parts")
            {
                var value = string.Concat(Values(node[3], "parts").Select(p => Decode(p)!.GetValue<string>()));
                Check(value.Length == node[1].GetInt32() && Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))) == node[2].GetString(), "Chunk boundaries preserve exact string/hash");
                return JsonValue.Create(value);
            }
            if (tag.StartsWith("array")) return new JsonArray(Values(node, "array").Select(Decode).ToArray());
            if (tag.StartsWith("object"))
            { var value = new JsonObject(); foreach (var property in Values(node, "object")) value.Add(property[0].GetString()!, Decode(property[1])); return value; }
            throw new Exception("Unknown host tag: " + tag);
        }
        string? Tag(JsonElement row) => row.GetProperty("node").ValueKind == JsonValueKind.Array ? row.GetProperty("node")[0].GetString() : null;
        if (!records.Any(r => Tag(r) == "root")) return Decode(records.Single().GetProperty("node"));
        var result = new JsonObject();
        foreach (var row in records.Where(r => Tag(r) == "collection")) result[row.GetProperty("node")[2].GetString()!] = new JsonArray();
        foreach (var row in records)
        {
            var tag = Tag(row); if (tag is "root" or "collection") continue;
            var pointer = row.GetProperty("location").GetProperty("sourcePointer").GetString()!.Split('/').Skip(1).Select(x => x.Replace("~1", "/").Replace("~0", "~")).ToArray();
            if (pointer.Length == 1) result[pointer[0]] = Decode(row.GetProperty("node"));
            else result[pointer[0]]!.AsArray().Add(Decode(row.GetProperty("node")));
        }
        return result;
    }
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
}
