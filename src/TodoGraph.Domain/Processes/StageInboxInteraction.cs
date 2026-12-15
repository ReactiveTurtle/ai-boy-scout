namespace TodoGraph.Domain.Processes;

public sealed record StageInboxForm(IReadOnlyList<StageInputField> Fields, IReadOnlyList<StageUserAction> Actions, bool RequiresApproval)
{
    public static StageInboxForm FromWorkflow(ProcessStageWorkflow workflow) => new(workflow.Fields, workflow.Actions,
        workflow.RequiresApproval == true || workflow.Transitions.Any(route => route.RequiresApproval == true));
}

// One interaction contract; channels only render the form and forward a selected action.
internal abstract class StageInboxInteraction
{
    public abstract StageInboxForm Form { get; }
    public abstract void Submit(ProcessRun run, SubmittedStageAction action);

    public static StageInboxInteraction? For(ProcessRun run) =>
        run.CurrentStageSnapshot?.Workflow is { } workflow ? new Configured(workflow, run.PendingAfterTransition?.Id) : null;

    private sealed class Configured(ProcessStageWorkflow workflow, string? selectedRouteId) : StageInboxInteraction
    {
        public override StageInboxForm Form { get; } = selectedRouteId is null ? StageInboxForm.FromWorkflow(workflow) : new(workflow.Fields,
            workflow.Actions.Where(action => !action.IsApproval || action.ApprovalTransitionId == selectedRouteId).ToArray(),
            workflow.Transitions.Single(route => route.Id == selectedRouteId).RequiresApproval == true);
        public override void Submit(ProcessRun run, SubmittedStageAction action) => run.ApplyConfiguredInboxAction(action);
    }

}
