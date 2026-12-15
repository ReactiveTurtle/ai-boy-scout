using TodoGraph.Domain.Processes;

namespace TodoGraph.Application.Processes;

public sealed class ProcessCatalogHandler(IProcessRepository processes)
{
    public async Task<bool> ValidateTextAsync(Guid processId, int expectedRevision, string sourceText, CancellationToken cancellationToken)
    {
        var process = await processes.GetByIdAsync(processId, cancellationToken);
        if (process is null) return false;
        if (process.DefinitionRevision != expectedRevision)
            throw new InvalidOperationException("Процесс изменён другой сессией. Черновик сохранён в редакторе; загрузите актуальную версию перед применением.");
        var definition = ProcessTextCodec.Read(sourceText);
        // Apply to a detached copy, including the existing block/stage membership
        // checks. Never mutate tracked entities or create a journal version here.
        var candidate = Process.Create("validation", "validation");
        candidate.ApplyDefinition(ProcessDefinition.From(process));
        candidate.ApplyDefinition(definition);
        await processes.ValidateDefinitionIdsAsync(processId, definition, cancellationToken);
        return true;
    }

    public Task<bool> DeleteAsync(Guid processId, CancellationToken cancellationToken) =>
        processes.DeleteAsync(processId, cancellationToken);

    public Task<IReadOnlyList<ProcessVersionDto>> ListVersionsAsync(Guid processId, CancellationToken cancellationToken) =>
        processes.ListVersionsAsync(processId, cancellationToken);

    public Task<ProcessVersionDocumentDto?> GetVersionAsync(Guid processId, int revision, CancellationToken cancellationToken) =>
        processes.GetVersionAsync(processId, revision, cancellationToken);

    public async Task<ProcessDto?> ApplyTextAsync(Guid processId, int expectedRevision, string sourceText,
        string origin, string summary, string? sessionId, CancellationToken cancellationToken)
    {
        var process = await processes.GetByIdAsync(processId, cancellationToken);
        if (process is null) return null;
        if (process.DefinitionRevision != expectedRevision)
            throw new InvalidOperationException("Процесс изменён другой сессией. Обновите описание перед применением.");
        if (string.IsNullOrWhiteSpace(summary) || summary.Length > 16000)
            throw new ArgumentException("Запись журнала должна содержать 1–16000 символов.");
        var definition = ProcessTextCodec.Read(sourceText);
        process.ApplyDefinition(definition);
        await processes.SaveDefinitionAsync(process, origin, summary.Trim(), sessionId, cancellationToken);
        return ProcessDto.From(process);
    }
    public async Task<ProcessDto> AddTemplateAsync(Process template, CancellationToken cancellationToken)
    {
        var configured = (await processes.ListAsync(cancellationToken)).FirstOrDefault(item => item.IsBuiltInDefault);
        if (configured?.OpenCodeModel is { } model && configured.OpenCodePrompt is { } prompt)
            template.SetOpenCodeProfile(model, template.OpenCodePrompt ?? prompt, configured.OpenCodeVariant);
        await processes.AddAsync(template, cancellationToken);
        return ProcessDto.From(template);
    }

    public async Task<ProcessDto?> SetStageBehaviorAsync(Guid processId, Guid blockId, Guid stageId,
        string? criteria, ProcessStageWorkflow? workflow, CancellationToken cancellationToken)
    {
        var (process, block) = await GetProcessBlockAsync(processId, blockId, cancellationToken);
        if (process is null || block is null || block.Stages.All(stage => stage.Id != stageId)) return null;
        block.ConfigureStageBehavior(stageId, criteria, workflow);
        await processes.SaveChangesAsync(cancellationToken);
        return ProcessDto.From(process);
    }
    public async Task<IReadOnlyList<ProcessDto>> ListAsync(CancellationToken cancellationToken) =>
        (await processes.ListAsync(cancellationToken))
        .Select(ProcessDto.From)
        .ToArray();

    public async Task<ProcessDto?> GetAsync(Guid processId, CancellationToken cancellationToken)
    {
        var process = await processes.GetByIdAsync(processId, cancellationToken);
        return process is null ? null : ProcessDto.From(process);
    }

    public async Task<ProcessDto> CreateAsync(string name, string initialStageInstructions, CancellationToken cancellationToken)
    {
        var process = Process.Create(name, initialStageInstructions);
        await processes.AddAsync(process, cancellationToken);
        return ProcessDto.From(process);
    }

    public async Task<ProcessDto?> RenameAsync(Guid processId, string name, CancellationToken cancellationToken)
    {
        var process = await processes.GetByIdAsync(processId, cancellationToken);
        if (process is null) return null;

        process.Rename(name);
        await processes.SaveChangesAsync(cancellationToken);
        return ProcessDto.From(process);
    }

    public async Task<ProcessDto?> SetOpenCodeProfileAsync(
        Guid processId,
        string model,
        string prompt,
        string? variant,
        CancellationToken cancellationToken)
    {
        var process = await processes.GetByIdAsync(processId, cancellationToken);
        if (process is null) return null;

        process.SetOpenCodeProfile(model, prompt, variant);
        await processes.SaveChangesAsync(cancellationToken);
        return ProcessDto.From(process);
    }

