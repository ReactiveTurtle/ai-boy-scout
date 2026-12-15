namespace TodoGraph.Domain.Processes;

public sealed partial class Process
{
    public int DefinitionRevision { get; private set; }
    public void AdvanceDefinitionRevision() => DefinitionRevision = checked(DefinitionRevision + 1);

    public void ApplyDefinition(ProcessDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.Blocks is null || definition.Blocks.Count is < 1 or > 64 ||
            definition.Blocks.Any(block => block is null || block.Id == Guid.Empty || block.Stages is null || block.Stages.Count is < 1 or > 128) ||
            definition.Blocks.Select(block => block.Id).Distinct().Count() != definition.Blocks.Count)
            throw new ArgumentException("Определение должно содержать 1–64 уникальных блока с 1–128 этапами каждый.");
        var allStages = definition.Blocks.SelectMany(block => block.Stages).ToArray();
        if (allStages.Any(stage => stage is null || stage.Id == Guid.Empty || !Enum.IsDefined(stage.Role)) ||
            allStages.Select(stage => stage.Id).Distinct().Count() != allStages.Length)
            throw new ArgumentException("Идентификаторы этапов должны быть непустыми и уникальными.");
        if (definition.StartStageId is { } start && allStages.All(stage => stage.Id != start))
            throw new ArgumentException("Стартовый этап должен принадлежать процессу. Перед удалением старта выберите другой этап.");
        foreach (var stage in allStages) ProcessStageRules.Copy(stage.Rules);
        definition.ValidateBudget();
        // Build and validate a detached graph before touching any tracked entities.
        var candidate = new Process();
        candidate.Rename(definition.Name);
        if (definition.Model is not null)
            candidate.SetOpenCodeProfile(definition.Model, definition.Prompt ?? "", definition.Variant);
        else
        {
            if (definition.Variant is not null) throw new ArgumentException("Вариант модели требует модель процесса.");
            if (definition.Prompt is not null) candidate.SetInitialPrompt(definition.Prompt);
        }
        foreach (var block in definition.Blocks) candidate.blocks.Add(ProcessBlock.FromDefinition(block));
        foreach (var block in candidate.blocks)
            foreach (var stage in block.Stages)
                if (blocks.Any(previous => previous.Id != block.Id && previous.Stages.Any(item => item.Id == stage.Id)))
                    throw new ArgumentException("При переносе этапа в другой блок создайте новый идентификатор этапа.");

        var updated = candidate.blocks.Select(block =>
        {
            var existing = blocks.SingleOrDefault(item => item.Id == block.Id);
            if (existing is null) return block;
            existing.ApplyValidatedDefinition(block);
            return existing;
        }).ToArray();
        Name = candidate.Name;
        OpenCodeModel = candidate.OpenCodeModel;
        OpenCodeVariant = candidate.OpenCodeVariant;
        OpenCodePrompt = candidate.OpenCodePrompt;
        StartStageId = definition.StartStageId;
        blocks.Clear();
        blocks.AddRange(updated);
        SetBlockPositions();
    }
}
