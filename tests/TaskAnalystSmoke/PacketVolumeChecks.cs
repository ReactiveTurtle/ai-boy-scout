using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using TodoGraph.Api.TaskAnalysis;

/// <summary>Offline workload experiment only. No services, database, model, or production cache.</summary>
static class PacketVolumeChecks
{
    private static readonly JsonSerializerOptions Json = new(TaskAnalysisEvidence.Json) { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    private sealed record Unit(string Text, string Shared, int TextEncodedBytes, int SharedEncodedBytes);
    private sealed record SourceFile(int Id, string Path, string SourceHash, string ProjectionHash, string SharedHash, Unit[] Units);
    private sealed record Canonical(string Node, int FirstFile);
    private sealed record Profile(int Characters, int InputBytes);
    private sealed record Part(object Source, string Text);
    private sealed record Simulation(int ReviewCalls, long Units, long Characters, long InputBytes, int MaxInputBytes,
        int MaxPacketCharacters, int SystemContractBytes, int MaxInputAndSystemBytes, int SynthesisIfOutput2000, int SynthesisIfOutput8000);

    private sealed class Sharing
    {
        private readonly Dictionary<string, Canonical> blocks = new(StringComparer.Ordinal);
        public long BlockCount, SharedBlocks, SavedCharacters, Records;
        public string Add(string line, int file)
        {
            using var parsed = JsonDocument.Parse(line); var root = parsed.RootElement;
            Check(root.GetProperty("format").GetString() == TaskAnalysisCompactProjection.Format, "Only pinned typed format is measured.");
            if (root.GetProperty("kind").GetString() != "block") { Records++; return line; }
            BlockCount++;
            var id = root.GetProperty("id").GetString()!;
            var node = root.GetProperty("node").GetRawText();
            Check(Hash(node) == id, "Every shared ID binds the exact node bytes.");
            if (!blocks.TryGetValue(id, out var canonical)) { blocks.Add(id, new(node, file)); return line; }
            Check(canonical.Node == node, "Hash collisions are not silently treated as duplicates.");
            Check(canonical.FirstFile != file, "The current v2 already emits a block only once within a file.");
            // Retain the WHOLE original row prefix: id, firstLocation and all source metadata. Only the body is shared.
            // File identity/SHA and original unit position are retained by the packet's source envelope.
            var nodeStart = line.Length - node.Length - 1;
            Check(line.Substring(nodeStart, node.Length) == node && line.EndsWith('}'), "Do not assume a source offset without checking it.");
            var reference = JsonSerializer.Serialize(new[] { "global-ref", id }, Json);
            var shared = line[..nodeStart] + reference + "}";
            if (shared.Length >= line.Length) return line;
            // An exact inverse, not semantic equivalence: every byte/occurrence of the old projection can be restored.
            var restored = shared[..nodeStart] + canonical.Node + "}";
            Check(restored == line, "Cross-file binding restores the complete original unit, including its occurrence location.");
            using var check = JsonDocument.Parse(shared);
            Check(check.RootElement.GetProperty("node")[0].GetString() == "global-ref", "The experiment emits an explicit typed shared reference.");
            SharedBlocks++; SavedCharacters += line.Length - shared.Length;
            return shared;
        }
    }

    public static async Task RunAsync(string[] args)
    {
        if (args.Length != 3) throw new ArgumentException("--packet-volume <existing snapshot directory> <new output directory>");
        Fixtures();
        var directory = Path.GetFullPath(args[1]); var output = Path.GetFullPath(args[2]);
        Check(!output.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && output != directory,
            "The experiment cannot write inside the source snapshot.");
        Directory.CreateDirectory(output);
        var outputFile = Path.Combine(output, "packet-volume-result.json");
        Check(!File.Exists(outputFile), "Use a new output directory; do not overwrite earlier evidence.");
        var manifestBytes = await File.ReadAllBytesAsync(Path.Combine(directory, "manifest.json"));
        using var manifest = JsonDocument.Parse(manifestBytes);
        var snapshot = manifest.RootElement.GetProperty("id").GetGuid();
        var sources = new List<SourceFile>(); var sharing = new Sharing();
        long originals = 0, normalized = 0, shared = 0, units = 0;
        var clock = Stopwatch.StartNew();
        foreach (var entry in manifest.RootElement.GetProperty("files").EnumerateArray().Where(f => TaskAnalysisEvidence.TextMaterial(f.GetProperty("path").GetString()!)))
        {
            var relative = entry.GetProperty("path").GetString()!;
            var full = Path.GetFullPath(Path.Combine(directory, relative.Replace('/', Path.DirectorySeparatorChar)));
            Check(full.StartsWith(directory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase), "Manifest path remains inside snapshot.");
            var bytes = await File.ReadAllBytesAsync(full); var sourceHash = Convert.ToHexString(SHA256.HashData(bytes));
            Check(bytes.LongLength == entry.GetProperty("bytes").GetInt64() && sourceHash == entry.GetProperty("sha256").GetString(), "Every source size and SHA is pinned.");
            var raw = Encoding.UTF8.GetString(bytes); originals += raw.Length;
            var text = TaskAnalysisCompactProjection.Build(raw, relative.EndsWith(".json", StringComparison.Ordinal));
            var fileUnits = new List<Unit>(); var sharedText = new StringBuilder();
            var localIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                Check(line.Length <= 7000, "Every original v2 unit remains whole and bounded.");
                using var row = JsonDocument.Parse(line); var root = row.RootElement;
                if (root.GetProperty("kind").GetString() == "block") Check(localIds.Add(root.GetProperty("id").GetString()!), "Local duplicate definitions are invalid.");
                ValidateReferences(root.GetProperty("node"), localIds);
                var candidate = sharing.Add(line, sources.Count + 1);
                fileUnits.Add(MakeUnit(line, candidate)); sharedText.Append(candidate).Append('\n');
            }
            Check(fileUnits.Sum(u => u.Text.Length + 1L) == text.Length, "No original unit is dropped by the audit.");
            normalized += text.Length; shared += sharedText.Length; units += fileUnits.Count;
            sources.Add(new(sources.Count + 1, relative, sourceHash, Hash(text), Hash(sharedText.ToString()), fileUnits.ToArray()));
        }
        var profiles = new[] { new Profile(12000, 96 * 1024), new Profile(48000, 256 * 1024),
            new Profile(96000, 512 * 1024), new Profile(192000, 1024 * 1024) };
        var scenarios = new List<object>();
        foreach (var profile in profiles)
        foreach (var global in new[] { false, true })
        {
            var simulation = Pack(sources, snapshot, profile, global);
            Check(simulation.Units == units && simulation.Characters == (global ? shared : normalized), "Full coverage: every source unit appears exactly once in either schedule.");
            scenarios.Add(new { representation = global ? "cross-file-exact-blocks-spike" : TaskAnalysisCompactProjection.Format,
                characterLimit = profile.Characters, inputByteLimit = profile.InputBytes, simulation });
            Console.WriteLine($"{(global ? "Shared" : "Current"),7} {profile.Characters,6} chars: {simulation.ReviewCalls,5} Review calls; max input {simulation.MaxInputBytes} bytes; ALL {units} units.");
        }
        clock.Stop();
        var categories = sources.GroupBy(f => f.Path == "todograph.json" ? "Task" : f.Path.EndsWith("/transcript.json", StringComparison.Ordinal) ? "SessionTranscripts" : "Other")
            .Select(group => new { kind = group.Key, files = group.Count(), originalProjectionCharacters = group.Sum(f => f.Units.Sum(u => u.Text.Length + 1L)),
                sharedProjectionCharacters = group.Sum(f => f.Units.Sum(u => u.Shared.Length + 1L)) }).ToArray();
        var result = new { status = "PASS", snapshot, manifestSha256 = Convert.ToHexString(SHA256.HashData(manifestBytes)), files = sources.Count,
            originalCharacters = originals, normalizedCharacters = normalized, sharedCharacters = shared, sharedReductionFactor = normalized / (double)shared,
            units, sharing.BlockCount, sharing.SharedBlocks, sharing.SavedCharacters, sharing.Records, categories, scenarios,
            elapsedMilliseconds = clock.ElapsedMilliseconds, modelCalls = 0, liveDatabaseAccesses = 0, sourceWrites = 0,
            limitations = new[] { "Only already-extracted v2 blocks are globally shared; inline strings and semantic/near duplicates are not merged.",
                "A global-ref body is an offline experiment, NOT a supported production format; all original occurrence metadata is retained and exact restoration checked.",
                "The dry-run adds a 1024-character envelope reserve; full task/source metadata may differ. Input caps count serialized UTF-8, system contract reported separately.",
                "48k/96k/192k scenarios require explicit new limits. Provider context/token support, cost, quality and latency are NOT verified by this no-model replay.",
                "Synthesis counts are scenarios using 5000-char review notes, 157 historical notes at 8000 chars, and 2000/8000-char synthesis output. Larger inputs may need larger notes.",
                "No time ETA is extrapolated: fewer calls do not imply proportionally faster model execution. Cycle limits 100 calls/30 minutes are unchanged." } };
        await File.WriteAllTextAsync(outputFile, JsonSerializer.Serialize(result, new JsonSerializerOptions(Json) { WriteIndented = true }));
        Console.WriteLine($"PASS: {sources.Count} SHA-verified files; {normalized} -> {shared} chars with exact restoration; no model, live DB or source writes. Evidence: {outputFile}");
    }

