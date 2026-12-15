using System.Text.Json;
using TodoGraph.Api.OpenCode;
using TodoGraph.Application.Processes;
using TodoGraph.Domain.Processes;
using TodoGraph.Domain.Projects;
using TodoGraph.Domain.RuleReviews;
using Definition = TodoGraph.Domain.Processes.Process;
using static ContractChecks;

internal static class PromptDomainChecks
{
    public static Definition Create(bool manual = false)
    {
        var process = Definition.Create("Ordered prompt phases", "MAIN_WORK"); process.SetOpenCodeProfile("fixture/model", "Existing permissions only", null);
        var block = process.Blocks[0]; var source = block.Stages[0]; var target = block.AddStage("Target", "TARGET_MAIN");
        block.ConfigureStageBehavior(source.Id, null, Workflow([
            Route("chosen", target.Id, "Selected evidence") with { AfterSourceInstructions = "EXIT_CHOSEN", BeforeTargetInstructions = "ENTRY_CHOSEN" },
            Route("other", target.Id, "Other evidence") with { AfterSourceInstructions = "EXIT_OTHER", BeforeTargetInstructions = "ENTRY_OTHER" }], selection: manual ? StageRouteSelection.Manual : null));
        block.ConfigureStageBehavior(target.Id, null, Workflow([Route("finish")]));
        process.ApplyDefinition(ProcessDefinition.From(process) with { Blocks = [new(block.Id,
            ProcessDefinition.From(process).Blocks[0].Stages.Select((stage, i) => stage with
                { BeforeInstructions = i == 0 ? "COMMON_BEFORE" : "TARGET_BEFORE", AfterInstructions = i == 0 ? "COMMON_AFTER" : "TARGET_AFTER" }).ToArray())] });
        return process;
    }

    public static ProcessRun Reload(ProcessRun run, IReadOnlyList<ProcessRunLogEntry>? log = null) => ProcessRun.Rehydrate(run.Id, run.Snapshot, run.Status, run.CurrentBlockId, run.CurrentStageId,
        run.CurrentUserPrompt, run.PendingUserResponse, run.Error, run.BackwardLinkRepeatCounts, log ?? run.TaskLog, run.StageExecutions,
        run.CurrentStageExecutionId, run.CurrentGitLabDiscussionId, run.CurrentGitLabDiscussionThroughSequence, run.Artifacts,
        run.CurrentArtifactId, run.PendingInteractionId, run.LastUserAction);

    public static Definition CreateBeforeOnly()
    {
        var process = Create(); var definition = ProcessDefinition.From(process);
        process.ApplyDefinition(definition with { Blocks = definition.Blocks.Select(block => block with { Stages = block.Stages.Select(stage => stage with
            { AfterInstructions = null, Workflow = new(stage.Workflow!.Transitions.Select(route => route with { AfterSourceInstructions = null }).ToArray(),
                stage.Workflow.Fields, stage.Workflow.Actions, stage.Workflow.RequiresApproval, stage.Workflow.Routing, stage.Workflow.Selection) }).ToArray() }).ToArray() });
        return process;
    }

