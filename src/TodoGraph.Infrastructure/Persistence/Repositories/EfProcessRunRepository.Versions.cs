using Microsoft.EntityFrameworkCore;
using TodoGraph.Application.Processes;
using TodoGraph.Domain.Processes;

namespace TodoGraph.Infrastructure.Persistence.Repositories;

public sealed partial class EfProcessRunRepository
{
    private async Task<int?> ResolveLegacyDefinitionRevisionAsync(ProcessSnapshot snapshot, CancellationToken cancellationToken)
    {
        // The catalog UI only lists 50 versions; an old run must be compared against all of them.
        var versions = await context.ProcessVersions.AsNoTracking().Where(version => version.ProcessId == snapshot.ProcessId)
            .Select(version => new { version.Revision, version.SourceText }).ToArrayAsync(cancellationToken);
        int? match = null;
        foreach (var version in versions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ProcessSnapshot candidate;
            try
            {
                var definition = ProcessTextCodec.Read(version.SourceText);
                if (definition.Model is null || definition.Prompt is null) continue;
                var process = Process.Create("version lookup", "version lookup");
                process.ApplyDefinition(definition);
                candidate = process.CaptureSnapshot();
            }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException)
            {
                // Unreadable history cannot establish an unambiguous origin.
                return null;
            }
            var comparable = ProcessSnapshot.Rehydrate(snapshot.ProcessId, candidate.Name, candidate.Blocks, candidate.StageSnapshots, startStageId: candidate.StartStageId);
            if (!snapshot.HasSameDefinition(comparable)) continue;
            if (match is not null) return null;
            match = version.Revision;
        }
        return match;
    }
}
