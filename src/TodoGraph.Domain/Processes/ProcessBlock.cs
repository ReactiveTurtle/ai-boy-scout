using Common.Domain;

namespace TodoGraph.Domain.Processes;

/// <summary>An ordered group of stages within a Process.</summary>
public sealed class ProcessBlock : BaseEntity
{
    private readonly List<ProcessStage> stages = [];

    private ProcessBlock()
    {
    }

    private ProcessBlock(Guid id) : base(id) { }

    internal static ProcessBlock FromDefinition(ProcessBlockDefinition definition)
    {
        var block = new ProcessBlock(definition.Id);
        foreach (var item in definition.Stages)
        {
            var stage = new ProcessStage(item.Id, item.Title, item.Instructions, item.Role);
            stage.SetOpenCodeProfileOverride(item.Model, item.Variant);
            stage.SetPosition(block.stages.Count);
            block.stages.Add(stage);
        }
        foreach (var item in definition.Stages)
        {
            if (item.BackwardLink is { } link) block.SetBackwardLink(item.Id, link.TargetStageId, link.MaxRepeats);
            block.ConfigureStageBehavior(item.Id, item.CompletionCriteria, item.Workflow);
            if ((item.BeforeInstructions is not null || item.AfterInstructions is not null) && item.Workflow?.Routing != StageRouting.OutgoingCount)
                throw new ArgumentException("Промпты до/после задаются при явном переводе этапа на OutgoingCount.");
            block.GetStage(item.Id).SetPromptInstructions(item.BeforeInstructions, item.AfterInstructions);
            block.SetStageRules(item.Id, item.Rules);
        }
        return block;
    }

    internal void ApplyValidatedDefinition(ProcessBlock candidate)
    {
        var updated = candidate.stages.Select(stage =>
        {
            var existing = stages.SingleOrDefault(item => item.Id == stage.Id);
            if (existing is null) return stage;
            existing.CopyValidatedDefinition(stage);
            return existing;
        }).ToArray();
        stages.Clear();
        stages.AddRange(updated);
        SetStagePositions();
    }

    internal ProcessBlock(string initialStageInstructions)
    {
        var initialStage = new ProcessStage("Этап 1", initialStageInstructions);
        initialStage.SetPosition(0);
        stages.Add(initialStage);
    }

    public int Position { get; internal set; }
    public IReadOnlyList<ProcessStage> Stages => stages.AsReadOnly();

    public ProcessStage AddStage(string instructions, ProcessStageRole role = ProcessStageRole.Standard)
    {
        var stage = new ProcessStage($"Этап {stages.Count + 1}", instructions, role);
        stage.SetPosition(stages.Count);
        stages.Add(stage);
        return stage;
    }

    public ProcessStage AddStage(string title, string instructions, ProcessStageRole role = ProcessStageRole.Standard)
    {
        var stage = new ProcessStage(title, instructions, role);
        stage.SetPosition(stages.Count);
        stages.Add(stage);
        return stage;
    }

    public void UpdateStageInstructions(Guid stageId, string instructions) =>
        GetStage(stageId).UpdateInstructions(instructions);

    public void UpdateStageTitle(Guid stageId, string title) => GetStage(stageId).UpdateTitle(title);

    public void SetStageRules(Guid stageId, IEnumerable<ProcessStageRule> rules) => GetStage(stageId).SetRules(rules);

    public void UpdateStageCompletionCriteria(Guid stageId, string? criteria)
    {
        var stage = GetStage(stageId);
        if (stage.Workflow is { Routing: null } && string.IsNullOrWhiteSpace(criteria))
            throw new ArgumentException("Remove the workflow before clearing its completion criterion.");
        stage.UpdateCompletionCriteria(criteria);
    }

    public void ConfigureStageBehavior(Guid stageId, string? criteria, ProcessStageWorkflow? workflow)
    {
        var stage = GetStage(stageId);
        if ((stage.BeforeInstructions is not null || stage.AfterInstructions is not null) && workflow?.Routing != StageRouting.OutgoingCount)
            throw new ArgumentException("Сначала явно удалите промпты до/после перед сменой формата этапа.");
        if (workflow is not null && (workflow.Routing is null && string.IsNullOrWhiteSpace(criteria) || workflow.Transitions.Any(route =>
            route.TargetStageId is { } target && stages.All(item => item.Id != target))))
            throw new ArgumentException("A configured workflow needs completion criteria and targets within its block.");
        if (workflow is not null && stage.BackwardLink is not null)
            throw new ArgumentException("Remove the legacy backward link before configuring workflow transitions.");
        stage.UpdateCompletionCriteria(criteria);
        stage.SetWorkflow(workflow);
    }

    internal void SetStageRole(Guid stageId, ProcessStageRole role) => GetStage(stageId).SetRole(role);


