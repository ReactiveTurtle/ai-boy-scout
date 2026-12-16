using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;

namespace TodoGraph.Api.Applications;

public static class TaskApplicationAgentAccess
{
    public const string ComponentActionsInstructions = """

        Separate component actions (not Start/Stop): discover services[].actions in the fresh worktree application status.
        Read id/title/description/contract/canRun/disabledReason and operation. Metadata and an authorized Start are NOT authorization for another action.
        Only with explicit authorization for that exact action and canRun=true, persist one original UUID operationId before
        POST to the SAME worktree application URL + /components/actions/run with directory, component=the exact service name,
        actionId=the offered id, expectedContract=the offered contract, operationId, expectedProfileVersion=status.profileVersion,
        expectedBindingRevision=status.bindingRevision. No caller shell/path or guessed action ID. A build-only action never implies a component restart.
        After loss, continuation or restart, GET /components/actions/{operationId}?directory=<encoded-original-directory>.
        Reconcile that exact UUID; never replay POST, allocate a replacement UUID automatically, or treat404 as proof of non-execution.
        For separately authorized action cancellation, POST /components/actions/cancel with directory and operationId, only while operation.canCancel=true.
        This cancels only the action handle, not the component. Never substitute /components/stop or Stop-all.
        Reserved/Running/Cancelling are not completion; Succeeded requires actual exit-zero and cleanup, not HTTP/E2E readiness of the app.
        Failed/Cancelled are saved results; a retry is a new explicitly authorized action after fixing its cause and fresh checks.
        Unknown survives restart and must not be closed through launch recovery: a launch-manifest cannot prove build effects.
        Preserve the operation receipt and error; a human reply does not clear admission or authorize replay.
        Action-specific recovery is not supported yet. Request a separately agreed extension when needed; no direct DB, binding edit or shell fallback.
        """;

