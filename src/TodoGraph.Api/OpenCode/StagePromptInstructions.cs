using TodoGraph.Domain.Processes;

namespace TodoGraph.Api.OpenCode;

public static class StagePromptInstructions
{
    public const string Contract = """
        Stage prompt phases are agent instructions, NOT shell scripts. For explicitly configured OutgoingCount stages,
        optional beforeInstructions/afterInstructions belong to that Stage, not to the entire process.
        Source Markdown may contain optional <!-- todograph:before --> before instructions, and <!-- todograph:after -->
        after instructions, each before criteria. Omit an unconfigured section; preserve existing sections when editing other fields.
        Transitions may have afterSourceInstructions (after work in the SOURCE Stage, only when THIS route was selected)
        and beforeTargetInstructions (before work in the TARGET Stage, only when actually reached through THIS route).
        beforeTargetInstructions requires a target Stage, never a null completion target. Each optional prompt is 1–8000 characters.
        Order: common Stage before -> actual incoming route beforeTargetInstructions -> main Stage work -> select outgoing route
        -> selected route afterSourceInstructions -> common Stage after -> actual transition. Respect existing permissions and gates.
        On Work phase, finish the required main work and report the route (or null in Manual mode); do NOT execute after-prompts yet.
        The host durably saves the work/choice and, only when after-prompts exist, requests a separate After phase in the SAME chat.
        After phase contains only the selected route's afterSourceInstructions followed by common Stage afterInstructions.
        Do not rerun main work or before-instructions, reselect a route, or execute another branch's instructions in After phase.
        Even in Manual mode, After completion returns the exact host-pinned transitionId; the route choice was already made by the human.
        Genuine missing data/permissions use userPrompt and transitionId:null, preserving the pending phase. Do not invent an approval.
        If After work changes documents on an approval-required route, publish those new editions while asking for the configured
        approval action; transitionId:null while waiting. Approval of older editions is not approval of new ones.
        Continuations and Stop/Resume execute only remaining current-phase work. Retry of a selected After phase stays in the same
        execution/chat and never restarts main. Explicit retry of failed MAIN work retains the existing new-execution semantics.
        Formatting-only recovery must not execute any prompt-phase work or tools. An unknown native send is not permission to repeat effects.
        Without configured after-prompts the existing direct transition has no extra agent turn. Manual route choice itself is not a
        routing LLM turn; only explicitly configured After work adds an agent turn. No automatic notification or shell hook is implied.
        """;

    public static ProcessStageWorkflow? RoutingWorkflow(ProcessStageSnapshot stage)
    {
        var workflow = stage.Workflow;
        if (workflow is null || workflow.Transitions.All(route => route.BeforeTargetInstructions is null && route.AfterSourceInstructions is null)) return workflow;
        return new(workflow.Transitions.Select(route => route with { BeforeTargetInstructions = null, AfterSourceInstructions = null }).ToArray(),
            workflow.Fields, workflow.Actions, workflow.RequiresApproval, workflow.Routing, workflow.Selection);
    }

    public static string WorkText(ProcessRun run)
    {
        var stage = run.CurrentStageSnapshot!;
        if (run.PendingAfterTransition is { } selected)
            return Contract + "\n\nHOST PHASE: After. Main work and route choice are already durably saved. " +
                "Execute only the remaining after-work instructions below, in this order. Do not repeat main work or before-instructions. " +
                $"The pinned outgoing transitionId is {selected.Id}; completion must return that exact ID, also in Manual mode.\n\n" +
                Section("1. Selected outgoing route: instructions after source work", selected.AfterSourceInstructions) +
                Section("2. Common Stage instructions after work", stage.AfterInstructions);
        var incoming = run.CurrentArrivalInstructions;
        if (stage.BeforeInstructions is null && incoming is null && stage.AfterInstructions is null &&
            stage.Workflow?.Transitions.All(route => route.AfterSourceInstructions is null) != false) return stage.Instructions;
        return Contract + "\n\nHOST PHASE: Work. On a new execution perform these blocks in order. " +
            "On continuation preserve already completed blocks and do only the remaining work.\n\n" +
            Section("1. Common Stage instructions before work", stage.BeforeInstructions) +
            Section("2. Actual incoming route: instructions before target work", incoming) +
            Section("3. Main Stage work", stage.Instructions);
    }

    private static string Section(string title, string? instructions) => instructions is null ? "" : $"## {title}\n{instructions}\n\n";
}
