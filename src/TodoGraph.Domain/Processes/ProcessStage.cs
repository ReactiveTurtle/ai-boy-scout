using Common.Domain;

namespace TodoGraph.Domain.Processes;

public sealed class ProcessStage : BaseEntity
{
    private string? completionCriteria;
    private ProcessStageWorkflow? workflow;
    private IReadOnlyList<ProcessStageRule> rules = ProcessStageRules.Copy([]);

    private ProcessStage()
    {
        Title = string.Empty;
        Instructions = string.Empty;
    }

    internal ProcessStage(string title, string instructions, ProcessStageRole role = ProcessStageRole.Standard)
    {
        Title = RequiredTitle(title);
        Instructions = Required(instructions);
        Role = role;
    }

    internal ProcessStage(Guid id, string title, string instructions, ProcessStageRole role) : base(id)
    {
        Title = RequiredTitle(title);
        if (Title.Length > 256) throw new ArgumentException("Название этапа не должно превышать 256 символов.");
        Instructions = Required(instructions);
        Role = role;
    }

    internal void CopyValidatedDefinition(ProcessStage candidate)
    {
        Title = candidate.Title;
        Instructions = candidate.Instructions;
        BeforeInstructions = candidate.BeforeInstructions;
        AfterInstructions = candidate.AfterInstructions;
        Role = candidate.Role;
        completionCriteria = candidate.completionCriteria;
        workflow = candidate.workflow;
        rules = ProcessStageRules.Copy(candidate.Rules);
        OpenCodeModelOverride = candidate.OpenCodeModelOverride;
        OpenCodeVariantOverride = candidate.OpenCodeVariantOverride;
        BackwardLink = candidate.BackwardLink;
    }

    public int Position { get; private set; }
    public string Title { get; private set; } = string.Empty;
    public ProcessStageRole Role { get; private set; }
    public string Instructions { get; private set; } = string.Empty;
    public string? BeforeInstructions { get; private set; }
    public string? AfterInstructions { get; private set; }
    public string? CompletionCriteria => completionCriteria;
    public ProcessStageWorkflow? Workflow => workflow;
    public IReadOnlyList<ProcessStageRule> Rules => rules;
    internal void SetRules(IEnumerable<ProcessStageRule> value) => rules = ProcessStageRules.Copy(value);
    internal void SetWorkflow(ProcessStageWorkflow? value) => workflow = value;
    public string? OpenCodeModelOverride { get; private set; }
    public string? OpenCodeVariantOverride { get; private set; }
    public ProcessStageBackwardLink? BackwardLink { get; private set; }

    internal void UpdateInstructions(string instructions) => Instructions = Required(instructions);
    internal void SetPromptInstructions(string? before, string? after)
    {
        ValidateOptionalInstructions(before);
        ValidateOptionalInstructions(after);
        BeforeInstructions = before;
        AfterInstructions = after;
    }
    internal static void ValidateOptionalInstructions(string? instructions)
    {
        if (instructions is not null && (string.IsNullOrWhiteSpace(instructions) || instructions.Length > 8000))
            throw new ArgumentException("Дополнительные инструкции должны содержать 1–8000 символов; для отсутствия инструкций используйте null.");
    }
    internal void UpdateTitle(string title) => Title = RequiredTitle(title);

    internal void UpdateCompletionCriteria(string? criteria)
    {
        if (criteria is not null && string.IsNullOrWhiteSpace(criteria))
            throw new ArgumentException("Stage completion criteria must contain text or be null when unconfigured.", nameof(criteria));
        completionCriteria = criteria?.Trim();
    }

    internal void SetOpenCodeProfileOverride(string? modelOverride, string? variantOverride)
    {
        OpenCodeModelOverride = OptionalModel(modelOverride);
        OpenCodeVariantOverride = OptionalVariant(variantOverride);
    }

    internal void SetBackwardLink(ProcessStageBackwardLink? backwardLink) => BackwardLink = backwardLink;

    internal void SetPosition(int position) => Position = position;

    internal ProcessStageSnapshot CaptureSnapshot(string processModel, string? processVariant, string processPrompt) =>
        ProcessStageSnapshot.Create(this, OpenCodeModelOverride ?? processModel, OpenCodeVariantOverride ?? processVariant, processPrompt);

    internal void SetRole(ProcessStageRole role) => Role = role;


    private static string RequiredTitle(string? title)
    {
        var normalized = title?.Trim();
        if (string.IsNullOrWhiteSpace(normalized))
            throw new ArgumentException("A Stage title is required.", nameof(title));
        return normalized;
    }

    private static string Required(string? instructions)
    {
        var normalized = instructions?.Trim();
        if (string.IsNullOrWhiteSpace(normalized))
            throw new ArgumentException("Stage instructions are required.", nameof(instructions));
        return normalized;
    }

    private static string? OptionalModel(string? model)
    {
        if (model is null) return null;
        var normalized = model.Trim();
        var separator = normalized.IndexOf('/');
        if (separator <= 0 || separator == normalized.Length - 1 || normalized.Any(char.IsWhiteSpace))
            throw new ArgumentException("An OpenCode model must use the provider/model format.", nameof(model));
        return normalized;
    }

    private static string? OptionalVariant(string? variant)
    {
        var normalized = variant?.Trim();
        if (normalized is null) return null;
        if (normalized.Length == 0 || normalized.Any(char.IsWhiteSpace))
            throw new ArgumentException("An OpenCode model variant must be a non-empty identifier without whitespace.", nameof(variant));
        return normalized;
    }
}