    private static Simulation Pack(List<SourceFile> files, Guid snapshot, Profile profile, bool global)
    {
        var cursor = new int[files.Count]; var through = new int[files.Count];
        var totals = files.Select(f => f.Units.Sum(u => (global ? u.Shared.Length : u.Text.Length) + 1)).ToArray();
        var calls = 0; long coveredUnits = 0, coveredCharacters = 0, inputBytes = 0; var maxBytes = 0; var maxCharacters = 0;
        while (cursor.Where((value, index) => value < files[index].Units.Length).Any())
        {
            var parts = new List<Part>(); var characters = 0;
            foreach (var index in Enumerable.Range(0, files.Count).Where(i => cursor[i] < files[i].Units.Length)
                .OrderBy(i => (through[i] + profile.Characters - 1L) / profile.Characters)
                .ThenBy(i => files[i].Path == "todograph.json" ? 0 : files[i].Path.EndsWith("/transcript.json", StringComparison.Ordinal) ? 1 : 2).ThenBy(i => i).ToArray())
            {
                var file = files[index]; var offset = through[index]; var startUnit = cursor[index];
                Part PartAt(string text, int end, int endUnit) => new(new { fileId = file.Id, snapshotId = snapshot, path = file.Path,
                    sourceSha256 = file.SourceHash, projectionSha256 = global ? file.SharedHash : file.ProjectionHash,
                    offset, end, totalCharacters = totals[index], startUnit, endUnit }, text);
                // Empty JSON string contributes two quotes; each unit's encoded cost excludes exactly those quotes.
                var empty = PartAt("", offset, startUnit);
                var reserved = Encoding.UTF8.GetByteCount(Envelope(parts.Append(empty), global)) + 32; // room for growing decimal end/unit fields
                var chosen = new StringBuilder(); var encoded = 0;
                while (cursor[index] < file.Units.Length)
                {
                    var unit = file.Units[cursor[index]]; var value = global ? unit.Shared : unit.Text;
                    var bytes = global ? unit.SharedEncodedBytes : unit.TextEncodedBytes;
                    if (characters + chosen.Length + value.Length + 1 > profile.Characters || reserved + encoded + bytes > profile.InputBytes) break;
                    chosen.Append(value).Append('\n'); encoded += bytes; cursor[index]++; coveredUnits++;
                }
                if (chosen.Length == 0) break; // Preserve whole-unit scheduler semantics, not arbitrary fragments.
                through[index] += chosen.Length; characters += chosen.Length;
                parts.Add(PartAt(chosen.ToString(), through[index], cursor[index]));
                if (parts.Count == 16 || characters == profile.Characters) break;
            }
            Check(parts.Count > 0, "Every configured packet budget must fit at least one full source unit.");
            var serialized = Envelope(parts, global); var size = Encoding.UTF8.GetByteCount(serialized);
            Check(size <= profile.InputBytes && characters <= profile.Characters, "Actual serialized packet obeys BOTH byte and character limits.");
            Check(parts.Count <= 16, "Source count guard is preserved.");
            calls++; coveredCharacters += characters; inputBytes += size; maxBytes = Math.Max(maxBytes, size); maxCharacters = Math.Max(maxCharacters, characters);
        }
        for (var i = 0; i < files.Count; i++) Check(cursor[i] == files[i].Units.Length && through[i] == totals[i], "Every file ends exactly at its own boundary.");
        var contractBytes = Encoding.UTF8.GetByteCount(TaskAnalysisPacketAgent.Contract);
        return new(calls, coveredUnits, coveredCharacters, inputBytes, maxBytes, maxCharacters, contractBytes, maxBytes + contractBytes,
            SynthesisCalls(calls, 2000), SynthesisCalls(calls, 8000));
    }

