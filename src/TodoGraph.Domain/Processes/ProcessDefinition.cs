using System.Text;

namespace TodoGraph.Domain.Processes;

public sealed record ProcessDefinition(string Name, string? Model, string? Variant, string? Prompt,
    IReadOnlyList<ProcessBlockDefinition> Blocks)
{
    public Guid? StartStageId { get; init; }
    public const int InstructionBudgetBytes = 27 * 1024;

    public static ProcessDefinition From(Process process) => new(process.Name, process.OpenCodeModel,
        process.OpenCodeVariant, process.OpenCodePrompt, process.Blocks.OrderBy(block => block.Position)
            .Select(block => new ProcessBlockDefinition(block.Id, block.Stages.OrderBy(stage => stage.Position)
                .Select(stage => new ProcessStageDefinition(stage.Id, stage.Title, stage.Instructions,
                    stage.CompletionCriteria, stage.OpenCodeModelOverride, stage.OpenCodeVariantOverride,
                     stage.Role, stage.BackwardLink, stage.Workflow) { Rules = ProcessStageRules.Copy(stage.Rules),
                         BeforeInstructions = stage.BeforeInstructions, AfterInstructions = stage.AfterInstructions }).ToArray())).ToArray())
        { StartStageId = process.StartStageId };

    public static int InstructionBytes(string? prompt, ProcessStageDefinition stage) => Encoding.UTF8.GetByteCount(
        string.Join("\n\n", new[] { prompt, stage.BeforeInstructions, stage.Instructions, stage.AfterInstructions, stage.CompletionCriteria, stage.Workflow?.ToJson(), ProcessStageRules.ToJson(stage.Rules) }.Where(text => text is not null)));

    public void ValidateBudget()
    {
        foreach (var stage in Blocks.SelectMany(block => block.Stages))
            if (EffectiveInstructionBytes(stage) > InstructionBudgetBytes)
                throw new ArgumentException($"Этап «{stage.Title}»: инструкции превышают бюджет 27 КБ. Сократите правила; историю перенесите в журнал.");
    }

    public int MaxInstructionBytes() => Blocks.SelectMany(block => block.Stages).Max(EffectiveInstructionBytes);

    private int EffectiveInstructionBytes(ProcessStageDefinition stage) => InstructionBytes(Prompt, stage) +
        Blocks.SelectMany(block => block.Stages).SelectMany(source => source.Workflow?.Transitions ?? [])
            .Where(route => route.TargetStageId == stage.Id && route.BeforeTargetInstructions is not null)
            .Select(route => Encoding.UTF8.GetByteCount("\n\n" + route.BeforeTargetInstructions)).DefaultIfEmpty(0).Max();
}

public sealed record ProcessBlockDefinition(Guid Id, IReadOnlyList<ProcessStageDefinition> Stages);
public sealed record ProcessStageDefinition(Guid Id, string Title, string Instructions, string? CompletionCriteria,
    string? Model, string? Variant, ProcessStageRole Role, ProcessStageBackwardLink? BackwardLink, ProcessStageWorkflow? Workflow)
{
    public string? BeforeInstructions { get; init; }
    public string? AfterInstructions { get; init; }
    public IReadOnlyList<ProcessStageRule> Rules { get; init; } = ProcessStageRules.Copy([]);
}
