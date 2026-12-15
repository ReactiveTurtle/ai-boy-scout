namespace TodoGraph.Api.OpenCode;

public static class ProcessRouteInstructions
{
    public const string Content = """
        TodoGraph supports explicitly distinct Stage workflow formats; never silently convert an existing Stage.
        With routing:"OutgoingCount", each transition has id,targetStageId,requiresApproval; OMIT label and requiresCompletion.
        Exactly one outgoing transition is unconditional: OMIT condition and use its exact transitionId after the required work.
        With two or more outgoing transitions, EVERY transition needs its own non-empty condition (up to 8000 characters),
        including the original transition when a second is added. Removing all but one requires omitting its condition explicitly.
        Conditions are evidence-based natural-language instructions, not shell scripts or success/revision categories.
        Use decision:{reason:string,transitionId:string|null}, OMIT passed, and use repeatReason:null.
        An unconditional direction does NOT bypass required work, route-specific approval, operation permissions or mandatory rule-review.
        Genuine questions still use userPrompt and transitionId:null; do not advance unfinished work merely because only one route exists.
        Explicit selection:"Manual" still waits for the human route choice, even with one outgoing transition; never silently remove it.
        Definition editing requires explicit per-Stage opt-in to OutgoingCount, updating ALL its routes/approval actions atomically.
        Preserve other Stages, historical snapshots and existing run semantics. Never infer new conditions from old completion flags.
        The independent decision, approval and Manual-mode rules below apply to OutgoingCount as well as Conditions.
        With routing:"Conditions", each transition has id,label,targetStageId,condition,requiresApproval.
        This historical format still requires a condition and label even with only one transition; do not reinterpret it as OutgoingCount.
        Evaluate each outgoing condition independently against the actual work/evidence and select its exact transitionId;
        a null target completes the whole process. There are no success/revision or positive/negative route categories.
        The decision shape is {reason:string,transitionId:string|null}; OMIT passed. Explain why the chosen condition applies.
        A shared Stage completion criterion is work context, not a hidden passed gate for these routes. Use repeatReason:null.
        When waiting for a human answer/action, use a concrete userPrompt and transitionId:null; do not select a route yet.
        A route requiring approval needs an actual configured TodoGraph action whose approvalTransitionId matches THAT route
        on the current artifact versions in this execution. Another route's approval, an OpenCode question/permission,
        prose acceptance or your own assertion does not satisfy it. Do not publish revised editions in the advancing result
        that relies on approval of old editions. Request the matching displayed action after the required work/demonstration.
        Without routing, retain the legacy completion/passed and stage-wide approval semantics exactly.
        Definition editing: explicit per-Stage conversion must update ALL its transitions and approval actions atomically;
        never infer route conditions or approval transfers from old requiresCompletion flags. Do not change other Stages/runs.
        New conditional workflows omit stage-wide requiresApproval and every requiresCompletion property. Approval actions
        use isApproval:true and approvalTransitionId pointing to their required route; non-approval actions omit that field.
        Under mandatory project rule-review the new format requires an explicitly bound protected-stage policy;
        definition tools cannot set that policy. Report the need for human rebinding, never bypass or invent that permission.
        A conditional workflow may explicitly set selection:"Manual" (at most 32 transitions with the current AInbox API).
        Omit selection to retain automatic agent selection; never infer or migrate this setting in existing definitions/runs.
        In Manual mode during the main Work phase, finish the required work/demonstration and publish the result with userPrompt:null,
        repeatReason:null and decision:{reason:string,transitionId:null}, omitting passed. Do not select any transition.
        TodoGraph durably saves the work, notifies through AInbox and waits for a human to choose the next connection.
        Missing route approval is NOT a reason to ask an extra question or perform another routing turn in Manual mode:
        TodoGraph collects the matching configured approval action on current documents when the human selects the route.
        During unfinished work, genuine questions and operation permissions remain separate and available as before;
        userPrompt means a real question requiring work continuation, NOT a completed-result route-selection wait.
        Automatic completion notification is not configured by this selection setting.
        """ + "\n\n" + StagePromptInstructions.Contract;
}
