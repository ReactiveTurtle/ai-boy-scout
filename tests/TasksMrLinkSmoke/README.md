# Jira → MR → worktree checks

Run from the worktree root with PowerShell 7.5+. All tests use the shared verify
lock. Choose a **new output directory** on every execution.

```powershell
$session = 'ses_d86104431ffeFMFmGyhDgqW95Z'
./scripts/invoke-verify.ps1 -SessionId $session -Command 'dotnet run --project tests/TasksMrLinkSmoke/TasksMrLinkSmoke.csproj -- artifacts/mr-link-source-NEW'
```

The production-source fixture compiles the owner package's C# sources, using a
fake HttpMessageHandler and public API owner. It proves exact source branch/fork
repository matching, multiple/deduplicated Jira remote links, Unknown/Unavailable,
403/malformed response handling, changed connection/link revision, owner disabled,
two-active/zero-queue admission, cancellation/retry, and unchanged Jira/link history.
It does **not** substitute for installed owner/host checks.

Build the selected package separately (does not install):

```powershell
./scripts/invoke-verify.ps1 -SessionId $session -Command '& ./scripts/publish-plugins.ps1 -PluginId tasks -Output artifacts/mr-link-package-NEW'
```

Browser fixtures load that prepared tasks bundle into a maximized visible Chrome
against the installed host shell/SDK. All fixture endpoints belong to a synthetic
project; POST receipts are mocked, **no real mutations are allowed**. They exercise
partial readiness with a held worktree, independent actions, per-item errors,
last-good/time on failure, stale-link guards, and original RequestId/double-click
binding. The fixture screenshot is not an installed-data screenshot.

```powershell
./scripts/invoke-verify.ps1 -SessionId $session -Command '$env:PLAYWRIGHT_MODULE="C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/workshop-images-browser-itr048-dc8cee/node_modules/playwright/index.mjs"; node tests/TasksMrLinkSmoke/browser.mjs artifacts/mr-link-package-NEW/tasks artifacts/mr-link-browser-NEW'
```

Installed read-only scenario, **without removing/changing the existing link**:

```powershell
./scripts/invoke-verify.ps1 -SessionId $session -Command '$env:PLAYWRIGHT_MODULE="C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/workshop-images-browser-itr048-dc8cee/node_modules/playwright/index.mjs"; node tests/TasksPluginSmoke/mr-link-installed.mjs artifacts/mr-link-installed-NEW'
```

This opens `/extensions/tasks`, selects TRAVELLINE-35160 under the applicable
assignment filter, clicks «Найти по MR», selects ServiceManagement, reads MR!1023
and verifies the exact worktree. Every non-GET is blocked. `--before` captures the
old UI without expecting the new action. Screenshots use the actual maximized
OS window with `viewport:null`; no numeric viewport or resizing.

Verified release evidence (16Dec2026):
- source fixtures: `artifacts/wish6-mr-source-tests-final/checks.json` — 19 PASS;
- browser fixtures: `artifacts/wish6-mr-ui-fixtures-04/checks.json` — 6 PASS;
- actual isolated legacy-link/create/restart regression:
  `artifacts/wish6-existing-link-regression-02` — PASS;
- installed tasks0.1.25: `artifacts/wish6-mr-ui-installed-03/result.json`,
  `mr-worktree.png` — PASS, no writes, actual screenshot visually reviewed.

Not proved live: creating/replacing the user's real link, a live fork or access
failure. Missing optional sources show a local recovery message/settings link;
0.1.25 did not have durable recovery.0.1.26 adds explicit scoped addressed recovery
through the existing host Inbox capability; no live failure/real Inbox request
was manufactured for acceptance.

### Addressed recovery checks (0.1.27)

The source command above also runs `RecoveryTests.cs`:29 checks for before-delivery
question visibility/durable context, same UUID/multiple tabs, offline/delivery
retry, cross-project and wrong decision, external answer after recreated service,
cancel/defer/recheck, lost reply/Resolve ACK, stale link, disabled worker,
shared recovery admission/cancellation, and before-publication context check.
The final three cases verify a removed Jira remote link becomes a rejected stale
context (not a false AInbox outage), and non-MR/non-numeric URLs cannot create a
durable request even while the optional owner is absent. The removed-link case
failed on0.1.26 before the bounded correction; `artifacts/wish6-mr-recovery-edge-red`
retains that run.0.1.27 repeats the whole suite green.
The UI command has11 checks including held POST/full question, undelivered retry,
reopen without duplicate, lost reply ACK and refusal from another channel.
All Inbox writes are simulated; no real Telegram message is sent.

Actual isolated HTTP/worker/restart check:

```powershell
./scripts/invoke-verify.ps1 -SessionId $session -Command 'dotnet run --project tests/TasksWorktreeActionsSmoke/TasksWorktreeActionsSmoke.csproj -- artifacts/mr-link-package-NEW/tasks D:/Projects/boy-scout/artifacts/todo-graph/plugins/git-worktrees artifacts/mr-link-private-NEW --mr-recovery'
```

This uses the already-installed trusted Git-worktree package only as a regression
fixture input, **not an updater original**. The private fixture needs generated
host `wwwroot` (`npm.cmd run build:todo-graph` through invoke-verify, no deploy).
Its Inbox is fake; private tasks worker/HTTP/owner context and collection checks
are real. It proves missing owner→durable request→addressed cancel, cross-project
rejection, unchanged link, and persistence after host restart.

Evidence: `artifacts/wish6-mr-recovery-source-02/recovery/checks.json`,
`artifacts/wish6-mr-recovery-ui-final/fixture-recovery-{publishing,undelivered,canceled}.png`,
`artifacts/wish6-mr-recovery-private-final`,
`artifacts/wish6-mr-recovery-installed-final/mr-worktree.png` and `result.json`.
Screenshots actually viewed: pending request contents/disabled consent/retry are
readable; canceled state is neutral rather than a persistent warning. Installed
Chrome remains unmodified and read-only; loaded recovery has no saved request.

Final0.1.27 evidence supersedes the0.1.26 runs above:
`artifacts/wish6-mr-recovery-source-0127/recovery/checks.json` (29),
`artifacts/wish6-mr-recovery-ui-0127/checks.json` (11),
`artifacts/wish6-mr-recovery-private-0127` (actual private HTTP/worker/restart),
`artifacts/wish6-mr-recovery-installed-0127/{result.json,mr-worktree.png}`
(actual maximized Chrome, no live writes). Final installed screenshot actually
viewed; real MR/worktree match and existing link remain visible, recovery state
loads without an erroneous new question.
