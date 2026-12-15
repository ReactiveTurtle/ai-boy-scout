using TodoGraph.Domain.RuleReviews;

namespace TodoGraph.Domain.Processes;

public sealed partial class ProcessRun
{
    public RunProjectStageRules? ProjectStageRules { get; private set; }

    // Trusted persistence capture/restore, never an agent result field. No setter for replacing a pinned choice.
    public void PinProjectStageRules(RunProjectStageRules rules)
    {
        if (ProjectStageRules is not null) throw new InvalidOperationException("Проектный набор этого запуска уже закреплён.");
        ArgumentNullException.ThrowIfNull(rules);
        ProjectStageRules = rules.CopyFor(Id, Snapshot);
    }
}