    private static string Envelope(IEnumerable<Part> parts, bool global) => JsonSerializer.Serialize(new { mode = "Review", analysisId = 0,
        representation = global ? "cross-file-exact-blocks-spike" : TaskAnalysisCompactProjection.Format,
        capturedAt = "2026-11-18T14:42:18.9479759+00:00", isInterim = false, sourceLimits = Array.Empty<object>(), comment = (string?)null,
        rule = new string('x', 1024), content = new { evidence = parts.Select(part => new { source = part.Source, text = part.Text }) } }, Json);

    private static int SynthesisCalls(int reviews, int outputCharacters)
    {
        var frontier = new Queue<int>(Enumerable.Repeat(8000, 157).Concat(Enumerable.Repeat(5000, reviews)));
        var calls = 0;
        do
        {
            var size = 0; var count = 0;
            while (frontier.TryPeek(out var length) && count < 12 && size + length <= 24000) { frontier.Dequeue(); size += length; count++; }
            Check(count > 0 && (count > 1 || frontier.Count == 0), "Synthesis frontier shrinks.");
            frontier.Enqueue(outputCharacters); calls++;
        } while (frontier.Count > 1);
        return calls;
    }

    private static Unit MakeUnit(string text, string shared) => new(text, shared,
        Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(text + "\n", Json)) - 2,
        Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(shared + "\n", Json)) - 2);

    private static void Fixtures()
    {
        var text = string.Concat(Enumerable.Repeat("Точное общее свидетельство 🎵\n", 250));
        var first = TaskAnalysisCompactProjection.Build(JsonSerializer.Serialize(new { events = new[] { new { id = 1, text }, new { id = 2, text } },
            unknown = new[] { "global-ref", "not-a-host-tag" } }), true);
        var second = TaskAnalysisCompactProjection.Build(JsonSerializer.Serialize(new { events = new[] { new { id = 3, text }, new { id = 4, text = text + "DISTINCT" } } }), true);
        var sharing = new Sharing(); var files = new List<SourceFile>();
        foreach (var projection in new[] { first, second })
        {
            var units = projection.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => MakeUnit(line, sharing.Add(line, files.Count + 1))).ToArray();
            files.Add(new(files.Count + 1, $"fixture-{files.Count}.json", new string('A', 64), Hash(projection), Hash(string.Concat(units.Select(u => u.Shared + "\n"))), units));
        }
        Check(sharing.SharedBlocks > 0 && sharing.SavedCharacters > 0, "Exact cross-file duplicates are actually removed, without erasing any records.");
        Check(files.SelectMany(f => f.Units).Any(u => u.Shared.Contains("DISTINCT")), "Different content cannot become the same shared block.");
        Check(files.SelectMany(f => f.Units).Where(u => u.Text.Contains("\"kind\":\"record\"", StringComparison.Ordinal)).All(u => u.Text == u.Shared), "Every event and hostile/user tuple remains unchanged.");
        var calls = Pack(files, Guid.Empty, new(12000, 96 * 1024), true);
        Check(calls.Units == files.Sum(f => f.Units.Length), "Packet packing retains every fixture unit.");
        try { sharing.Add(first.Split('\n')[0].Replace("\"id\":\"", "\"id\":\"0", StringComparison.Ordinal), 3); throw new Exception("Expected hash mismatch."); }
        catch (InvalidDataException) { }
        var unicode = MakeUnit("{\"text\":\"Русский текст 🎵\\n\"}", "{\"text\":\"Русский текст 🎵\\n\"}");
        Check(unicode.TextEncodedBytes > unicode.Text.Length, "UTF-8 and escaped JSON cost are not approximated as character count.");
    }

    private static void ValidateReferences(JsonElement node, HashSet<string> localIds)
    {
        if (node.ValueKind != JsonValueKind.Array) return;
        var tag = node[0].GetString()!;
        if (tag == "ref") Check(localIds.Contains(node[1].GetString()!), "All file-local reference targets are defined before use.");
        else if (tag.StartsWith("object", StringComparison.Ordinal)) foreach (var child in node[1].EnumerateArray()) ValidateReferences(tag == "object" ? child[1] : child, localIds);
        else if (tag.StartsWith("array", StringComparison.Ordinal) || tag.StartsWith("parts", StringComparison.Ordinal)) foreach (var child in node[1].EnumerateArray()) ValidateReferences(child, localIds);
        else if (tag is "encoded-json" or "string-parts") ValidateReferences(node[3], localIds);
    }
    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static void Check(bool condition, string message) { if (!condition) throw new InvalidDataException(message); }
}
