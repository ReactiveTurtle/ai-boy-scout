using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using TodoGraph.Infrastructure.Persistence;
using TodoGraph.Infrastructure.Persistence.Entities;

namespace TodoGraph.Api.TaskAnalysis;

public sealed record TaskAnalysisEstimate(string State, long RemainingCharacters, int RemainingReviewPackets,
    int EstimatedSynthesisPackets, long? RemainingLowSeconds, long? RemainingHighSeconds, long? CycleRemainingSeconds,
    int CycleRemainingPackets, int Samples, bool IncludesUnmeasuredSources, bool SynthesisIsEstimated)
{
    public long? EstimatedCycleSeconds { get; init; }
}

public static class TaskAnalysisEstimates
{
    public static async Task<TaskAnalysisEstimate> ReadAsync(TodoGraphDbContext db, TaskAnalysisRecord row, TaskAnalysisFileRecord[] files, CancellationToken token)
    {
        var recent = await db.TaskAnalysisPasses.AsNoTracking().Where(x => x.AnalysisId == row.Id && x.Status == "Completed" && x.Kind != "Historical")
            .OrderByDescending(x => x.Id).Take(40).Select(x => new { x.Kind, x.ProcessingMilliseconds, x.CycleStartedAt, x.CompletedAt, x.SourcesJson, Characters = x.Conclusion!.Length }).ToArrayAsync(token);
        var effectiveMilliseconds = recent.Select((sample, index) =>
        {
            var previous = index + 1 < recent.Length ? recent[index + 1] : null;
            return sample.ProcessingMilliseconds >= 100 && previous?.ProcessingMilliseconds >= 100 && sample.CycleStartedAt != null && sample.CycleStartedAt == previous.CycleStartedAt &&
                sample.CompletedAt > previous.CompletedAt ? Math.Max(sample.ProcessingMilliseconds.Value, (sample.CompletedAt!.Value - previous.CompletedAt!.Value).TotalMilliseconds) :
                sample.ProcessingMilliseconds.GetValueOrDefault() + 5000d; // Worker cadence when there is not yet an adjacent measured pair.
        }).ToArray();
        var pending = files.Sum(file => Math.Max(0L, (long)(file.ProjectionCharacters ?? 0) - file.AnalysisThrough));
        var measuredPacketCharacters = recent.Where(x => x.Kind == "Review")
            .Select(x => JsonSerializer.Deserialize<TaskAnalysisSlice[]>(x.SourcesJson, TaskAnalysisEvidence.Json)!.Sum(s => s.End - s.Offset)).Where(x => x > 0).Take(12).ToArray();
        var typicalPacket = measuredPacketCharacters.Length == 0 ? row.ProjectionVersion >= 3 ? 80000d : 9000d : measuredPacketCharacters.Average();
        var packets = (int)Math.Min(int.MaxValue, Math.Ceiling(pending / Math.Max(1, typicalPacket)));
        var unfinished = await db.TaskAnalysisPasses.CountAsync(x => x.AnalysisId == row.Id && x.Status == "Completed" && x.ParentPassId == null, token);
        var avgNote = recent.Length == 0 ? 4000d : recent.Average(x => x.Characters);
        var fanIn = Math.Clamp((int)(24000 / Math.Max(1, avgNote)), 2, 12);
        var synthesis = 0; var frontier = unfinished + packets;
        while (frontier > 1) { frontier = (frontier + fanIn - 1) / fanIn; synthesis += frontier; }
        if (synthesis == 0 && row.Status is not ("Completed" or "Partial")) synthesis = 1;
        var reviews = recent.Select((sample, index) => new { sample, index }).Where(x => x.sample.Kind == "Review" && x.sample.ProcessingMilliseconds >= 100)
            .Select(x => new { Milliseconds = effectiveMilliseconds[x.index], Characters = JsonSerializer.Deserialize<TaskAnalysisSlice[]>(x.sample.SourcesJson, TaskAnalysisEvidence.Json)!.Sum(s => s.End - s.Offset) })
            .Where(x => x.Characters > 0).Take(12).ToArray();
        var synthTimes = recent.Select((sample, index) => new { sample, index }).Where(x => x.sample.Kind == "Synthesis" && x.sample.ProcessingMilliseconds >= 100)
            .Select(x => effectiveMilliseconds[x.index] / 1000).Take(12).ToArray();
        var rates = reviews.Select(x => x.Milliseconds / 1000d / x.Characters).OrderBy(x => x).ToArray();
        long? low = null, high = null;
        if (rates.Length >= 3)
        {
            var synthSeconds = synthTimes.Length == 0 ? reviews.Average(x => x.Milliseconds) / 1000d : synthTimes.Average();
            low = (long)Math.Ceiling(pending * rates[(rates.Length - 1) / 4] * .8 + synthesis * synthSeconds * .7);
            high = (long)Math.Ceiling(pending * rates[(rates.Length - 1) * 3 / 4] * 1.3 + synthesis * synthSeconds * 1.5);
        }
        var terminal = row.Status is "Completed" or "Partial";
        var cycle = row.BudgetStartedAt is { } started ? Math.Max(0, (long)(started.AddMinutes(row.MinuteLimit) - DateTimeOffset.UtcNow).TotalSeconds) : row.MinuteLimit * 60;
        return new(terminal ? "Completed" : rates.Length < 3 ? "WarmingUp" : "Estimated", pending, packets, terminal ? 0 : synthesis,
            terminal ? 0 : low, terminal ? 0 : high, row.Status == "Paused" ? null : cycle,
            Math.Max(0, row.PassLimit - row.BudgetPasses), rates.Length + synthTimes.Length,
            files.Any(x => x.ProjectionCharacters == null), synthTimes.Length == 0)
            { EstimatedCycleSeconds = !terminal && row.Status != "Paused" && low != null && high != null ?
                (long)Math.Ceiling(Math.Min(cycle, Math.Min(low.Value + (high.Value - low.Value) / 2d,
                    reviews.Average(x => x.Milliseconds) / 1000d * (Math.Max(0, row.PassLimit - row.BudgetPasses) + 1)))) : null };
    }
}