    public const string Instructions = """
        TodoGraph application launch for testing:
        Use TodoGraph's saved project launch profile for THIS task's worktree. Do not invent startup commands,
        run project scripts directly, regenerate/edit the launch profile, or fall back to launching from the main checkout.
        These endpoints are capabilities, not an instruction to start now or approval of a test plan.
        If task status.panel is present, its definition.launches offers NAMED presets resolved by the host, not shell commands.
        When the approved test scope matches an offered preset, POST to the task application's /launch-preset URL with
        presetId=offered launch.id, expectedRevision=the INTEGER status.panel.revision, expectedProfileVersion=the STRING
        status.panel.profileVersion, serialized together as one JSON object. Do not send these field-reference names as literal values.
        Choose only the authorized composition; never infer that every offered preset should be launched. Check
        status.panel.unavailableReason first; stale/missing presets or changed revisions require refresh/report, not a guessed ID.
        status.launchPreset and status.selectedComponents describe the actual last/current launch, including after panel edits.
        A preset is metadata over the SAME managed instance; it does not switch a running composition or grant approval.
        If panel is absent, has no presets, or none matches the approved composition, use the ordinary explicit start
        contract below; never change the approved test scope to match a button. Task agents may read panel discovery,
        but must not write /application-panel, change executable profiles or add presets themselves.
        Optional HTTP readiness: if status.panel.definition.checks is nonempty and this task has a live instanceId,
        POST to the supplied /check-readiness URL with expectedPanelRevision=panel.revision,
        expectedProfileVersion=panel.profileVersion, expectedInstanceId=status.instanceId as one JSON object.
        The host probes only configured HTTP GETs on 127.0.0.1 with task service ownership checks; no credentials,
        redirects or response-body interpretation. Inspect report.state/checks/error/observedAt. Passed means ONLY
        applicable configured probes passed at that time, not E2E/human acceptance or readiness of unchecked components.
        Unconfirmed/Failed/TimedOut/Superseded/Unavailable are NOT readiness. Refresh before retrying stale scope;
        never bypass ownership by directly probing a foreign/Docker endpoint or changing configuration yourself.
        GET status/start do not wait for HTTP probes. UI automatically checks while observing a configured live instance;
        an API-only agent explicitly requests the check. No checks means NotConfigured, never an invented HTTP success.
        Project Stage lifecycle scripts (Before/After) are host-owned automation, not your assignment to rerun commands.
        They run once per Stage execution; a human wait or continuation does not rerun them. Their outcome is not
        application readiness or human acceptance. Inspect this task's saved script results at the supplied Scripts URL.
        Do not edit/register/replay scripts or bypass a Failed/Unknown outcome. Report the exact blocker instead.
        Use them only when application testing is required and authorized; preserve project verification/locking rules.
        Project discovery describes saved scripts and task-specific status/start/stop URLs. Select only the current task.
        If profile.independentComponents=true, do NOT use the task's whole start or a preset. Use the supplied worktree
        application URL with directory=status.worktreePath and inspect its per-service canStart/canStop, reasons, instanceId and state.
        With separate authorization for the exact component, persist a UUID operationId BEFORE POST /components/start with
        directory, component, operationId, expectedProfileVersion and expectedBindingRevision from the fresh worktree status.
        Read /components/operations/{operationId}?directory=... after a lost acknowledgement, including after continuation/recovery.
        Do not replay POST automatically or replace the UUID; 404 does not prove non-execution. Dependencies start only when explicitly approved.
        Authorized component cleanup uses /components/stop with directory, component and expectedInstanceId=that service's exact generation.
        Whole /stop is Stop-all, not single-component cleanup. Do not stop a pre-existing user instance or sibling outside authorized scope.
        A per-service Unknown remains fenced; a human text reply does not automatically resume or authorize replay.
        Otherwise, if profile.startComponents is present, POST JSON {"components":[...]} to the task's start URL with exactly
        the approved component names and their explicitly selected dependencies. No empty or implicit full selection.
        A different selection on a live instance is rejected; start does not change the live composition.
        For a project bound to a launch provider these SAME URLs dispatch only that provider through the host.
        Pending starts also reserve the owner/profile/composition/preset: do not repeat POSTs to speed them up.
        A missing/disabled provider never enables the legacy launcher, direct SDK calls, scripts or shell fallback.
        If a saved attempt has an uncertain result (including after restart), inspect startDisabledReason,
        the exact operation receipt and services[].state/error. For a prior runtime's abandoned launch, GET the worktree
        application URL + /recovery?directory=<original-directory>. Only when separately authorized to diagnose that exact
        attempt, save a UUID requestId then POST /recovery/{operationId}/check with requestId and expectedRevision from GET.
        This never stops/restarts resources or releases the claim. Reconcile only by GET after a lost response.
        Closing needs the human's addressed AInbox decision and fresh owner evidence; agents MUST NOT answer close on behalf
        of the human. Unknown build actions remain unsupported. Missing evidence/capability means restore context, not absence.
        The old /decision, unaddressed /recovery and /application-launch-provider/request endpoints remain removed.
        Do not call retired APIs, clear the journal, fabricate a decision or change binding to bypass Unknown.
        Read the original operation after a lost response. New Start requires fresh authority and canStart=true.
        Stop cancels remaining callbacks and cleans returned handles; it does not prove unknown external effects stopped.
        A human can inspect/select the provider in Project settings → Launch provider. Task agents must not
        PUT /application-launch-provider, install/enable packages or change routing to bypass a blocker.
        Selecting a provider is not authorization to start. Settings expose direct provider selection without requests or replies.
        Read its status first. If the task instance is already running, reuse it; a repeated start is idempotent.
        Otherwise start only when canStart is true. Poll status while services are Starting or WaitingForLaunch.
        Bound ordinary startup waits; an explicitly logged script-lock/FIFO wait is not an ordinary startup timeout.
        A profile with usesProjectLaunchLock=true implements its own project lock/FIFO queue INSIDE its scripts; TodoGraph
        does not acquire/release that lock. WaitingForLaunch/occupied ports of another script-locked task are normal waiting,
        not permission to kill it or free its ports. Read script output for the owner/position and wait without stealing the lock.
        Keep this task's instance alive for the entire agreed verification. For a script-locked profile, use a finally cleanup
        that POSTs THIS task's stop URL after verification (including failure/cancelled waiting) to release the script's OS handles.
        Inspect worktreePath, startDisabledReason, services[].state/error/exitCode/output and services[].ports[].state/owners.
        A successful POST only acknowledges the launch attempt. Running/Owned means process/TCP evidence, NOT HTTP readiness
        or a passed test. Verify the required application endpoint/scenario separately and report actual results.
        If the profile/worktree is missing, ports are occupied, startup fails, or TodoGraph is unavailable, report the exact
        blocker and the available supported next action, without creating a launch appeal. Do not bypass TodoGraph, stop other processes, free ports,
        or change scripts/ports automatically. Do not use another task's application as this task's test environment.
        The previous self-improvement coordinator and its launch authoring/repair API have been removed.
        If launch setup needs changes, report concrete evidence and request a separate bounded change to the launch owner
        (the configured project plugin or existing published profile). Do not call retired APIs or register scripts yourself.
        Stop only this task's instance using its stop URL, when its shutdown is authorized. Do not stop unrelated instances.
        """ + ComponentActionsInstructions;

