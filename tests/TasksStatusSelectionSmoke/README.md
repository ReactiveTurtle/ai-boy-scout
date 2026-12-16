# Checkbox status filter — tasks0.1.28

Run from the worktree root in PowerShell7.5+. All verification uses the shared
lock, same session ID, and a **new output directory** on every execution.

```powershell
$session = 'ses_d86104431ffeFMFmGyhDgqW95Z'
./scripts/invoke-verify.ps1 -SessionId $session -Command 'dotnet run --project tests/TasksStatusSelectionSmoke/TasksStatusSelectionSmoke.csproj -- artifacts/status-selection-source-NEW'
./scripts/invoke-verify.ps1 -SessionId $session -Command '& ./scripts/publish-plugins.ps1 -PluginId tasks -Output artifacts/status-selection-package-NEW'
./scripts/invoke-verify.ps1 -SessionId $session -Command '$env:PLAYWRIGHT_MODULE="C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/workshop-images-browser-itr048-dc8cee/node_modules/playwright/index.mjs"; node tests/TasksStatusSelectionSmoke/browser.mjs artifacts/status-selection-package-NEW/tasks artifacts/status-selection-ui-NEW'
./scripts/invoke-verify.ps1 -SessionId $session -Command 'dotnet run --project tests/TasksWorktreeActionsSmoke/TasksWorktreeActionsSmoke.csproj -- artifacts/status-selection-package-NEW/tasks D:/Projects/boy-scout/artifacts/todo-graph/plugins/git-worktrees artifacts/status-selection-private-NEW --mr-recovery --status-selection'
```

The source fixture compiles the owner package and checks20 cases: union before
paging, distinct next page, clamping, configured order, none vs all, counts before
selection, unknown and duplicate IDs, legacy single filter, assignment/search,
project address parity, bounds/conflicts and unchanged persisted files. It has no
Jira/network dependency. The private-host test checks actual HTTP repeated query,
empty sentinel, legacy parity/400, alongside unchanged link/create/recovery/
restart/6collections. Installed Git-worktrees is only trusted regression input,
not an updater original. Its existing harness needs generated `wwwroot` from
`npm.cmd run build:todo-graph` through invoke-verify; do not deploy host for this test.

The browser fixture loads the prepared tasks bundle into the installed host shell
with simulated page reads and **all POST blocked**.10 checks cover visible/all/
none/multiple, page reset, keyboard Space/focus, reopen persistence, newly observed
statuses, last-good/error, delayed old selection, unavailable/corrupt storage,
unknown saved IDs, long Russian labels and computed typography. It does not
replace real owner HTTP or installed-data verification.

Installed actual-data scenario (no fixtures and all non-GET blocked):

```powershell
./scripts/invoke-verify.ps1 -SessionId $session -Command '$env:PLAYWRIGHT_MODULE="C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/workshop-images-browser-itr048-dc8cee/node_modules/playwright/index.mjs"; node tests/TasksStatusSelectionSmoke/installed.mjs artifacts/status-selection-installed-NEW'
```

It uses a fresh browser context, chooses two real nonempty statuses, verifies
actual backend total/items and reload persistence, then restores All in that
context. No real Jira/task/link/policy changes. Every browser run is visible
Chrome, maximized OS window, `viewport:null`; no viewport sizing/emulation.

Final evidence16Dec2026:
- `artifacts/wish6-status-selection-source-01/checks.json` —20 PASS.
- `artifacts/wish6-status-selection-ui-final/checks.json` —10 PASS;
  `multi-status-selection.png` and `all-statuses-final.png` actually viewed.
- `artifacts/wish6-status-selection-private-r2` —actual private HTTP/worker/restart PASS.
  Previous run stopped on a duplicate local test-variable name; production package
  was unchanged by the test-only rename and was not rebuilt unnecessarily.
- `artifacts/wish6-status-selection-installed-01/result.json` —4 PASS;
  `selected-statuses.png` actually viewed: Review2+INPROGRESS3 →5of169,
  reload retains selection, All restores169, writes/errors empty, labels/buttons14px,
  no horizontal overflow. All13 actual statuses remain discoverable without a popup.

Private query contract: omit `statusIds` for All (legacy `statusId` supported);
repeat `statusIds=one&statusIds=two` for a union; `statusIds=` means explicit None.
Mixed new/legacy or mixed empty/nonempty IDs is400. Up to128 explicit IDs; All
is implicit and includes later observed statuses. Preference is browser-local
`todograph:tasks:status-filter:v1:board` (or native project ID for legacy UI),
JSON null=All and string array=explicit set, empty array=None. Unknown saved IDs
are visible; unavailable preference storage does not prevent filtering.

This changes **display only**. Terminal-status exclusion, discovery/refresh
cadence and automatic/restarted search policy are not implemented by these checks.
Unverified: other resolutions/narrow windows, real storage corruption, shared
cross-browser preference sync (not a supported contract), pathological4096-status UI.
