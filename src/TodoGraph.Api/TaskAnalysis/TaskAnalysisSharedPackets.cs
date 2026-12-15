using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Api.TaskAnalysis;

public sealed record TaskAnalysisEvidencePart(TaskAnalysisSlice Source, string Text);
public sealed record TaskAnalysisSharedContext(long PassId, TaskAnalysisSlice[] Sources, string Conclusion, string? BlockedReason)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? OriginalAnswerUrl { get; init; }
}
public sealed record TaskAnalysisSharedPacket(TaskAnalysisSlice[] Slices, TaskAnalysisEvidencePart[] Evidence, TaskAnalysisSharedContext[] SharedContext);

/// <summary>Do not send bare cross-file hashes: a canonical Review must already exist, or be in this same packet.</summary>
public static class TaskAnalysisSharedPackets
{
    public const int PacketCharacters = 96000;
    public const int ContextCharacters = 24000;
    public const int InputBytes = 384 * 1024;

    public static async Task<TaskAnalysisSharedPacket> ReadAsync(TodoGraphDbContext db, TaskAnalysisProjection projection,
        TaskAnalysisRecord analysis, TaskAnalysisFileRecord[] files, CancellationToken token)
    {
        var completed = await db.TaskAnalysisPasses.AsNoTracking().Where(pass => pass.AnalysisId == analysis.Id && pass.Kind == "Review" && pass.Status == "Completed")
            .OrderBy(pass => pass.Id).ToArrayAsync(token);
        var notes = completed.Select(pass => new TaskAnalysisSharedContext(pass.Id,
            JsonSerializer.Deserialize<TaskAnalysisSlice[]>(pass.SourcesJson, TaskAnalysisEvidence.Json)!, pass.Conclusion!, pass.BlockedReason)
            { OriginalAnswerUrl = pass.OriginalAnswer == null ? null : TaskAnalysisOutputRepair.OriginalUrl(analysis.Id, pass.Id, analysis.ProjectId, analysis.TaskId) }).ToArray();
        var evidence = new List<TaskAnalysisEvidencePart>(); var contexts = new Dictionary<long, TaskAnalysisSharedContext>();
        var remaining = PacketCharacters; var contextCharacters = 0;
        foreach (var file in files.Where(file => file.AnalysisThrough < file.ProjectionCharacters)
            .OrderBy(file => (file.AnalysisThrough + PacketCharacters - 1L) / PacketCharacters)
            .ThenBy(file => file.Path == "todograph.json" ? 0 : file.Path.EndsWith("/transcript.json", StringComparison.Ordinal) ? 1 : 2).ThenBy(file => file.FileId))
        {
            var (text, hash) = await projection.ReadAsync(analysis, file, token);
            var offset = file.AnalysisThrough; var end = offset;
            TaskAnalysisSlice Slice(int to) => new(file.FileId, file.SnapshotId, file.Path, file.Sha256, hash, offset, to, text.Length);
            while (end < text.Length)
            {
                var newline = text.IndexOf('\n', end);
                if (newline < 0) throw new InvalidDataException("Общая очередь содержит незавершённый unit.");
                var next = newline + 1;
                if (next - offset > remaining) break;
                using var unit = JsonDocument.Parse(text.AsMemory(end, newline - end));
                TaskAnalysisSharedContext? required = null;
                if (TaskAnalysisSharedProjection.Origin(unit.RootElement) is { } origin)
                {
                    var canonical = files.SingleOrDefault(source => source.FileId == origin.FileId && source.SnapshotId == origin.SnapshotId &&
                        source.Path == origin.Path && source.Sha256 == origin.SourceSha256)
                        ?? throw new InvalidDataException("Канонический источник общего блока не принадлежит закреплённой очереди.");
                    if (origin.FileId >= file.FileId || origin.Offset < 0 || origin.End <= origin.Offset || origin.End > canonical.ProjectionCharacters)
                        throw new InvalidDataException("Недопустимая зависимость общего блока.");
                    bool Covers(TaskAnalysisSlice slice) => slice.FileId == canonical.FileId && slice.SnapshotId == canonical.SnapshotId &&
                        slice.SourceSha256 == canonical.Sha256 && slice.ProjectionSha256 == canonical.ProjectionSha256 &&
                        slice.Offset <= origin.Offset && slice.End >= origin.End;
                    if (!evidence.Any(part => Covers(part.Source)))
                    {
                        required = notes.FirstOrDefault(note => note.Sources.Any(Covers));
                        // A future canonical block is not a missing source and not a reason to ask the user. Schedule its file first.
                        if (required is null) break;
                        if (!contexts.ContainsKey(required.PassId) && contextCharacters + required.Conclusion.Length > ContextCharacters) break;
                    }
                }
                if (required != null && contexts.TryAdd(required.PassId, required)) contextCharacters += required.Conclusion.Length;
                end = next;
            }
            if (end == offset) continue; // Other canonical sources can make progress while this alias waits.
            evidence.Add(new(Slice(end), text[offset..end])); remaining -= end - offset;
            if (remaining < 2 || evidence.Count == 16) break;
        }
        if (evidence.Count == 0 && files.Any(file => file.AnalysisThrough < file.ProjectionCharacters))
            throw new InvalidDataException("Нет готового whole-unit пакета общей очереди; покрытие и выводы сохранены.");
        return new(evidence.Select(part => part.Source).ToArray(), evidence.ToArray(), contexts.Values.ToArray());
    }
}
