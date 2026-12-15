using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TodoGraph.Domain.Processes;

public sealed class ProcessStageSnapshot
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private ProcessStageSnapshot(
        string hash,
        string? model,
        string? variant,
        string? title,
        string? basePrompt,
        string instructions,
        ProcessStageBackwardLink? backwardLink,
        ProcessStageRole role,
        string? completionCriteria,
        ProcessStageWorkflow? workflow,
        IReadOnlyList<ProcessStageRule> rules, string? beforeInstructions = null, string? afterInstructions = null)
    {
        Hash = hash;
        Model = model;
        Variant = variant;
        Title = title;
        BasePrompt = basePrompt;
        Instructions = instructions;
        BeforeInstructions = beforeInstructions;
        AfterInstructions = afterInstructions;
        BackwardLink = backwardLink;
        Role = role;
        CompletionCriteria = completionCriteria;
        Workflow = workflow;
        Rules = ProcessStageRules.Copy(rules);
    }

    public string Hash { get; }
    public string? Model { get; }
    public string? Variant { get; }
    public string? Title { get; }
    public string? BasePrompt { get; }
    public string Instructions { get; }
    public string? BeforeInstructions { get; }
    public string? AfterInstructions { get; }
    public string? CompletionCriteria { get; }
    public ProcessStageWorkflow? Workflow { get; }
    public IReadOnlyList<ProcessStageRule> Rules { get; }
    public string? AgentPrompt => Model is null || BasePrompt is null
        ? null
        : $"{BasePrompt}\n\n{Instructions}";
    public ProcessStageBackwardLink? BackwardLink { get; }
    public ProcessStageRole Role { get; }

    internal bool HasSameContent(ProcessStageSnapshot other) =>
        Model == other.Model && Variant == other.Variant && Title == other.Title && BasePrompt == other.BasePrompt && Instructions == other.Instructions &&
        BeforeInstructions == other.BeforeInstructions && AfterInstructions == other.AfterInstructions &&
        BackwardLink == other.BackwardLink && Role == other.Role && CompletionCriteria == other.CompletionCriteria && Workflow?.ToJson() == other.Workflow?.ToJson() &&
        Rules.SequenceEqual(other.Rules);

    internal ProcessStageSnapshot WithModel(string model, string? variant)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(model);
        var normalized = model.Trim();
        var separator = normalized.IndexOf('/');
        if (separator <= 0 || separator == normalized.Length - 1 || normalized.Length > 256 || normalized.Any(char.IsWhiteSpace))
            throw new ArgumentException("An OpenCode model must use the provider/model format.", nameof(model));
        var normalizedVariant = variant?.Trim();
        if (normalizedVariant is not null && (normalizedVariant.Length is 0 or > 128 || normalizedVariant.Any(char.IsWhiteSpace)))
            throw new ArgumentException("An OpenCode model variant must be a non-empty identifier without whitespace.", nameof(variant));
        if (BasePrompt is null) throw new InvalidOperationException("This Stage has no saved OpenCode prompt.");
        var hash = Title is not null ? ComputeHashWithTitle(normalized, normalizedVariant, Title, BasePrompt, Instructions, BackwardLink, Role)
            : normalizedVariant is not null ? ComputeHashWithVariant(normalized, normalizedVariant, BasePrompt, Instructions, BackwardLink, Role)
            : ComputeHash(normalized, BasePrompt, Instructions, BackwardLink, Role);
        hash = IncludeWorkflow(IncludeCompletionCriteria(hash, CompletionCriteria), Workflow);
        hash = IncludeRules(hash, Rules);
        hash = IncludePrompts(hash, BeforeInstructions, AfterInstructions);
        return new ProcessStageSnapshot(hash, normalized, normalizedVariant, Title, BasePrompt, Instructions, BackwardLink, Role, CompletionCriteria, Workflow, Rules, BeforeInstructions, AfterInstructions);
    }

    internal static ProcessStageSnapshot Create(ProcessStage stage, string model, string? variant, string basePrompt)
    {
        var hash = stage.Title is null
            ? variant is null
            ? ComputeHash(model, basePrompt, stage.Instructions, stage.BackwardLink, stage.Role)
            : ComputeHashWithVariant(model, variant, basePrompt, stage.Instructions, stage.BackwardLink, stage.Role)
            : ComputeHashWithTitle(model, variant, stage.Title, basePrompt, stage.Instructions, stage.BackwardLink, stage.Role);
        hash = IncludeCompletionCriteria(hash, stage.CompletionCriteria);
        hash = IncludeWorkflow(hash, stage.Workflow);
        hash = IncludeRules(hash, stage.Rules);
        hash = IncludePrompts(hash, stage.BeforeInstructions, stage.AfterInstructions);
        return new ProcessStageSnapshot(hash, model, variant, stage.Title, basePrompt, stage.Instructions, stage.BackwardLink, stage.Role,
            stage.CompletionCriteria, stage.Workflow, stage.Rules, stage.BeforeInstructions, stage.AfterInstructions);
    }

    public static ProcessStageSnapshot Rehydrate(
        string hash,
        string? model,
        string? basePrompt,
        string instructions,
        ProcessStageBackwardLink? backwardLink,
        ProcessStageRole role = ProcessStageRole.Standard,
        string? variant = null,
        string? title = null,
        string? completionCriteria = null,
        ProcessStageWorkflow? workflow = null,
        IReadOnlyList<ProcessStageRule>? rules = null, string? beforeInstructions = null, string? afterInstructions = null)
    {
        ProcessStage.ValidateOptionalInstructions(beforeInstructions);
        ProcessStage.ValidateOptionalInstructions(afterInstructions);
        if ((beforeInstructions is not null || afterInstructions is not null) && workflow?.Routing != StageRouting.OutgoingCount)
            throw new ArgumentException("Stage prompts require explicit OutgoingCount routing.");
        // Persisted historical snapshots have no criterion and retain their original hash format.
        if (completionCriteria is not null && string.IsNullOrWhiteSpace(completionCriteria))
            throw new ArgumentException("Stage completion criteria must contain text or be null when unconfigured.", nameof(completionCriteria));
        var computedHash = title is not null && model is not null && basePrompt is not null
            ? ComputeHashWithTitle(model, variant, title, basePrompt, instructions, backwardLink, role)
            : variant is not null && model is not null && basePrompt is not null
            ? ComputeHashWithVariant(model, variant, basePrompt, instructions, backwardLink, role)
            : model is null && basePrompt is null
            ? ComputeLegacyHash(instructions, backwardLink)
            : model is not null && basePrompt is not null
                ? ComputeHash(model, basePrompt, instructions, backwardLink, role)
                : null;
        if (computedHash is not null) computedHash = IncludeCompletionCriteria(computedHash, completionCriteria);
        if (workflow is not null && (workflow.Routing is null && completionCriteria is null || backwardLink is not null))
            throw new ArgumentException("A workflow snapshot requires criteria and cannot contain a legacy backward link.");
        if (computedHash is not null) computedHash = IncludeWorkflow(computedHash, workflow);
        // Missing rules belong to pre-rule snapshots; preserve their exact hash instead of inventing rules.
        var savedRules = ProcessStageRules.Copy(rules ?? []);
        if (computedHash is not null) computedHash = IncludeRules(computedHash, savedRules);
        if (computedHash is not null) computedHash = IncludePrompts(computedHash, beforeInstructions, afterInstructions);
        if (string.IsNullOrWhiteSpace(hash) || computedHash != hash)
            throw new ArgumentException("Stage snapshot hash does not match its content.", nameof(hash));

        return new ProcessStageSnapshot(hash, model, variant, title, basePrompt, instructions, backwardLink, role, completionCriteria, workflow, savedRules, beforeInstructions, afterInstructions);
    }

    private static string IncludeRules(string hash, IReadOnlyList<ProcessStageRule> rules) => rules.Count == 0 ? hash
        : Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { contentHash = hash, rules }, JsonOptions))).ToLowerInvariant();

    private static string IncludePrompts(string hash, string? beforeInstructions, string? afterInstructions) =>
        beforeInstructions is null && afterInstructions is null ? hash : Convert.ToHexString(SHA256.HashData(
            JsonSerializer.SerializeToUtf8Bytes(new { contentHash = hash, beforeInstructions, afterInstructions }, JsonOptions))).ToLowerInvariant();

    private static string IncludeWorkflow(string hash, ProcessStageWorkflow? workflow) => workflow is null ? hash
        : Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new { contentHash = hash, workflow }, JsonOptions))).ToLowerInvariant();

    private static string IncludeCompletionCriteria(string contentHash, string? completionCriteria)
    {
        if (completionCriteria is null) return contentHash;
        var content = new StageCompletionBehavior(contentHash, completionCriteria);
        return Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(content, JsonOptions))).ToLowerInvariant();
    }

    private static string ComputeHashWithTitle(
        string model,
        string? variant,
        string title,
        string basePrompt,
        string instructions,
        ProcessStageBackwardLink? backwardLink,
        ProcessStageRole role)
    {
        object content = role == ProcessStageRole.Standard
            ? new NamedStageBehavior(
                model,
                variant,
                title,
                basePrompt,
                instructions,
                backwardLink is { } standardLink ? new BackwardLinkBehavior(standardLink.TargetStageId, standardLink.MaxRepeats) : null)
            : new NamedRoleStageBehavior(
                model,
                variant,
                title,
                basePrompt,
                instructions,
                backwardLink is { } roleLink ? new BackwardLinkBehavior(roleLink.TargetStageId, roleLink.MaxRepeats) : null,
                role);
        var serialized = JsonSerializer.SerializeToUtf8Bytes(content, JsonOptions);
        return Convert.ToHexString(SHA256.HashData(serialized)).ToLowerInvariant();
    }

    private static string ComputeHashWithVariant(
        string model,
        string variant,
        string basePrompt,
        string instructions,
        ProcessStageBackwardLink? backwardLink,
        ProcessStageRole role)
    {
        object content = role == ProcessStageRole.Standard
            ? new StageBehaviorWithVariant(
                model,
                variant,
                basePrompt,
                instructions,
                backwardLink is { } standardLink ? new BackwardLinkBehavior(standardLink.TargetStageId, standardLink.MaxRepeats) : null)
            : new RoleStageBehaviorWithVariant(
                model,
                variant,
                basePrompt,
                instructions,
                backwardLink is { } roleLink ? new BackwardLinkBehavior(roleLink.TargetStageId, roleLink.MaxRepeats) : null,
                role);
        var serialized = JsonSerializer.SerializeToUtf8Bytes(content, JsonOptions);
        return Convert.ToHexString(SHA256.HashData(serialized)).ToLowerInvariant();
    }

    private static string ComputeHash(
        string model,
        string basePrompt,
        string instructions,
        ProcessStageBackwardLink? backwardLink,
        ProcessStageRole role)
    {
        object content = role == ProcessStageRole.Standard
            ? new StageBehavior(
                model,
                basePrompt,
                instructions,
                backwardLink is { } standardLink ? new BackwardLinkBehavior(standardLink.TargetStageId, standardLink.MaxRepeats) : null)
            : new RoleStageBehavior(
                model,
                basePrompt,
                instructions,
                backwardLink is { } roleLink ? new BackwardLinkBehavior(roleLink.TargetStageId, roleLink.MaxRepeats) : null,
                role);
        var serialized = JsonSerializer.SerializeToUtf8Bytes(content, JsonOptions);
        return Convert.ToHexString(SHA256.HashData(serialized)).ToLowerInvariant();
    }

    private static string ComputeLegacyHash(string instructions, ProcessStageBackwardLink? backwardLink)
    {
        var content = new LegacyStageBehavior(
            instructions,
            backwardLink is { } link ? new BackwardLinkBehavior(link.TargetStageId, link.MaxRepeats) : null);
        var serialized = JsonSerializer.SerializeToUtf8Bytes(content, JsonOptions);
        return Convert.ToHexString(SHA256.HashData(serialized)).ToLowerInvariant();
    }

    private sealed record StageBehavior(
        [property: JsonPropertyOrder(0)] string Model,
        [property: JsonPropertyOrder(1)] string BasePrompt,
        [property: JsonPropertyOrder(2)] string Instructions,
        [property: JsonPropertyOrder(3)] BackwardLinkBehavior? BackwardLink);

    private sealed record LegacyStageBehavior(
        [property: JsonPropertyOrder(0)] string Instructions,
        [property: JsonPropertyOrder(1)] BackwardLinkBehavior? BackwardLink);

    private sealed record RoleStageBehavior(
        [property: JsonPropertyOrder(0)] string Model,
        [property: JsonPropertyOrder(1)] string BasePrompt,
        [property: JsonPropertyOrder(2)] string Instructions,
        [property: JsonPropertyOrder(3)] BackwardLinkBehavior? BackwardLink,
        [property: JsonPropertyOrder(4)] ProcessStageRole Role);

    private sealed record StageBehaviorWithVariant(
        [property: JsonPropertyOrder(0)] string Model,
        [property: JsonPropertyOrder(1)] string Variant,
        [property: JsonPropertyOrder(2)] string BasePrompt,
        [property: JsonPropertyOrder(3)] string Instructions,
        [property: JsonPropertyOrder(4)] BackwardLinkBehavior? BackwardLink);

    private sealed record RoleStageBehaviorWithVariant(
        [property: JsonPropertyOrder(0)] string Model,
        [property: JsonPropertyOrder(1)] string Variant,
        [property: JsonPropertyOrder(2)] string BasePrompt,
        [property: JsonPropertyOrder(3)] string Instructions,
        [property: JsonPropertyOrder(4)] BackwardLinkBehavior? BackwardLink,
        [property: JsonPropertyOrder(5)] ProcessStageRole Role);

    private sealed record NamedStageBehavior(
        [property: JsonPropertyOrder(0)] string Model,
        [property: JsonPropertyOrder(1)] string? Variant,
        [property: JsonPropertyOrder(2)] string Title,
        [property: JsonPropertyOrder(3)] string BasePrompt,
        [property: JsonPropertyOrder(4)] string Instructions,
        [property: JsonPropertyOrder(5)] BackwardLinkBehavior? BackwardLink);

    private sealed record NamedRoleStageBehavior(
        [property: JsonPropertyOrder(0)] string Model,
        [property: JsonPropertyOrder(1)] string? Variant,
        [property: JsonPropertyOrder(2)] string Title,
        [property: JsonPropertyOrder(3)] string BasePrompt,
        [property: JsonPropertyOrder(4)] string Instructions,
        [property: JsonPropertyOrder(5)] BackwardLinkBehavior? BackwardLink,
        [property: JsonPropertyOrder(6)] ProcessStageRole Role);

    private sealed record StageCompletionBehavior(
        [property: JsonPropertyOrder(0)] string ContentHash,
        [property: JsonPropertyOrder(1)] string CompletionCriteria);

    private sealed record BackwardLinkBehavior(
        [property: JsonPropertyOrder(0)] Guid TargetStageId,
        [property: JsonPropertyOrder(1)] int MaxRepeats);
}
