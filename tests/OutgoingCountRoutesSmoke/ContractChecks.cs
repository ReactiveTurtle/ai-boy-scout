using System.Text.Json;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Processes;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Domain.RuleReviews;
using Definition = TodoGraph.Domain.Processes.Process;

internal static class ContractChecks
{
    public static StageTransition Route(string id, Guid? target = null, string? condition = null, bool approval = false) =>
        new(id, null, target) { Condition = condition, RequiresApproval = approval };
    public static ProcessStageWorkflow Workflow(StageTransition[] routes, StageUserAction[]? actions = null, StageRouteSelection? selection = null) =>
        new(routes, [], actions ?? [], null, StageRouting.OutgoingCount, selection);
    public static ProcessStageResult Result(string? route, bool? passed = null) => new(null, null, null, "Current verified work", null)
        { Decision = new(passed, "Actual evidence for this direction", route) };
    public static void Check(bool value, string message) { if (!value) throw new Exception(message); }
    public static void Reject(Action action)
    {
        try { action(); } catch (ArgumentException) { return; } catch (InvalidOperationException) { return; }
        throw new Exception("Expected guarded rejection.");
    }
    public static void Run(string output)
    {
        var single = Workflow([Route("next")]);
        var json = single.ToJson();
        Check(!json.Contains("label") && !json.Contains("condition") && !json.Contains("requiresCompletion"), "Single route retained label, condition or legacy polarity.");
        Check(ProcessStageWorkflow.FromJson(json)!.ToJson() == json, "OutgoingCount JSON round-trip failed.");
        Reject(() => Workflow([]));
        Reject(() => Workflow([Route("next", condition: "Even true is still a condition")]));
        Reject(() => Workflow([Route("next", condition: "")]));
        Reject(() => Workflow([Route("next") with { Label = "Name" }]));
        Reject(() => Workflow([Route("next") with { Label = "" }]));
        Reject(() => Workflow([Route("next") with { RequiresCompletion = false }]));
        Reject(() => Workflow([Route("next"), Route("other", condition: "Other evidence")]));
        Reject(() => Workflow([Route("next", condition: "First evidence"), Route("other")]));
        Reject(() => Workflow([Route("next", condition: " "), Route("other", condition: "Other evidence")]));
        Reject(() => Workflow([Route("next", condition: new string('x', 8001)), Route("other", condition: "Other evidence")]));
        Reject(() => Workflow([Route("next", condition: "First evidence"), Route("next", condition: "Other evidence")]));
        Reject(() => new ProcessStageWorkflow(single.Transitions, [], [], false, StageRouting.OutgoingCount));
        Reject(() => new ProcessStageWorkflow(single.Transitions, [], [], null, (StageRouting)44));
        Reject(() => new ProcessStageWorkflow([new("next", "Old format", null)], [], [], null, StageRouting.Conditions));
        var branches = Workflow([Route("next", condition: "First evidence"), Route("other", condition: "Other evidence")]);
        Reject(() => Workflow([branches.Transitions[0]])); // Removing the second does not silently erase the first condition.
        _ = Workflow([branches.Transitions[0] with { Condition = null }]);
        _ = Workflow(Enumerable.Range(0, 64).Select(i => Route("route_" + i, condition: "Evidence " + i)).ToArray());
        Reject(() => Workflow(Enumerable.Range(0, 65).Select(i => Route("route_" + i, condition: "Evidence " + i)).ToArray()));
        Reject(() => Workflow(Enumerable.Range(0, 33).Select(i => Route("route_" + i, condition: "Evidence " + i)).ToArray(), selection: StageRouteSelection.Manual));
        Reject(() => Workflow([Route("a", condition: new string('界', 6000)), Route("b", condition: "Other")], selection: StageRouteSelection.Manual));

        var process = Definition.Create("Count-based guards", "Complete the actual stage work");
        process.SetOpenCodeProfile("fixture/model", "Base prompt", null);
        var block = process.Blocks[0]; var first = block.Stages[0]; var next = block.AddStage("Protected destination", "Complete next work");
        const string legacy = "{\"transitions\":[{\"id\":\"next\",\"label\":\"Next\",\"targetStageId\":null,\"requiresCompletion\":true}],\"fields\":[],\"actions\":[],\"requiresApproval\":false}";
        block.ConfigureStageBehavior(first.Id, "Legacy criterion", ProcessStageWorkflow.FromJson(legacy));
        var project = Project.Create("Contract project", output);
        var old = project.CreateTask("Keep old semantics", []); old.StartProcess(process);
        var oldSnapshot = JsonSerializer.Serialize(old.CurrentProcessRun!.Snapshot);
        Reject(() => old.CompleteCurrentProcessStage(Result("next")));
        block.ConfigureStageBehavior(first.Id, "Work context, not a routing condition", Workflow([Route("next", next.Id)]));
        var source = ProcessTextCodec.Write(process);
        Check(ProcessTextCodec.Read(source).Blocks[0].Stages[0].Workflow!.ToJson() == first.Workflow!.ToJson(), "Source codec lost count-based routes.");
        var snapshot = process.CaptureSnapshot();
        foreach (var stage in snapshot.StageSnapshots.Concat(old.CurrentProcessRun.Snapshot.StageSnapshots))
            Check(stage.Hash == ProcessStageSnapshot.Rehydrate(stage.Hash, stage.Model, stage.BasePrompt, stage.Instructions,
                stage.BackwardLink, stage.Role, stage.Variant, stage.Title, stage.CompletionCriteria, stage.Workflow, stage.Rules).Hash, "Snapshot rehydration failed.");
        Check(JsonSerializer.Serialize(old.CurrentProcessRun.Snapshot) == oldSnapshot && old.CurrentProcessRun.CurrentStageSnapshot!.Workflow!.ToJson() == legacy, "Opt-in changed old execution.");
        var task = project.CreateTask("Single automatic direction", []); task.StartProcess(process); var run = task.CurrentProcessRun!;
        Reject(() => task.CompleteCurrentProcessStage(Result("next", true)));
        Reject(() => task.CompleteCurrentProcessStage(Result("missing")));
        Reject(() => task.CompleteCurrentProcessStage(Result(null)));
        Reject(() => RuleReviewProcessBoundary.Bind(snapshot, first.Id));
        var binding = RuleReviewProcessBoundary.BindExplicit(snapshot, first.Id, [next.Id]);
        run.SetRuleReviewConstraint(binding, new([new("Pending", null, "Missing review")], false));
        Reject(() => task.CompleteCurrentProcessStage(Result("next")));
        run.SetRuleReviewConstraint(binding, new([], false));
        task.CompleteCurrentProcessStage(Result("next"));
        Check(run.CurrentStageId == next.Id && run.TaskLog.Any(log => log.Kind == ProcessRunLogEntryKind.StageAssessment && log.Text.Contains("безусловная связь") && !log.Text.Contains("Пройдено:")), "Single direction retained conditional/passed behavior.");

        var actions = new[] { new StageUserAction("approve-next", "Approve current editions", true) { ApprovalTransitionId = "next" }, new("clarify", "Clarify", false) };
        var approvedRoute = Route("next", approval: true);
        Reject(() => Workflow([approvedRoute]));
        block.ConfigureStageBehavior(first.Id, null, Workflow([approvedRoute], actions));
        var approvalTask = project.CreateTask("Unconditional direction still needs approval", []); approvalTask.StartProcess(process);
        var approvalRun = approvalTask.CurrentProcessRun!;
        Reject(() => approvalTask.CompleteCurrentProcessStage(Result("next")));
        void Ask(ProcessArtifactResult[]? artifacts = null) => approvalTask.CompleteCurrentProcessStage(Result(null) with
            { UserPrompt = "Review actual editions and choose the configured action", Artifacts = artifacts ?? [] });
        void Submit(string action) => approvalRun.SubmitStageAction(approvalRun.CurrentStageExecutionId!.Value, approvalRun.PendingInteractionId!.Value,
            action, new Dictionary<string, string>(), approvalRun.LatestMarkdownArtifactIds());
        Ask([new("Result.md", "# Current edition")]); Submit("clarify");
        Reject(() => approvalTask.CompleteCurrentProcessStage(Result("next")));
        Ask(); Submit("approve-next");
        Reject(() => approvalTask.CompleteCurrentProcessStage(Result("next") with { Artifacts = [new("Result.md", "# Changed after approval", approvalRun.LatestMarkdownArtifactIds().Single())] }));
        var terminalBinding = RuleReviewProcessBoundary.BindExplicit(approvalRun.Snapshot, first.Id, []);
        approvalRun.SetRuleReviewConstraint(terminalBinding, new([new("Pending", null, "Missing review")], false));
        Reject(() => approvalTask.CompleteCurrentProcessStage(Result("next")));
        approvalRun.SetRuleReviewConstraint(terminalBinding, new([], false));
        approvalTask.CompleteCurrentProcessStage(Result("next"));
        Check(approvalRun.Status == ProcessRunStatus.Completed, "Approved unconditional completion did not finish.");

        block.ConfigureStageBehavior(first.Id, null, Workflow([Route("next")], selection: StageRouteSelection.Manual));
        var manual = project.CreateTask("Single manual direction remains explicit", []); manual.StartProcess(process); var manualRun = manual.CurrentProcessRun!;
        Reject(() => manual.CompleteCurrentProcessStage(Result("next")));
        manual.CompleteCurrentProcessStage(Result(null));
        Check(manualRun.IsWaitingForRoute, "One manual route was silently auto-selected.");
        manualRun.AuthorizeManualRoute(manualRun.CurrentStageExecutionId!.Value, manualRun.PendingInteractionId!.Value, 42, "next", null, new Dictionary<string, string>(), []);
        manualRun.ApplyManualRoute(42, "next"); manualRun.ApplyManualRoute(42, "next");
        Check(manualRun.Status == ProcessRunStatus.Completed && manualRun.TaskLog.Count(log => log.Kind == ProcessRunLogEntryKind.ManualRouteSelected) == 1, "Manual single direction replay failed.");

        var recovery = Definition.Create("Recovery format fence", "Old work"); recovery.SetOpenCodeProfile("fixture/model", "Base", null);
        var recoveryTask = project.CreateTask("Exact old wait", []); recoveryTask.StartProcess(recovery); var recoveryRun = recoveryTask.CurrentProcessRun!;
        recoveryRun.SetOpenCodeChat(recoveryRun.CurrentStageExecutionId!.Value, "ses_count_recovery", "http://localhost/session/ses_count_recovery");
        recoveryTask.CompleteCurrentProcessStage(new(null, null, "Technical wait", "No new approval", null));
        recovery.Blocks[0].UpdateStageInstructions(recovery.Blocks[0].Stages[0].Id, "Corrected work");
        recovery.Blocks[0].ConfigureStageBehavior(recovery.Blocks[0].Stages[0].Id, null, single);
        File.WriteAllText(Path.Combine(output, "domain-source.md"), source);
        Console.WriteLine("PASS count-based domain: single/multiple validation, no names/polarity, explicit opt-in and immutable historical hashes; automatic/manual directions, exact approval/edition guards, protected entry/terminal review, no implicit recovery conversion.");
    }
}
