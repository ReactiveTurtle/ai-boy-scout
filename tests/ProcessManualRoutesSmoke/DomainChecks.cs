using System.Text.Json;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Domain.RuleReviews;
using Definition = TodoGraph.Domain.Processes.Process;

internal static class DomainChecks
{
    public static void Run(string output)
    {
        var definition = Definition.Create("Manual review safeguards", "Prepare current evidence"); definition.SetOpenCodeProfile("fixture/model", "Base", null);
        var block = definition.Blocks[0]; var source = block.Stages[0]; var next = block.AddStage("Protected destination", "Next work");
        block.ConfigureStageBehavior(source.Id, null, new([
            new StageTransition("next", "Enter protected Stage", next.Id) { Condition = "Evidence supports entering the next Stage", RequiresApproval = true },
            new StageTransition("finish", "Complete the process", null) { Condition = "Evidence supports completion", RequiresApproval = true }],
            [new("note", "Обоснование выбора", StageInputKind.Multiline, true)],
            [new("approve-next", "Approve destination", true) { ApprovalTransitionId = "next" }, new("approve-finish", "Approve completion", true) { ApprovalTransitionId = "finish" }],
            null, StageRouting.Conditions, StageRouteSelection.Manual));
        var workflow = source.Workflow!; var json = workflow.ToJson();
        Reject(() => new ProcessStageWorkflow(workflow.Transitions.Select(route => route with { Condition = new string('界', 6000) }).ToArray(), workflow.Fields, workflow.Actions, null, StageRouting.Conditions, StageRouteSelection.Manual));
        Reject(() => new ProcessStageWorkflow(workflow.Transitions.Select(route => route with { Label = "Multiline\nlabel" }).ToArray(), workflow.Fields, workflow.Actions, null, StageRouting.Conditions, StageRouteSelection.Manual));
        Check(ProcessStageWorkflow.FromJson(json)!.ToJson() == json, "Manual workflow JSON lost mode.");
        var snapshot = definition.CaptureSnapshot();
        foreach (var stage in snapshot.StageSnapshots) Check(ProcessStageSnapshot.Rehydrate(stage.Hash, stage.Model, stage.BasePrompt, stage.Instructions,
            stage.BackwardLink, stage.Role, stage.Variant, stage.Title, stage.CompletionCriteria, stage.Workflow, stage.Rules).Hash == stage.Hash, "Manual snapshot hash not stable.");
        var project = Project.Create("Manual guarded", output);
        ProjectTask Ready()
        {
            var task = project.CreateTask("Manual review", []); task.StartProcess(definition);
            var run = task.CurrentProcessRun!;
            Reject(() => task.CompleteCurrentProcessStage(new(null, null, null, "Agent tried to route", null) { Decision = new(null, "Forbidden choice", "next") }));
            Reject(() => task.CompleteCurrentProcessStage(new(null, null, null, "Agent tried passed", null) { Decision = new(true, "Forbidden polarity", null) }));
            task.CompleteCurrentProcessStage(new(null, null, null, "Work saved", null) { Decision = new(null, "Await human route", null) });
            return task;
        }
        foreach (var target in new[] { "next", "finish" })
        {
            var task = Ready(); var run = task.CurrentProcessRun!;
            var binding = RuleReviewProcessBoundary.BindExplicit(snapshot, source.Id, [next.Id]);
            var fields = new Dictionary<string, string> { ["note"] = "Current verified evidence" };
            var action = "approve-" + target;
            Reject(() => run.AuthorizeManualRoute(run.CurrentStageExecutionId!.Value, run.PendingInteractionId!.Value, 42, target, action, new Dictionary<string, string>(), []));
            run.SetRuleReviewConstraint(binding, new([new("Pending", null, "Missing mandatory review")], false));
            Reject(() => run.AuthorizeManualRoute(run.CurrentStageExecutionId!.Value, run.PendingInteractionId!.Value, 42, target, action, fields, []));
            run.SetRuleReviewConstraint(binding, new([], false));
            run.AuthorizeManualRoute(run.CurrentStageExecutionId!.Value, run.PendingInteractionId!.Value, 42, target, action, fields, []);
            run.SetRuleReviewConstraint(binding, new([new("Pending", null, "Review changed after authorization")], false));
            Reject(() => run.ApplyManualRoute(42, target));
            Check(run.IsWaitingForRoute && !run.HasAppliedManualRoute(42, target), "Review failure mutated selection.");
            run.SetRuleReviewConstraint(binding, new([], false)); run.ApplyManualRoute(42, target); run.ApplyManualRoute(42, target);
            Check(run.TaskLog.Count(entry => entry.Kind == ProcessRunLogEntryKind.ManualRouteSelected) == 1, "Domain replay selected twice.");
            Check(target == "finish" ? run.Status == ProcessRunStatus.Completed : run.CurrentStageId == next.Id, "Manual route destination lost.");
        }
        var guard = Ready().CurrentProcessRun!;
        Reject(() => guard.RequestUserPromptReformulation());
        Reject(() => guard.SubmitStageAction(guard.CurrentStageExecutionId!.Value, guard.PendingInteractionId!.Value, "approve-next", new Dictionary<string, string>(), []));
        File.WriteAllText(Path.Combine(output, "manual-workflow.json"), json);
        Console.WriteLine("PASS manual domain: stable JSON/hash, agent route/polarity rejected, required fields and exact addressed actions, protected destination/completion review at authorize AND apply, idempotent replay; question/action APIs cannot resume saved completed work.");
    }
    private static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    private static void Reject(Action action) { try { action(); } catch (ArgumentException) { return; } catch (InvalidOperationException) { return; } throw new Exception("Expected guarded rejection."); }
}