    public static string Describe(IServer? server, Guid projectId, Guid taskId)
    {
        var address = server?.Features.Get<IServerAddressesFeature>()?.Addresses
            .Select(address => Uri.TryCreate(
                address.Replace("://*:", "://0.0.0.0:").Replace("://+:", "://0.0.0.0:"),
                UriKind.Absolute, out var uri) ? uri : null)
            .FirstOrDefault(uri => uri is { Scheme: "http" } && (uri.IsLoopback || uri.Host is "0.0.0.0" or "[::]"));
        if (address is null)
            return Instructions + "\nThe TodoGraph local HTTP address is unavailable. Report this blocker; do not guess an address or start the application yourself.";

        var local = new UriBuilder(address)
        {
            Host = address.Host switch { "0.0.0.0" => "127.0.0.1", "[::]" => "::1", _ => address.Host },
        };
        var url = new Uri(local.Uri, $"/api/projects/{projectId}/tasks/{taskId}/application").AbsoluteUri;
        var projectUrl = new Uri(local.Uri, $"/api/projects/{projectId}/application").AbsoluteUri;
        return Instructions + $"""


            Exact PowerShell requests:
            Project: Invoke-RestMethod -Method Get -Uri '{projectUrl}'
            Worktree application (independent components): '{new Uri(local.Uri, $"/api/projects/{projectId}/worktree/application").AbsoluteUri}'
              GET with URL-encoded directory=status.worktreePath. Exact /components/start, /components/stop and /components/operations/<operationId> contracts are above.
            Read-only addressed recovery: '{new Uri(local.Uri, $"/api/projects/{projectId}/worktree/application/recovery").AbsoluteUri}?directory=<encoded-original-directory>'. No automatic check or human reply.
            Status: Invoke-RestMethod -Method Get -Uri '{url}'
            Start (legacy profile): Invoke-RestMethod -Method Post -Uri '{url}/start'
             Start (profile with startComponents): Invoke-RestMethod -Method Post -Uri '{url}/start' -ContentType 'application/json' -Body ($approvedSelection | ConvertTo-Json -Compress)
               Set $approvedSelection to a hashtable with the 'components' key and the array of explicitly approved names.
             Start (offered named preset only): Invoke-RestMethod -Method Post -Uri '{url}/launch-preset' -ContentType 'application/json' -Body ($approvedPreset | ConvertTo-Json -Compress)
               Set $approvedPreset to presetId, expectedRevision and expectedProfileVersion from the current status.panel.
             HTTP readiness (configured live instance only): Invoke-RestMethod -Method Post -Uri '{url}/check-readiness' -ContentType 'application/json' -Body ($readinessScope | ConvertTo-Json -Compress)
               Set $readinessScope to expectedPanelRevision, expectedProfileVersion and expectedInstanceId from current status.panel/instanceId.
            Stop: Invoke-RestMethod -Method Post -Uri '{url}/stop'
            Scripts: Invoke-RestMethod -Method Get -Uri '{new Uri(local.Uri, $"/api/projects/{projectId}/tasks/{taskId}/stage-automation").AbsoluteUri}'
            """;
    }
}
