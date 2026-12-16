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
the new read surface does not yet have durable addressed AInbox recovery. That
gap is explicitly retained in ITR-005, not reported as full negative-path readiness.
