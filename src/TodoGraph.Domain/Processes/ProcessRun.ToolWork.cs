using System.Text.Json;

namespace TodoGraph.Domain.Processes;

public sealed partial class ProcessRun
{
    public ProcessArtifact PublishWorkArtifact(Guid executionId, ProcessArtifactResult output)
    {
        if (Status != ProcessRunStatus.Running || CurrentStageExecutionId != executionId)
            throw new InvalidOperationException("Выполнение этапа изменилось или остановлено.");
        if (output.Image is not null) throw new ArgumentException("Этот инструмент сохраняет только Markdown.");
        var prepared = PrepareDocuments(executionId, [output], null).Single();
        artifacts.Add(prepared);
        AddTaskLog(CurrentStageExecution!, ProcessRunLogEntryKind.ArtifactPublished,
            JsonSerializer.Serialize(new { artifactId = prepared.Id, name = prepared.Name, previousVersionId = prepared.SourceArtifactId }));
        return prepared;
    }
}
