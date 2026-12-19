# Wish15 — investigation of intermittent contribution timeout

Status: **fixed in service-management-launch2.0.2, installed and operationally checked**.
Session: ses_d77f6ce82ffer6arpc5kq30iCN. Worktree: boy-scout-wish-000015.

## Evidence

Visible maximized Google Chrome, viewport:null, real installed packages. The runner
blocks all API writes. No real removals, SM Start/Stop/build or AInbox decisions.

| Scenario | Duration | Slots in first tab | Requests | Longest catalog read |
| --- | --- | --- | --- | --- |
| TodoGraph, first10rows | 70s |31|391|41ms |
| ServiceManagement, first10rows |70s|31|967|2534ms |
| ServiceManagement, all rows |130s|85|2977|9042ms |
| ServiceManagement, two all-row tabs |130s after opening|85|4609|15001ms |
| Same two tabs, browser-only high catalog priority |130s|85|4447|15021ms |

The final priority experiment recorded **78 aborted catalog requests at15s**,
including foreground-tab requests. Their timing has requestStart/responseStart=-1:
the request never reached HTTP dispatch. Successful delayed catalog reads spent
9035ms before dispatch and only3.6ms to first response byte. No server error or
slow catalog handler explains those delays. The10s UI samples did not capture a
lasting contribution alert; do not claim a visual reproduction from that alone.

Connection-occupancy reconstruction from requestStart/responseEnd finds all6
same-origin HTTP/1 connections occupied, primarily by full
`/api/projects/{projectId}/worktree/application?directory=...` reads. At one sampled
window all6 are these status requests; in another4 are status and2are independent
Inbox/workshop reads. More visible rows/tabs increase the waiting waves. This is
distinct from retained .NET plugin generations/collection maintenance.

## Ownership and minimum next change

Read-only inspection of the served `service-management-launch` UI shows its
ApplicationLaunchSummary.load calling the full worktree application endpoint for
every visible row with a15s deadline. There is a per-widget reading guard, but no
shared budget across row widgets. The host full read runs
WorktreeApplicationLaunch.ReadAsync -> Address -> GitWorktreeIdentityReader.ReadAsync
(multiple native Git identity checks), before returning the control model.

The platform already has a lightweight `/worktree/application/indicators` read
and an existing bounded indicator reader in optional ApplicationLaunch UI. These
are references, not proof that the project-owned command-mode consumer can be
switched without examining its history/Unknown/control semantics.

Changing only fetch priority **did not solve** starvation and was not applied to
production. Rewording errors or extending15s would not fix this cause either.
SDK has duplicated per-slot catalog polling, but reducing it alone has not been
shown to prevent starvation by another owner's heavy requests.

Approved fix scope: owner-local scheduling/presentation reads in the existing
ServiceManagement launch plugin, preserving native observations and legacy history,
with full control details on explicit panel opening and bounded background reads.
No mutation admission or Git identity checks for commands may be weakened.
User explicitly approved the separate owner worktree and supported local update,
without SM app Start/Stop/build, Recover/restart or push. Owner source is a separate
local Git repository nested under ServiceManagement; the corporate SM repository
was not changed. Exact2.0.1 source base ed8809b was preserved, including wish20.

## Installed fix and verification

-2active/96queued, in-flight coalescing without completed-response caching; cancellation
  does not release the active slot before transport completion. Full details are
  requested on panel opening/explicit read, never automatically for closed panels.
-Presentation-only indicators keep managed process/action Unknown and never enter
  command state. Native observations, original UUIDs, history and preflight remain.
-Existing UI-001 alert gives a local retry after an indicator error. No new UI
  library, global API or production host/SDK change. No component extraction is
  justified: existing renderers/components are reused; the queue serves concrete
  reads of this owner, not a speculative platform abstraction.
-Immutable package preserves backend/inventory byte-for-byte; only ui/main.js and
  plugin.json change. Original2.0.1 tree hash:
  65a9605abdbb0688ded5c3923dbc09f5ea3759f090fcd57ddbb780de11a2c051.
-Scoped operation3e0f492e-91fd-4b3d-ba0c-2a0852436775: Succeeded/Completed/Running2.0.2.
  No host/SM restart, Recover or mutation performed.