    public async Task<ProcessDto?> AddBlockAsync(Guid processId, string initialStageInstructions, CancellationToken cancellationToken)
    {
        var process = await processes.GetByIdAsync(processId, cancellationToken);
        if (process is null) return null;

        process.AddBlock(initialStageInstructions);
        await processes.SaveChangesAsync(cancellationToken);
        return ProcessDto.From(process);
    }

    public async Task<ProcessDto?> RemoveBlockAsync(Guid processId, Guid blockId, CancellationToken cancellationToken)
    {
        var process = await processes.GetByIdAsync(processId, cancellationToken);
        if (process is null || process.Blocks.All(block => block.Id != blockId)) return null;

        process.RemoveBlock(blockId);
        await processes.SaveChangesAsync(cancellationToken);
        return ProcessDto.From(process);
    }

    public async Task<ProcessDto?> ReorderBlocksAsync(Guid processId, IReadOnlyList<Guid> blockIds, CancellationToken cancellationToken)
    {
        var process = await processes.GetByIdAsync(processId, cancellationToken);
        if (process is null) return null;

        process.ReorderBlocks(blockIds);
        await processes.SaveChangesAsync(cancellationToken);
        return ProcessDto.From(process);
    }

    public async Task<ProcessDto?> AddStageAsync(Guid processId, Guid blockId, string title, string instructions, CancellationToken cancellationToken)
    {
        var (process, block) = await GetProcessBlockAsync(processId, blockId, cancellationToken);
        if (process is null || block is null) return null;

        block.AddStage(title, instructions);
        await processes.SaveChangesAsync(cancellationToken);
        return ProcessDto.From(process);
    }

    public async Task<ProcessDto?> UpdateStageInstructionsAsync(
        Guid processId,
        Guid blockId,
        Guid stageId,
        string title,
        string instructions,
        CancellationToken cancellationToken)
    {
        var (process, block) = await GetProcessBlockAsync(processId, blockId, cancellationToken);
        if (process is null || block is null || block.Stages.All(stage => stage.Id != stageId)) return null;

        block.UpdateStageTitle(stageId, title);
        block.UpdateStageInstructions(stageId, instructions);
        await processes.SaveChangesAsync(cancellationToken);
        return ProcessDto.From(process);
    }

    public async Task<ProcessDto?> SetStageOpenCodeProfileOverrideAsync(
        Guid processId,
        Guid blockId,
        Guid stageId,
        string? modelOverride,
        string? variantOverride,
        CancellationToken cancellationToken)
    {
        var (process, block) = await GetProcessBlockAsync(processId, blockId, cancellationToken);
        if (process is null || block is null || block.Stages.All(stage => stage.Id != stageId)) return null;

        block.SetStageOpenCodeProfileOverride(stageId, modelOverride, variantOverride);
        await processes.SaveChangesAsync(cancellationToken);
        return ProcessDto.From(process);
    }

    public async Task<ProcessDto?> RemoveStageAsync(Guid processId, Guid blockId, Guid stageId, CancellationToken cancellationToken)
    {
        var (process, block) = await GetProcessBlockAsync(processId, blockId, cancellationToken);
        if (process is null || block is null || block.Stages.All(stage => stage.Id != stageId)) return null;
        if (process.StartStageId == stageId)
            throw new InvalidOperationException("Сначала выберите другой стартовый этап, затем удалите этот.");

        block.RemoveStage(stageId);
        await processes.SaveChangesAsync(cancellationToken);
        return ProcessDto.From(process);
    }

    public async Task<ProcessDto?> ReorderStagesAsync(
        Guid processId,
        Guid blockId,
        IReadOnlyList<Guid> stageIds,
        CancellationToken cancellationToken)
    {
        var (process, block) = await GetProcessBlockAsync(processId, blockId, cancellationToken);
        if (process is null || block is null) return null;

        block.ReorderStages(stageIds);
        await processes.SaveChangesAsync(cancellationToken);
        return ProcessDto.From(process);
    }

    public async Task<ProcessDto?> SetBackwardLinkAsync(
        Guid processId,
        Guid blockId,
        Guid sourceStageId,
        Guid targetStageId,
        int maxRepeats,
        CancellationToken cancellationToken)
    {
        var (process, block) = await GetProcessBlockAsync(processId, blockId, cancellationToken);
        if (process is null || block is null || block.Stages.All(stage => stage.Id != sourceStageId) ||
            block.Stages.All(stage => stage.Id != targetStageId))
            return null;

        block.SetBackwardLink(sourceStageId, targetStageId, maxRepeats);
        await processes.SaveChangesAsync(cancellationToken);
        return ProcessDto.From(process);
    }

    public async Task<ProcessDto?> RemoveBackwardLinkAsync(
        Guid processId,
        Guid blockId,
        Guid sourceStageId,
        CancellationToken cancellationToken)
    {
        var (process, block) = await GetProcessBlockAsync(processId, blockId, cancellationToken);
        if (process is null || block is null || block.Stages.All(stage => stage.Id != sourceStageId)) return null;

        block.RemoveBackwardLink(sourceStageId);
        await processes.SaveChangesAsync(cancellationToken);
        return ProcessDto.From(process);
    }

    private async Task<(Process? Process, ProcessBlock? Block)> GetProcessBlockAsync(
        Guid processId,
        Guid blockId,
        CancellationToken cancellationToken)
    {
        var process = await processes.GetByIdAsync(processId, cancellationToken);
        return (process, process?.Blocks.SingleOrDefault(block => block.Id == blockId));
    }
}
