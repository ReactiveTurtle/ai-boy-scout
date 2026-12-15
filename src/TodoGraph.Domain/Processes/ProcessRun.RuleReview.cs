using TodoGraph.Domain.RuleReviews;

namespace TodoGraph.Domain.Processes;

public sealed partial class ProcessRun
{
    // Loaded by the trusted repository, not an agent result field. Persistence rechecks freshness.
    private RuleReviewBinding? ruleReviewBinding;
    private RuleReviewGateResult? ruleReviewCoverage;
    public void SetRuleReviewConstraint(RuleReviewBinding binding, RuleReviewGateResult coverage)
    { ruleReviewBinding = binding; ruleReviewCoverage = coverage; }

    private void DemandRuleReview(Guid? target, bool success)
    {
        if (ruleReviewBinding is { } binding)
            RuleReviewProcessBoundary.Demand(binding, Snapshot, ruleReviewCoverage!, target, success);
    }
    private Guid? SequentialTarget(int blockIndex, int stageIndex)
    {
        var block = Snapshot.Blocks[blockIndex];
        return stageIndex + 1 < block.Stages.Count ? block.Stages[stageIndex + 1].StageId
            : blockIndex + 1 < Snapshot.Blocks.Count ? Snapshot.Blocks[blockIndex + 1].Stages[0].StageId : null;
    }
}
