namespace TodoGraph.Domain.Processes;

public sealed class ProcessSnapshot
{
    internal ProcessSnapshot(
        Guid processId,
        string name,
        IEnumerable<ProcessBlockSnapshot> blocks,
        IEnumerable<ProcessStageSnapshot> stageSnapshots,
        int? definitionRevision,
        Guid? startStageId = null)
    {
        if (definitionRevision < 0) throw new ArgumentOutOfRangeException(nameof(definitionRevision));
        ProcessId = processId;
        Name = name;
        Blocks = Array.AsReadOnly(blocks.ToArray());
        StartStageId = startStageId ?? Blocks[0].Stages[0].StageId;
        if (!Blocks.Any(block => block.Stages.Any(stage => stage.StageId == StartStageId)))
            throw new ArgumentException("Стартовый этап отсутствует в снимке процесса.", nameof(startStageId));
        StageSnapshots = Array.AsReadOnly(stageSnapshots.ToArray());
        DefinitionRevision = definitionRevision;
    }

    public Guid ProcessId { get; }
    public string Name { get; }
    public int? DefinitionRevision { get; }
    public Guid StartStageId { get; }
    public IReadOnlyList<ProcessBlockSnapshot> Blocks { get; }
    public IReadOnlyList<ProcessStageSnapshot> StageSnapshots { get; }

    internal ProcessSnapshot WithStageModel(Guid stageId, string model, string? variant)
    {
        var current = Blocks.SelectMany(block => block.Stages).Single(stage => stage.StageId == stageId);
        var replacement = StageSnapshots.Single(stage => stage.Hash == current.StageHash).WithModel(model, variant);
        var blocks = Blocks.Select(block => new ProcessBlockSnapshot(block.BlockId, block.Position,
            block.Stages.Select(stage => stage.StageId == stageId
                ? new ProcessStageSnapshotReference(stage.StageId, replacement.Hash, stage.Position) : stage))).ToArray();
        var hashes = blocks.SelectMany(block => block.Stages).Select(stage => stage.StageHash).ToHashSet(StringComparer.Ordinal);
        return new ProcessSnapshot(ProcessId, Name, blocks, StageSnapshots.Append(replacement).DistinctBy(stage => stage.Hash).Where(stage => hashes.Contains(stage.Hash)), DefinitionRevision, StartStageId);
    }

    public bool HasSameDefinition(ProcessSnapshot other) =>
        ProcessId == other.ProcessId && Name == other.Name && StartStageId == other.StartStageId &&
        Blocks.OrderBy(block => block.Position)
            .Select(block => (block.BlockId, block.Position))
            .SequenceEqual(other.Blocks.OrderBy(block => block.Position)
                .Select(block => (block.BlockId, block.Position))) &&
        Blocks.OrderBy(block => block.Position)
            .SelectMany(block => block.Stages.OrderBy(stage => stage.Position)
                .Select(stage => (block.BlockId, stage.StageId, stage.Position, stage.StageHash)))
            .SequenceEqual(other.Blocks.OrderBy(block => block.Position)
                .SelectMany(block => block.Stages.OrderBy(stage => stage.Position)
                    .Select(stage => (block.BlockId, stage.StageId, stage.Position, stage.StageHash))));

    public static ProcessSnapshot Rehydrate(
        Guid processId,
        string name,
        IReadOnlyList<ProcessBlockSnapshot> blocks,
        IReadOnlyList<ProcessStageSnapshot> stageSnapshots,
        int? definitionRevision = null,
        Guid? startStageId = null)
    {
        if (blocks.Count == 0 || blocks.Any(block => block.Stages.Count == 0))
            throw new ArgumentException("A Process snapshot must contain blocks with stages.", nameof(blocks));

        var hashes = stageSnapshots.Select(snapshot => snapshot.Hash).ToHashSet(StringComparer.Ordinal);
        if (blocks.SelectMany(block => block.Stages).Any(stage => !hashes.Contains(stage.StageHash)))
            throw new ArgumentException("A Process snapshot stage reference has no matching stage content.", nameof(stageSnapshots));

        return new ProcessSnapshot(processId, name, blocks, stageSnapshots, definitionRevision, startStageId);
    }
}
