using System.Text.Json;
using TodoGraph.Application.Processes;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Domain.RuleReviews;
using Definition = TodoGraph.Domain.Processes.Process;

internal static class ContractChecks
{
    public static void Run(string output)
    {
        var process = Definition.Create("Conditional execution", "Work with evidence");
        process.SetOpenCodeProfile("fixture/model", "Common prompt", null);
        var block = process.Blocks[0]; var first = block.Stages[0]; var next = block.AddStage("Legacy neighbor", "Finish sequentially");
        const string legacyJson = "{\"transitions\":[{\"id\":\"done\",\"label\":\"Finish\",\"targetStageId\":null,\"requiresCompletion\":true},{\"id\":\"revise\",\"label\":\"Revise\",\"targetStageId\":null,\"requiresCompletion\":false}],\"fields\":[],\"actions\":[{\"id\":\"approve\",\"label\":\"Approve\",\"isApproval\":true}],\"requiresApproval\":true}";
        var oldWorkflow = ProcessStageWorkflow.FromJson(legacyJson)!;
        Check(oldWorkflow.ToJson() == legacyJson, "Legacy workflow bytes changed.");
        block.ConfigureStageBehavior(first.Id, "Legacy common criterion", oldWorkflow);
        var oldSnapshot = process.CaptureSnapshot();
        var project = Project.Create("Contract fixture", output);
        var oldTask = project.CreateTask("Legacy task", []); oldTask.StartProcess(process);
        Reject(() => oldTask.CompleteCurrentProcessStage(Result("done", null)));
        Reject(() => oldTask.CompleteCurrentProcessStage(Result("done", true)));
        var routes = new[] {
            new StageTransition("release", "Release", next.Id) { Condition = "Current result is reviewed", RequiresApproval = true },
            new StageTransition("archive", "Archive", null) { Condition = "Archive the current result", RequiresApproval = true },
            new StageTransition("implement", "Implement", first.Id) { Condition = "Work remains incomplete", RequiresApproval = false } };
        var actions = new[] {
            new StageUserAction("approve-release", "Approve release", true) { ApprovalTransitionId = "release" },
            new StageUserAction("approve-archive", "Approve archive", true) { ApprovalTransitionId = "archive" },
            new StageUserAction("clarify", "Clarify", false) };
        var workflow = new ProcessStageWorkflow(routes, [], actions, null, StageRouting.Conditions);
        Reject(() => new ProcessStageWorkflow(routes, [], actions, true, StageRouting.Conditions));
        Reject(() => new ProcessStageWorkflow(routes, [], actions, null));
        Reject(() => new ProcessStageWorkflow(routes.Select(route => route with { RequiresCompletion = false }).ToArray(), [], actions, null, StageRouting.Conditions));
        Reject(() => new ProcessStageWorkflow(routes.Select(route => route with { Condition = " " }).ToArray(), [], actions, null, StageRouting.Conditions));
        Reject(() => new ProcessStageWorkflow(routes, [], [], null, StageRouting.Conditions));
        Reject(() => new ProcessStageWorkflow(routes, [], actions, null, (StageRouting)33));
        var wire = workflow.ToJson();
        Check(!wire.Contains("requiresCompletion") && ProcessStageWorkflow.FromJson(wire)!.ToJson() == wire, "Conditional wire lost its format.");
        Check(!JsonDocument.Parse(wire).RootElement.TryGetProperty("requiresApproval", out _), "Stage-wide approval leaked into conditional JSON.");
        block.ConfigureStageBehavior(first.Id, null, workflow);
        var source = ProcessTextCodec.Write(process);
        Check(ProcessTextCodec.Read(source).Blocks[0].Stages[0].Workflow!.ToJson() == wire, "Text codec lost independent conditions.");
        var snapshot = process.CaptureSnapshot();
        foreach (var stage in snapshot.StageSnapshots.Concat(oldSnapshot.StageSnapshots))
            Check(stage.Hash == ProcessStageSnapshot.Rehydrate(stage.Hash, stage.Model, stage.BasePrompt, stage.Instructions,
                stage.BackwardLink, stage.Role, stage.Variant, stage.Title, stage.CompletionCriteria, stage.Workflow, stage.Rules).Hash, "New or legacy snapshot hash failed rehydration.");
        Check(oldTask.CurrentProcessRun!.CurrentStageSnapshot!.Workflow!.ToJson() == legacyJson, "Converting definition changed old run.");
        var task = project.CreateTask("Conditional task", []); task.StartProcess(process); var run = task.CurrentProcessRun!;
        Reject(() => task.CompleteCurrentProcessStage(Result("implement", false)));
        Reject(() => task.CompleteCurrentProcessStage(Result("release", null)));
        task.CompleteCurrentProcessStage(Result("implement", null));
        Check(run.CurrentStageId == first.Id && run.StageExecutions.Count == 2, "Independent unapproved route did not run.");
        Ask(task, new("Result.md", "# Current result"));
        Reject(() => run.SubmitStageAction(run.CurrentStageExecutionId!.Value, run.PendingInteractionId!.Value, "approve-release", new Dictionary<string, string>(), [Guid.NewGuid()]));
        Submit(run, "approve-archive");
        Reject(() => task.CompleteCurrentProcessStage(Result("release", null)));
        Ask(task); Submit(run, "clarify");
        Reject(() => task.CompleteCurrentProcessStage(Result("release", null)));
        Ask(task); Submit(run, "approve-release");
        Reject(() => task.CompleteCurrentProcessStage(Result("release", null) with { Artifacts = [new("Result.md", "# Revised", run.LatestMarkdownArtifactIds().Single())] }));
        var binding = RuleReviewProcessBoundary.BindExplicit(snapshot, first.Id, [next.Id]);
        run.SetRuleReviewConstraint(binding, new([new("Pending", null, "Current check missing")], false));
        Reject(() => task.CompleteCurrentProcessStage(Result("release", null)));
        run.SetRuleReviewConstraint(binding, new([], false));
        task.CompleteCurrentProcessStage(Result("release", null));
        Check(run.CurrentStageId == next.Id, "Exact route approval failed.");
        task.CompleteCurrentProcessStage(new(null, null, null, "Legacy neighbor finished", null));
        Check(run.Status == ProcessRunStatus.Completed, "Mixed workflow completion failed.");
        var finish = project.CreateTask("Conditional finish", []); finish.StartProcess(process); var finishRun = finish.CurrentProcessRun!;
        Ask(finish); Submit(finishRun, "approve-release"); Reject(() => finish.CompleteCurrentProcessStage(Result("archive", null)));
        Ask(finish); Submit(finishRun, "approve-archive");
        finishRun.SetRuleReviewConstraint(binding, new([new("Pending", null, "Current check missing")], false));
        Reject(() => finish.CompleteCurrentProcessStage(Result("archive", null)));
        finishRun.SetRuleReviewConstraint(binding, new([], false)); finish.CompleteCurrentProcessStage(Result("archive", null));
        Check(finishRun.Status == ProcessRunStatus.Completed, "Approved conditional null target failed.");
        Reject(() => RuleReviewProcessBoundary.Bind(snapshot, first.Id));

        // Infrastructure recovery is not an implicit per-Stage format conversion.
        var recovery = Definition.Create("Recovery format fence", "Old instructions"); recovery.SetOpenCodeProfile("fixture/model", "Base", null);
        var recoveryTask = project.CreateTask("Technical wait", []); recoveryTask.StartProcess(recovery); var recoveryRun = recoveryTask.CurrentProcessRun!;
        recoveryRun.SetOpenCodeChat(recoveryRun.CurrentStageExecutionId!.Value, "ses_conditional_recovery", "http://localhost/session/ses_conditional_recovery");
        recoveryTask.CompleteCurrentProcessStage(new(null, null, "API unavailable", "Technical wait", null));
        var recoveryFirst = recovery.Blocks[0].Stages[0]; recovery.Blocks[0].UpdateStageInstructions(recoveryFirst.Id, "Corrected instructions");
        recovery.Blocks[0].ConfigureStageBehavior(recoveryFirst.Id, null, new([new StageTransition("done", "Done", null) { Condition = "Work complete", RequiresApproval = false }], [], [], null, StageRouting.Conditions));
        File.WriteAllText(Path.Combine(output, "domain-source.md"), source);
        Console.WriteLine("PASS domain: exact legacy JSON/hash rehydration; conditional codec/no polarity; independent route selection, exact route/version approval; adjacent approval/question/revised docs rejected; explicit review entry/finish guards; mixed legacy Stage and immutable snapshots; no implicit format conversion through technical recovery.");
    }
    private static ProcessStageResult Result(string route, bool? passed) => new(null, null, null, "Verified fixture result", null) { Decision = new(passed, "Actual evidence for the selected condition", route) };
    private static void Ask(ProjectTask task, ProcessArtifactResult? artifact = null) => task.CompleteCurrentProcessStage(new(null, null, "Choose the appropriate configured approval", "Current result for review", null)
        { Decision = new(null, "Waiting for human intent", null), Artifacts = artifact is null ? [] : [artifact] });
    private static void Submit(ProcessRun run, string action) => run.SubmitStageAction(run.CurrentStageExecutionId!.Value, run.PendingInteractionId!.Value, action, new Dictionary<string, string>(), run.LatestMarkdownArtifactIds());
    private static void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
    private static void Reject(Action action) { try { action(); } catch (ArgumentException) { return; } catch (InvalidOperationException) { return; } throw new Exception("Expected guarded rejection."); }
}
