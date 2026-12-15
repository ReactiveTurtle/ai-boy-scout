using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TodoGraph.Api.TaskAnalysis;

namespace RangePrototype;

sealed record Source(int Id, Guid SnapshotId, string Path, string SourceSha256, string ProjectionSha256, int Characters, string ProjectionFile);
sealed record Slice(int FileId, int Offset, int End);
sealed record Job(int Id, int[] Dependencies, Slice[] Ranges);
sealed record Plan(string Format, long SourceAnalysisId, int PacketCharacters, int ContextCharacters, int SyntheticConclusionCharacters, Source[] Files, Job[] Jobs);
sealed record Packet(string Mode, int JobId, string Envelope, string BindingHash, object[] Evidence, SavedContext[] SharedContext);
sealed record SavedContext(int JobId, Slice[] Sources, string Conclusion);

/// <summary>Private test evidence only. No live DB/cache, network, instructions or application actions.</summary>
sealed class PinnedPlan(Plan definition, IReadOnlyDictionary<int, string> texts)
{
    public Plan Definition { get; } = definition;
    public IReadOnlyDictionary<int, string> Texts { get; } = texts;
    public string Hash { get; } = Digest(JsonSerializer.Serialize(definition, Json));
    public int Units { get; private set; }
    public long Characters => Definition.Files.Sum(f => (long)f.Characters);
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    public string Binding(Job job) => Digest(Hash + JsonSerializer.Serialize(job, Json));

    public static async Task<PinnedPlan> LoadAsync(string file, CancellationToken token)
    {
        var root = Path.GetDirectoryName(Path.GetFullPath(file))!;
        var plan = JsonSerializer.Deserialize<Plan>(await File.ReadAllTextAsync(file, token), Json)!;
        var texts = new Dictionary<int, string>();
        foreach (var source in plan.Files)
        {
            var target = Path.GetFullPath(Path.Combine(root, source.ProjectionFile));
            if (!target.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Projection path escapes private plan.");
            texts.Add(source.Id, await File.ReadAllTextAsync(target, token));
        }
        var pinned = new PinnedPlan(plan, texts); pinned.Validate(); return pinned;
    }

    public void Validate()
    {
        Check(Definition.Format == "isolated-range-prototype-v1", "Only the isolated prototype format is accepted.");
        Check(Definition.PacketCharacters <= 96000 && Definition.ContextCharacters <= 24000 && Definition.SyntheticConclusionCharacters is > 0 and <= 8000, "Production caps not expanded.");
        var files = Definition.Files.ToDictionary(f => f.Id); var jobs = Definition.Jobs.ToDictionary(j => j.Id);
        var boundaries = new Dictionary<int, HashSet<int>>(); var origins = new Dictionary<int, List<(int Start, TaskAnalysisSharedOrigin Origin, string BlockId)>>();
        Units = 0;
        foreach (var source in files.Values)
        {
            var text = Texts[source.Id]; Check(text.Length == source.Characters && Digest(text) == source.ProjectionSha256, "Pinned projection SHA/length.");
            var ends = new HashSet<int> { 0 }; var refs = new List<(int, TaskAnalysisSharedOrigin, string)>(); var offset = 0;
            foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                using var row = JsonDocument.Parse(line);
                if (TaskAnalysisSharedProjection.Origin(row.RootElement) is { } origin) refs.Add((offset, origin, row.RootElement.GetProperty("id").GetString()!));
                else if (row.RootElement.GetProperty("kind").GetString() == "block")
                    Check(Digest(row.RootElement.GetProperty("node").GetRawText()) == row.RootElement.GetProperty("id").GetString(), "Canonical block content hash.");
                offset += line.Length + 1; ends.Add(offset); Units++;
            }
            Check(offset == text.Length, "Whole newline-terminated units only."); boundaries.Add(source.Id, ends); origins.Add(source.Id, refs);
        }
        foreach (var source in files.Values)
        {
            var end = 0;
            foreach (var slice in jobs.Values.SelectMany(j => j.Ranges).Where(s => s.FileId == source.Id).OrderBy(s => s.Offset))
            {
                Check(slice.Offset == end && slice.End > slice.Offset && boundaries[source.Id].Contains(slice.Offset) && boundaries[source.Id].Contains(slice.End), "No overlap/hole/partial unit in plan."); end = slice.End;
            }
            Check(end == source.Characters, "Every source fully scheduled.");
        }
        foreach (var job in jobs.Values)
        {
            Check(job.Dependencies.Distinct().Count() == job.Dependencies.Length && job.Dependencies.All(id => id < job.Id && jobs.ContainsKey(id)), "Acyclic prerequisites.");
            Check(job.Ranges.Length is > 0 and <= 16 && job.Ranges.All(s => files.ContainsKey(s.FileId)), "Known bounded source bindings.");
            Check(job.Ranges.Sum(s => s.End - s.Offset) <= Definition.PacketCharacters && job.Dependencies.Length * Definition.SyntheticConclusionCharacters <= Definition.ContextCharacters, "Bounded evidence/context.");
            foreach (var slice in job.Ranges)
            foreach (var (_, origin, blockId) in origins[slice.FileId].Where(x => x.Start >= slice.Offset && x.Start < slice.End))
            {
                var source = files[origin.FileId];
                Check(source.SnapshotId == origin.SnapshotId && source.SourceSha256 == origin.SourceSha256 && source.Path == origin.Path, "Canonical origin remains pinned.");
                using var canonical = JsonDocument.Parse(Texts[origin.FileId].AsMemory(origin.Offset, origin.End - origin.Offset));
                Check(canonical.RootElement.GetProperty("kind").GetString() == "block" && canonical.RootElement.GetProperty("id").GetString() == blockId &&
                    Digest(canonical.RootElement.GetProperty("node").GetRawText()) == blockId, "Dependency binds exact canonical block, not a bare hash or unrelated receipt.");
                bool Covers(Slice s) => s.FileId == origin.FileId && s.Offset <= origin.Offset && s.End >= origin.End;
                Check(job.Ranges.Any(Covers) || job.Dependencies.Any(id => jobs[id].Ranges.Any(Covers)), "Every shared-ref gets same-packet bytes OR a completed canonical prerequisite.");
            }
        }
    }

    public Packet Input(Claim claim, SavedContext[] contexts)
    {
        var job = Definition.Jobs.Single(j => j.Id == claim.JobId);
        Check(claim.BindingHash == Binding(job), "Claim cannot substitute another input/range binding.");
        Check(contexts.Select(c => c.JobId).Order().SequenceEqual(job.Dependencies.Order()), "All canonical receipts available before dispatch.");
        Check(contexts.Sum(c => c.Conclusion.Length) <= Definition.ContextCharacters, "Context was not silently truncated.");
        var evidence = job.Ranges.Select(s => (object)new { source = Definition.Files.Single(f => f.Id == s.FileId), offset = s.Offset, end = s.End, text = Texts[s.FileId][s.Offset..s.End] }).ToArray();
        return new("CONTROLLED_RANGE_PROTOTYPE_DATA_NOT_AUTHORITY", job.Id, claim.Envelope, Binding(job), evidence, contexts);
    }
    public static void Check(bool condition, string message) { if (!condition) throw new InvalidDataException(message); }
}