-5owner queue/indicator tests PASS. Installed Chrome6groups PASS: served SHA256,
  max2/zero full background reads, delay/error/last-good DOM/input/scroll/time,
  Unknown, full details on opening, navigation/late-response cancellation.
-Comparable two-tab/all-row run (85slots in first tab,130s after opening): longest
  catalog read **107ms**,0failed requests,0page errors,0contribution errors;
  **0full management reads**. Baseline reached15s/78catalog aborts.
  Ready observations continue, no mutation replay. `blockedWrites=[]` throughout.

Real PNGs for list/failure/open panel were reviewed: existing layout and actions
remain, text is readable, popover fits the actual maximized window. Native-intent
regression PASS: stale/unreachable/managed refusal, exact Stop UUID, lost-response
GET-only reconciliation, independent build UUID and legacy intents (test doubles,
not real commands). Final live-only Chrome also PASS. A later runner correction
exercises the actual scrollable container rather than a non-scrolling window;
its definitive result is saved in installed-checks-r2, not inferred from windowY=0.
That final run passed all6groups with actual scrollTop>0 and a fresh re-entry PNG.
Real SM commands,
multi-hour soak, more than2tabs, other browser/window sizes and screen reader are
not checked. No independent redesign/concept was part of this narrowly scoped fix.

## Reproduction

Saved runner: `tests/PluginDiscoverySmoke/contribution-latency-installed.mjs`.
Test-only runtime: playwright1.66.1, Apache-2.0, Node>=20 (actual Node24), restored
with ignore-scripts and no changes to project dependencies or lockfiles.

```powershell
& 'D:/Projects/boy-scout/scripts/invoke-verify.ps1' -SessionId '<own-session>' -Command 'Set-Location D:/Projects/boy-scout-wish-000015; npm.cmd install --prefix artifacts/wish15/browser-runtime --no-save --package-lock=false --ignore-scripts playwright@1.66.1; if ($LASTEXITCODE -eq 0) { node tests/PluginDiscoverySmoke/contribution-latency-installed.mjs artifacts/wish15/repeat-new ServiceManagement --all-rows --two-tabs }'
```

Evidence JSON/PNG: `artifacts/wish15/discovery-r3`, `discovery-sm-r1`,
`discovery-sm-all-r4`, `discovery-sm-two-tabs-r1`, `discovery-sm-priority-r1`.
`--catalog-priority` is a browser-only experiment, not the fixed application.
Installed owner was2.3.22 for the final runs. Prior unavailable2.3.21 and interrupted
OpenCode runs are not counted as successful checks. No Recover/restart performed.

Installed behavioral runner: `tests/PluginDiscoverySmoke/launch-reads-installed.mjs`;
UI-only preparation: `tests/PluginDiscoverySmoke/prepare-sm-ui-release.ps1`.
Both run through invoke-verify with a stable SessionId. Before visible Chrome, use
`tests/WorktreeCatalogSmoke/read-session-lock-state.ps1`; Locked/Unknown blocks only
the interactive check, not independent code/docs work. Native Chrome is maximized,
viewport:null. Pass the exact immutable package as the behavioral runner's second
argument after its output directory; `--live-only` captures the final real screen.

## Preserved release and source ownership

Verified clean2.0.2 original, preparation, final checks/PNG and before/after JSON:
`%LOCALAPPDATA%/Temp/opencode/wish15-verified-ses_d77f6ce82ffer6arpc5kq30iCN`.
Package subdirectory: `service-management-launch`; final PNG:
`checks/installed-final.png`. Served/package UI SHA256:
F3E8C829D1304558D0D71A9C2730E09095C6FCA03945E2A92E73DA9EC4C242F4.
No source/binary/data from the installed directory was used to guess an original.

Owner repository: `C:/projects/service-management/.todograph/plugins/service-management-launch`.
Preserved branch: `wishes/wish-000015-read-latency`, no upstream or remote. The
corporate ServiceManagement repository/worktrees and its untracked docs are untouched.
TodoGraph records only investigation, preparation and replayable verification.
Owner commit: **e5a50efe4ecc083c14dbc3baa1c45173cdf7fe24** (`service-management-launch2.0.2`).
Saved locally, not published. Existing browser tabs must be refreshed manually to
load2.0.2; no draft-resetting automatic reload was performed.
