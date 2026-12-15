using TodoGraph.Domain.Processes;

namespace TodoGraph.Application.Processes;

public sealed record ProcessDto(
    Guid Id,
    string Name,
    bool IsBuiltInDefault,
    string? OpenCodeModel,
    string? OpenCodeVariant,
    string? OpenCodePrompt,
    IReadOnlyList<ProcessBlockDto> Blocks)
{
    public int DefinitionRevision { get; init; }
    public Guid? StartStageId { get; init; }
    public string SourceText { get; init; } = string.Empty;
    public int InstructionBudgetBytes => ProcessDefinition.InstructionBudgetBytes;
    public int MaxStageInstructionBytes { get; init; }
    public static ProcessDto From(Process process) => new(
        process.Id,
        process.Name,
        process.IsBuiltInDefault,
        process.OpenCodeModel,
        process.OpenCodeVariant,
        process.OpenCodePrompt,
        process.Blocks.Select(ProcessBlockDto.From).ToArray())
        {
            DefinitionRevision = process.DefinitionRevision,
            StartStageId = process.StartStageId,
            SourceText = ProcessTextCodec.Write(process),
            MaxStageInstructionBytes = ProcessDefinition.From(process).MaxInstructionBytes(),
        };
}

public sealed record ProcessBlockDto(Guid Id, int Position, IReadOnlyList<ProcessStageDto> Stages)
{
    public static ProcessBlockDto From(ProcessBlock block) => new(
        block.Id,
        block.Position,
        block.Stages.Select(ProcessStageDto.From).ToArray());
}

public sealed record ProcessStageDto(
    Guid Id,
    int Position,
    ProcessStageRole Role,
    string Title,
    string Instructions,
    string? OpenCodeModelOverride,
    string? OpenCodeVariantOverride,
    ProcessStageBackwardLink? BackwardLink)
{
    public string? BeforeInstructions { get; init; }
    public string? AfterInstructions { get; init; }
    public string? CompletionCriteria { get; init; }
    public ProcessStageWorkflow? Workflow { get; init; }
    public IReadOnlyList<ProcessStageRule> Rules { get; init; } = [];
    public static ProcessStageDto From(ProcessStage stage) => new(
        stage.Id,
        stage.Position,
        stage.Role,
        stage.Title,
        stage.Instructions,
        stage.OpenCodeModelOverride,
        stage.OpenCodeVariantOverride,
        stage.BackwardLink) { CompletionCriteria = stage.CompletionCriteria, Workflow = stage.Workflow, Rules = stage.Rules,
            BeforeInstructions = stage.BeforeInstructions, AfterInstructions = stage.AfterInstructions };
}
