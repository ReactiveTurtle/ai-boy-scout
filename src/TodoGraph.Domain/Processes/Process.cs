using Common.Domain;

namespace TodoGraph.Domain.Processes;

/// <summary>A global, editable process definition with explicitly ordered blocks.</summary>
public sealed partial class Process : AggregateRoot
{
    private readonly List<ProcessBlock> blocks = [];

    private Process()
    {
    }

    private Process(string name, string initialStageInstructions)
    {
        Name = Required(name, nameof(name));
        var initialBlock = new ProcessBlock(initialStageInstructions);
        initialBlock.SetPosition(0);
        blocks.Add(initialBlock);
    }

    public string Name { get; private set; } = string.Empty;
    public Guid? StartStageId { get; private set; }
    public bool IsBuiltInDefault { get; private set; }
    public bool IsDeleted { get; private set; }
    public string? OpenCodeModel { get; private set; }
    public string? OpenCodeVariant { get; private set; }
    public string? OpenCodePrompt { get; private set; }
    public IReadOnlyList<ProcessBlock> Blocks => blocks.AsReadOnly();

    public static Process Create(string name, string initialStageInstructions) => new(name, initialStageInstructions);

    public void MarkAsDefault() => IsBuiltInDefault = true;

    public void ClearLegacyStageRoles()
    {
        foreach (var stage in blocks.SelectMany(block => block.Stages)) stage.SetRole(ProcessStageRole.Standard);
    }

    public void Rename(string name) => Name = Required(name, nameof(name));
    public void SetInitialPrompt(string prompt) => OpenCodePrompt = Required(prompt, nameof(prompt));

    public void SetOpenCodeProfile(string model, string prompt, string? variant)
    {
        var normalizedModel = RequiredModel(model, nameof(model));
        var normalizedPrompt = Required(prompt, nameof(prompt));
        var normalizedVariant = OptionalVariant(variant, nameof(variant));
        OpenCodeModel = normalizedModel;
        OpenCodeVariant = normalizedVariant;
        OpenCodePrompt = normalizedPrompt;
    }

    public ProcessBlock AddBlock(string initialStageInstructions)
    {
        var block = new ProcessBlock(initialStageInstructions);
        block.SetPosition(blocks.Count);
        blocks.Add(block);
        return block;
    }

    public void RemoveBlock(Guid blockId)
    {
        var block = GetBlock(blockId);
        if (StartStageId is { } start && block.Stages.Any(stage => stage.Id == start))
            throw new InvalidOperationException("Сначала выберите другой стартовый этап, затем удалите блок.");
        if (blocks.Count == 1)
            throw new InvalidOperationException("A Process must contain at least one block.");

        blocks.Remove(block);
        SetBlockPositions();
    }

    public void ReorderBlocks(IReadOnlyList<Guid> orderedBlockIds)
    {
        ArgumentNullException.ThrowIfNull(orderedBlockIds);

        var currentBlockIds = blocks.Select(block => block.Id).ToHashSet();
        if (orderedBlockIds.Count != blocks.Count ||
            orderedBlockIds.Distinct().Count() != blocks.Count ||
            !currentBlockIds.SetEquals(orderedBlockIds))
        {
            throw new ArgumentException(
                "The new order must contain every ProcessBlock exactly once.",
                nameof(orderedBlockIds));
        }

        var blocksById = blocks.ToDictionary(block => block.Id);
        var reorderedBlocks = orderedBlockIds.Select(blockId => blocksById[blockId]).ToArray();
        blocks.Clear();
        blocks.AddRange(reorderedBlocks);
        SetBlockPositions();
    }

    public ProcessSnapshot CaptureSnapshot()
    {
        if (OpenCodeModel is null || OpenCodePrompt is null)
            throw new InvalidOperationException("A Process must have an OpenCode model and prompt before it can start.");

        var model = OpenCodeModel;
        var prompt = OpenCodePrompt;
        var stageSnapshotsByHash = new Dictionary<string, ProcessStageSnapshot>(StringComparer.Ordinal);
        var blockSnapshots = blocks
            .Select(block => block.CaptureSnapshot(model, OpenCodeVariant, prompt, stageSnapshotsByHash))
            .ToArray();
        var stageSnapshots = stageSnapshotsByHash.Values
            .OrderBy(snapshot => snapshot.Hash, StringComparer.Ordinal)
            .ToArray();

        return new ProcessSnapshot(Id, Name, blockSnapshots, stageSnapshots, DefinitionRevision, StartStageId);
    }

    private ProcessBlock GetBlock(Guid blockId) =>
        blocks.SingleOrDefault(block => block.Id == blockId)
        ?? throw new ArgumentException("The block does not belong to this Process.", nameof(blockId));

    private void SetBlockPositions()
    {
        for (var index = 0; index < blocks.Count; index++)
            blocks[index].SetPosition(index);
    }

    private static string Required(string? value, string parameterName)
    {
        var normalized = value?.Trim();
        if (string.IsNullOrWhiteSpace(normalized))
            throw new ArgumentException("Process text is required.", parameterName);
        return normalized;
    }

    private static string RequiredModel(string? model, string parameterName)
    {
        var normalized = model?.Trim();
        var separator = normalized?.IndexOf('/') ?? -1;
        if (string.IsNullOrWhiteSpace(normalized) || separator <= 0 || separator == normalized.Length - 1 || normalized.Any(char.IsWhiteSpace))
            throw new ArgumentException("An OpenCode model must use the provider/model format.", parameterName);
        return normalized;
    }

    private static string? OptionalVariant(string? variant, string parameterName)
    {
        var normalized = variant?.Trim();
        if (normalized is null) return null;
        if (normalized.Length == 0 || normalized.Any(char.IsWhiteSpace))
            throw new ArgumentException("An OpenCode model variant must be a non-empty identifier without whitespace.", parameterName);
        return normalized;
    }
}