    public static void Run(string output)
    {
        var process = Create(); var source = ProcessTextCodec.Write(process); var parsed = ProcessTextCodec.Read(source);
        Check(source.Contains("<!-- todograph:before -->") && source.Contains("<!-- todograph:after -->") &&
            ProcessTextCodec.Write(parsed) == source, "Prompt source markers did not round-trip.");
        var sourceId = process.Blocks[0].Stages[0].Id; var targetId = process.Blocks[0].Stages[1].Id;
        foreach (var snapshot in process.CaptureSnapshot().StageSnapshots)
        {
            Check(ProcessStageSnapshot.Rehydrate(snapshot.Hash, snapshot.Model, snapshot.BasePrompt, snapshot.Instructions, snapshot.BackwardLink,
                snapshot.Role, snapshot.Variant, snapshot.Title, snapshot.CompletionCriteria, snapshot.Workflow, snapshot.Rules,
                snapshot.BeforeInstructions, snapshot.AfterInstructions).Hash == snapshot.Hash, "Prompt snapshot hash not stable.");
            Reject(() => ProcessStageSnapshot.Rehydrate(snapshot.Hash, snapshot.Model, snapshot.BasePrompt, snapshot.Instructions, snapshot.BackwardLink,
                snapshot.Role, snapshot.Variant, snapshot.Title, snapshot.CompletionCriteria, snapshot.Workflow, snapshot.Rules,
                "TAMPERED", snapshot.AfterInstructions));
        }
        Reject(() => Workflow([Route("finish") with { BeforeTargetInstructions = "No destination exists" }]));
        Reject(() => Workflow([Route("finish") with { AfterSourceInstructions = " " }]));
        Reject(() => Workflow([Route("finish") with { AfterSourceInstructions = new string('x', 8001) }]));
        var invalid = parsed with { Blocks = parsed.Blocks.Select(block => block with { Stages = block.Stages.Select(stage => stage with { Workflow = null }).ToArray() }).ToArray() };
        Reject(() => process.ApplyDefinition(invalid));
        Check(ProcessTextCodec.Write(process) == source, "Invalid prompt config partially mutated graph.");
        Reject(() => process.Blocks[0].ConfigureStageBehavior(sourceId, null, null));
        var bareTarget = parsed.Blocks[0].Stages[1] with { Instructions = "x", BeforeInstructions = null, AfterInstructions = null };
        var allowance = ProcessDefinition.InstructionBudgetBytes - ProcessDefinition.InstructionBytes(parsed.Prompt, bareTarget);
        var tooLarge = parsed with { Blocks = parsed.Blocks.Select(block => block with { Stages = block.Stages.Select(stage => stage.Id == targetId
            ? bareTarget with { Instructions = new string('x', allowance + 1) } : stage).ToArray() }).ToArray() };
        Check(ProcessDefinition.InstructionBytes(parsed.Prompt, tooLarge.Blocks[0].Stages[1]) == ProcessDefinition.InstructionBudgetBytes,
            "Incoming-budget fixture must fit without the incoming route instructions.");
        Reject(() => process.ApplyDefinition(tooLarge));
        var project = Project.Create("Prompt contract fixture", output); var task = project.CreateTask("Ordered phases", []); task.StartProcess(process); var run = task.CurrentProcessRun!;
        var main = StagePromptInstructions.WorkText(run);
        Check(main.IndexOf("COMMON_BEFORE", StringComparison.Ordinal) < main.IndexOf("MAIN_WORK", StringComparison.Ordinal) && !main.Contains("EXIT_CHOSEN") && !main.Contains("EXIT_OTHER"), "After prompts leaked into executable main work.");
        var safeWorkflow = StagePromptInstructions.RoutingWorkflow(run.CurrentStageSnapshot!)!.ToJson();
        Check(!safeWorkflow.Contains("EXIT_") && !safeWorkflow.Contains("ENTRY_"), "Other route prompt bodies leaked into routing data.");
        run.SetOpenCodeChat(run.CurrentStageExecutionId!.Value, "ses_prompt_contract", "http://localhost/session/ses_prompt_contract");
        var originalExecution = run.CurrentStageExecutionId;
        task.CompleteCurrentProcessStage(Result("chosen") with { Artifacts = [new("Main.md", "# Saved main result")] });
        Check(run.CurrentStageId == sourceId && run.CurrentStageExecutionId == originalExecution && run.PendingAfterTransition?.Id == "chosen" && run.Artifacts.Count == 1, "Main result advanced before After or lost work.");
        Reject(() => Reload(run, run.TaskLog.Select(entry => entry.Kind == ProcessRunLogEntryKind.StageAfterRequested
            ? entry with { Text = "{\"TransitionId\":\"absent\"}" } : entry).ToArray()));
        task.RestoreProcessRun(Reload(run)); run = task.CurrentProcessRun!;
        var after = StagePromptInstructions.WorkText(run);
        Check(after.IndexOf("EXIT_CHOSEN", StringComparison.Ordinal) < after.IndexOf("COMMON_AFTER", StringComparison.Ordinal) &&
            !after.Contains("MAIN_WORK") && !after.Contains("COMMON_BEFORE") && !after.Contains("EXIT_OTHER"), "After phase order/isolation failed.");
        Reject(() => task.CompleteCurrentProcessStage(Result("other")));
        task.CompleteCurrentProcessStage(Result(null) with { UserPrompt = "Missing permission for the remaining after-action?" });
        Check(run.PendingAfterTransition?.Id == "chosen" && run.Status == ProcessRunStatus.WaitingForUser, "After question lost phase.");
        task.SubmitProcessUserResponse("Only the remaining configured action is allowed");
        run.BlockCurrentStage("Interrupted after-action"); run.RetryBlockedStage();
        Check(run.CurrentStageExecutionId == originalExecution && run.PendingAfterTransition?.Id == "chosen", "After retry restarted main execution.");
        run.RequestStop(); run.RecordStopResult(null); run.ResumeStopped();
        Check(run.CurrentStageExecutionId == originalExecution && run.PendingAfterTransition?.Id == "chosen", "After Stop/Resume lost phase.");
        task.CompleteCurrentProcessStage(Result("chosen"));
        Check(run.AfterInstructionsCompleted && run.CurrentStageId == sourceId, "After completion was not saved before host exit.");
        task.RestoreProcessRun(Reload(run)); run = task.CurrentProcessRun!;
        Reject(() => task.CompleteCurrentProcessStage(Result("chosen")));
        run.RequestStop(); run.RecordStopResult(null); run.ResumeStopped();
        Check(run.AfterInstructionsCompleted && run.CurrentStageExecutionId == originalExecution, "Stop/Resume lost saved After completion.");
        run.FinalizeAfterInstructions();
        Check(run.CurrentStageId == targetId && run.PendingAfterTransition is null && run.CurrentArrivalInstructions == "ENTRY_CHOSEN" &&
            run.CurrentStageArrival?.SourceExecutionId == originalExecution && run.TaskLog.Count(entry => entry.Kind == ProcessRunLogEntryKind.StageAfterCompleted) == 1, "Chosen transition/arrival receipt failed.");
        var targetWork = StagePromptInstructions.WorkText(run);
        Reject(() => Reload(run, run.TaskLog.Select(entry => entry.Kind == ProcessRunLogEntryKind.StageArrived
            ? entry with { Text = JsonSerializer.Serialize(new StageRouteArrival(run.CurrentStageExecutionId!.Value, "chosen")) } : entry).ToArray()));
        Check(targetWork.IndexOf("TARGET_BEFORE", StringComparison.Ordinal) < targetWork.IndexOf("ENTRY_CHOSEN", StringComparison.Ordinal) &&
            targetWork.IndexOf("ENTRY_CHOSEN", StringComparison.Ordinal) < targetWork.IndexOf("TARGET_MAIN", StringComparison.Ordinal) && !targetWork.Contains("ENTRY_OTHER"), "Actual incoming instruction/order was lost.");
        run.BlockCurrentStage("Target main retry"); run.RetryBlockedStage();
        Check(run.CurrentArrivalInstructions == "ENTRY_CHOSEN", "Explicit main retry dropped its actual incoming route.");
        task.CompleteCurrentProcessStage(Result("finish"));
        Check(run.Status == ProcessRunStatus.Running && run.PendingAfterTransition?.Id == "finish", "Common After was skipped at terminal exit.");
        task.CompleteCurrentProcessStage(Result("finish")); run.FinalizeAfterInstructions(); Check(run.Status == ProcessRunStatus.Completed, "After terminal did not complete.");

        var manualDefinition = Create(true); var manualTask = project.CreateTask("Manual After", []); manualTask.StartProcess(manualDefinition); var manual = manualTask.CurrentProcessRun!;
        manualTask.CompleteCurrentProcessStage(Result(null)); var manualExecution = manual.CurrentStageExecutionId;
        Check(manual.IsWaitingForRoute && manual.CurrentUserPrompt!.Contains("инструкции после работы"), "Manual wait falsely promises no after-agent work.");
        manual.AuthorizeManualRoute(manualExecution!.Value, manual.PendingInteractionId!.Value, 42, "chosen", null, new Dictionary<string, string>(), []);
        manual.ApplyManualRoute(42, "chosen"); manual.ApplyManualRoute(42, "chosen");
        Check(manual.PendingAfterTransition?.Id == "chosen" && manual.CurrentStageExecutionId == manualExecution && manual.Status == ProcessRunStatus.Running, "Manual choice skipped/repeated After.");
        manualTask.CompleteCurrentProcessStage(Result("chosen")); manual.FinalizeAfterInstructions(); Check(manual.CurrentArrivalInstructions == "ENTRY_CHOSEN", "Manual After could not advance pinned route.");

        var hybrid = CreateBeforeOnly(); var hybridDefinition = ProcessDefinition.From(hybrid);
        hybrid.ApplyDefinition(hybridDefinition with { Blocks = [hybridDefinition.Blocks[0] with { Stages = hybridDefinition.Blocks[0].Stages.Select((stage, i) =>
            i == 1 ? stage with { Workflow = null, BeforeInstructions = null } : stage).ToArray() }] });
        var hybridTask = project.CreateTask("Incoming prompt on unchanged legacy destination", []); hybridTask.StartProcess(hybrid);
        hybridTask.CompleteCurrentProcessStage(Result("chosen")); var hybridRun = hybridTask.CurrentProcessRun!;
        Check(hybridRun.PendingAfterTransition is null && hybridRun.CurrentStageSnapshot!.Workflow is null &&
            StagePromptInstructions.WorkText(hybridRun).Contains("ENTRY_CHOSEN"), "Before-only route added After work or required migrating its destination.");
        hybridTask.CompleteCurrentProcessStage(new(null, null, null, "Legacy target completed with its actual incoming instruction", null));
        Check(hybridRun.Status == ProcessRunStatus.Completed, "Hybrid incoming prompt changed legacy completion semantics.");

        var isolatedActions = Create(); var isolatedDefinition = ProcessDefinition.From(isolatedActions);
        var sourceStage = isolatedDefinition.Blocks[0].Stages[0];
        var mixedApproval = Workflow(sourceStage.Workflow!.Transitions.Select(route => route with { RequiresApproval = route.Id == "other" }).ToArray(),
            [new("approve-other", "Approve only the other route", true) { ApprovalTransitionId = "other" }]);
        isolatedActions.ApplyDefinition(isolatedDefinition with { Blocks = [isolatedDefinition.Blocks[0] with { Stages = isolatedDefinition.Blocks[0].Stages.Select((stage, i) =>
            i == 0 ? stage with { Workflow = mixedApproval } : stage).ToArray() }] });
        var isolatedTask = project.CreateTask("After actions belong only to selected route", []); isolatedTask.StartProcess(isolatedActions);
        isolatedTask.CompleteCurrentProcessStage(Result("chosen")); var isolated = isolatedTask.CurrentProcessRun!;
        Check(isolated.CurrentInboxForm!.Actions.Count == 0 && !isolated.CurrentInboxForm.RequiresApproval, "An unrelated route's approval leaked into the After interaction.");
        isolatedTask.CompleteCurrentProcessStage(Result(null) with { UserPrompt = "Actual missing information, not approval of another route" });
        Reject(() => isolated.SubmitStageAction(isolated.CurrentStageExecutionId!.Value, isolated.PendingInteractionId!.Value, "approve-other", new Dictionary<string, string>(), []));

        var approvedDefinition = Definition.Create("After approval", "Actual main work"); approvedDefinition.SetOpenCodeProfile("fixture/model", "No new permissions", null);
        var approvedId = approvedDefinition.Blocks[0].Stages[0].Id;
        approvedDefinition.Blocks[0].ConfigureStageBehavior(approvedId, null, Workflow([Route("finish", approval: true)],
            [new("approve", "Approve current edition", true) { ApprovalTransitionId = "finish" }]));
        var approvedSource = ProcessDefinition.From(approvedDefinition);
        approvedDefinition.ApplyDefinition(approvedSource with { Blocks = [approvedSource.Blocks[0] with { Stages = [approvedSource.Blocks[0].Stages[0] with { AfterInstructions = "Finish configured after work" }] }] });
        var approvedTask = project.CreateTask("Reapprove after new edition", []); approvedTask.StartProcess(approvedDefinition); var approved = approvedTask.CurrentProcessRun!;
        void Ask(ProcessArtifactResult[] outputs) => approvedTask.CompleteCurrentProcessStage(Result(null) with { UserPrompt = "Review actual edition and select the configured action", Artifacts = outputs });
        void Approve() => approved.SubmitStageAction(approved.CurrentStageExecutionId!.Value, approved.PendingInteractionId!.Value, "approve", new Dictionary<string, string>(), approved.LatestMarkdownArtifactIds());
        Ask([new("Result.md", "# Main edition")]); Approve(); approvedTask.CompleteCurrentProcessStage(Result("finish"));
        Check(approved.PendingAfterTransition is not null && approved.LastUserAction?.IsApproval == true, "Existing exact approval was discarded before After.");
        var oldEdition = approved.LatestMarkdownArtifactIds().Single();
        Ask([new("Result.md", "# After edition", oldEdition)]);
        Reject(() => approvedTask.CompleteCurrentProcessStage(Result("finish")));
        Reject(() => approved.SubmitStageAction(approved.CurrentStageExecutionId!.Value, approved.PendingInteractionId!.Value, "approve", new Dictionary<string, string>(), [oldEdition]));
        Approve();
        var boundary = RuleReviewProcessBoundary.BindExplicit(approved.Snapshot, approvedId, []);
        approved.SetRuleReviewConstraint(boundary, new([new("Pending", null, "Fresh review required")], false));
        Reject(() => approvedTask.CompleteCurrentProcessStage(Result("finish")));
        approved.SetRuleReviewConstraint(boundary, new([], false)); approvedTask.CompleteCurrentProcessStage(Result("finish"));
        approved.PublishWorkArtifact(approved.CurrentStageExecutionId!.Value, new("Result.md", "# Edition changed after durable completion", approved.LatestMarkdownArtifactIds().Single()));
        Check(!approved.FinalizeAfterInstructions() && approved.AfterInstructionsCompleted && approved.Status == ProcessRunStatus.WaitingForUser,
            "A late document change bypassed fresh approval or replayed completed After work.");
        Approve();
        approved.SetRuleReviewConstraint(boundary, new([new("Pending", null, "Review changed after agent completion")], false));
        Reject(() => approved.FinalizeAfterInstructions());
        approved.SetRuleReviewConstraint(boundary, new([], false)); approved.FinalizeAfterInstructions();
        Check(approved.Status == ProcessRunStatus.Completed, "Fresh approval/review did not release After.");
        var approvalWorkflow = approvedDefinition.Blocks[0].Stages[0].Workflow!;
        approvedDefinition.Blocks[0].ConfigureStageBehavior(approvedId, null, Workflow(approvalWorkflow.Transitions.ToArray(), approvalWorkflow.Actions.ToArray(), StageRouteSelection.Manual));
        var manualApprovalTask = project.CreateTask("Trusted manual approval survives After", []); manualApprovalTask.StartProcess(approvedDefinition);
        manualApprovalTask.CompleteCurrentProcessStage(Result(null)); var manualApproval = manualApprovalTask.CurrentProcessRun!;
        manualApproval.AuthorizeManualRoute(manualApproval.CurrentStageExecutionId!.Value, manualApproval.PendingInteractionId!.Value, 43, "finish", "approve", new Dictionary<string, string>(), []);
        manualApproval.ApplyManualRoute(43, "finish");
        Check(manualApproval.PendingAfterTransition?.Id == "finish" && manualApproval.LastUserAction?.IsApproval == true &&
            manualApproval.CurrentInboxForm!.Actions.Single().Id == "approve", "Trusted addressed manual approval was lost or transferred to another After route.");
        manualApprovalTask.CompleteCurrentProcessStage(Result("finish")); manualApproval.FinalizeAfterInstructions();
        Check(manualApproval.Status == ProcessRunStatus.Completed, "Approved manual After failed to finish.");
        File.WriteAllText(Path.Combine(output, "prompt-source.md"), source);
        Console.WriteLine("PASS prompt domain: source/hash/budget, before/main/selected-after/common-after/actual-entry order; durable phase and branch pinning; questions/retry/Stop/Resume; manual choice; fresh document approval and terminal review.");
    }
}