    public void SetStageOpenCodeProfileOverride(Guid stageId, string? modelOverride, string? variantOverride) =>
        GetStage(stageId).SetOpenCodeProfileOverride(modelOverride, variantOverride);

    public void RemoveStage(Guid stageId)
    {
        var stage = GetStage(stageId);
        if (stages.Count == 1)
            throw new InvalidOperationException("A ProcessBlock must contain at least one stage.");
        if (stages.Any(candidate => candidate.BackwardLink?.TargetStageId == stageId))
            throw new InvalidOperationException("Remove links targeting this stage before removing it.");
        if (stages.Any(candidate => candidate.Id != stageId && candidate.Workflow?.Transitions.Any(route => route.TargetStageId == stageId) == true))
            throw new InvalidOperationException("Remove transitions targeting this Stage before removing it.");

        stages.Remove(stage);
        SetStagePositions();
    }

    public void ReorderStages(IReadOnlyList<Guid> orderedStageIds)
    {
        ArgumentNullException.ThrowIfNull(orderedStageIds);

        var currentStageIds = stages.Select(stage => stage.Id).ToHashSet();
        if (orderedStageIds.Count != stages.Count ||
            orderedStageIds.Distinct().Count() != stages.Count ||
            !currentStageIds.SetEquals(orderedStageIds))
        {
            throw new ArgumentException(
                "The new order must contain every stage exactly once.",
                nameof(orderedStageIds));
        }

        var stagesById = stages.ToDictionary(stage => stage.Id);
        var reorderedStages = orderedStageIds.Select(stageId => stagesById[stageId]).ToArray();
        var positions = reorderedStages
            .Select((stage, index) => (stage.Id, index))
            .ToDictionary(item => item.Id, item => item.index);
        foreach (var (stage, sourceIndex) in reorderedStages.Select((stage, index) => (stage, index)))
        {
            if (stage.BackwardLink is { } link && positions[link.TargetStageId] >= sourceIndex)
                throw new ArgumentException("A backward link must target an earlier stage.", nameof(orderedStageIds));
        }

        stages.Clear();
        stages.AddRange(reorderedStages);
        SetStagePositions();
    }

    public void ConnectBackward(Guid sourceStageId, Guid targetStageId, int maxRepeats)
    {
        var source = GetStage(sourceStageId);
        if (source.BackwardLink is not null)
            throw new InvalidOperationException("The stage already has a backward link.");

        SetBackwardLink(sourceStageId, targetStageId, maxRepeats);
    }

    public void SetBackwardLink(Guid sourceStageId, Guid targetStageId, int maxRepeats)
    {
        if (maxRepeats <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxRepeats), "The repeat limit must be positive.");

        var source = GetStage(sourceStageId);
        var target = GetStage(targetStageId);
        if (source.Workflow is not null) throw new ArgumentException("A workflow Stage cannot also use a legacy backward link.");
        var sourceIndex = stages.IndexOf(source);
        var targetIndex = stages.IndexOf(target);
        if (targetIndex >= sourceIndex)
            throw new ArgumentException("A backward link must target an earlier stage.", nameof(targetStageId));

        source.SetBackwardLink(new ProcessStageBackwardLink(targetStageId, maxRepeats));
    }

    public void RemoveBackwardLink(Guid sourceStageId) => GetStage(sourceStageId).SetBackwardLink(null);

    internal ProcessBlockSnapshot CaptureSnapshot(
        string processModel,
        string? processVariant,
        string processPrompt,
        IDictionary<string, ProcessStageSnapshot> stageSnapshotsByHash)
    {
        var stageReferences = new List<ProcessStageSnapshotReference>(stages.Count);
        foreach (var stage in stages)
        {
            var snapshot = stage.CaptureSnapshot(processModel, processVariant, processPrompt);
            if (stageSnapshotsByHash.TryGetValue(snapshot.Hash, out var existingSnapshot))
            {
                if (!existingSnapshot.HasSameContent(snapshot))
                    throw new InvalidOperationException("A stage snapshot hash collision was detected.");
            }
            else
            {
                stageSnapshotsByHash.Add(snapshot.Hash, snapshot);
            }

            stageReferences.Add(new ProcessStageSnapshotReference(stage.Id, snapshot.Hash, stage.Position));
        }

        return new ProcessBlockSnapshot(Id, Position, stageReferences);
    }

    private ProcessStage GetStage(Guid stageId) =>
        stages.SingleOrDefault(stage => stage.Id == stageId)
        ?? throw new ArgumentException("The stage does not belong to this ProcessBlock.", nameof(stageId));

    private void SetStagePositions()
    {
        for (var index = 0; index < stages.Count; index++)
            stages[index].SetPosition(index);
    }

    internal void SetPosition(int position) => Position = position;
}
