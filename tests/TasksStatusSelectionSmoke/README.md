# Status multiselect — tasks0.1.34 (wish6 / ITR-011)

Current display control is a compact owner-local `tg-status-multiselect`:
native Popover/checklist/search with Floating UI1.8.0 (already installed, MIT).
Buttons use UI-003. No new dependency, host contract, backend policy or preference
key. One current consumer stays local; extracting a generic SDK component is not
warranted. Options/selected IDs come from the monitor; the child owns only popup,
search and positioning lifecycle. No separate persistence/API calls.

The original checkbox query semantics below remain unchanged. The popup preserves
native keyboard Space, supports Enter/search/ArrowDown/Escape and light dismissal;
Escape/Close return focus, closing/disconnecting releases autoUpdate. Polling does
not reset its search or checkbox focus. All/None apply to the complete set, not just
the searched options. Missing saved IDs remain visible/removable. Preference errors
remain visible outside the closed popup.

Final evidence:
- `artifacts/wish6-multiselect-browser-final134`: actual final bundle Chrome PASS,
  including search/empty/search retention, keyboard/light dismissal/cleanup,
  persistence/none/all/subset/delayed read/storage failures and a long list whose
  complete popup bounds fit the **actual maximized window**, with list-only scroll.
  A rejected129th selection, including a repeated rejection with unchanged owner
  state, restores the actual checkbox value (Lit `live` + local requestUpdate), not
  a phantom checked option. Reproduced red on0.1.32 in `wish6-multiselect-limit-red`.
- `wish6-multiselect-source-regression`:20 production-source query checks PASS.
- `wish6-multiselect-loading-final134`5 and `wish6-multiselect-terminal-final134`6
  actual final-bundle Chrome checks PASS.
- `wish6-multiselect-private-final`: actual new DLL/private HTTP/restart/6collections
  PASS. Backend source unchanged; initial DLL hash differed from0.1.30 due confirmed
  Git informational-version metadata.0.1.34 DLL exactly matches this private-tested
  0.1.31 DLL; not replaced by an old binary to make hashes pass.
- `artifacts/wish6-multiselect-installed-0134`: actual installed Chrome PASS:
  Review2+INPROGRESS3 →5of169, reload retains two statuses, All restores169.
  Real option search retains selection; Escape returns focus. No non-GET/writes/errors,
  controls/labels14px, popup fits all window bounds.
  Real screenshots viewed: `selected-statuses.png` and `compact-status-filter.png`.

0.1.31 was installed first, but visual self-review found its popup bottom clipped
with13 actual options. Fixed before declaring ready, using Floating UI size() and
a flex/scroll list; source/installed tests now assert vertical as well as horizontal
bounds.0.1.32 scoped operation `fca45ed7-39dc-49a4-8909-3248acfb7db3` succeeded.
Initial attempt had an original-path typo and was rejected before receipt creation;
Status confirmed no accepted operation before correcting that same ID.
0.1.33 corrects the rejected-checkbox edge; scoped operation
`fb95f591-f3f8-41d9-9031-9166cc7dd0d1` Succeeded/Completed. Other packages/host not restarted.
Final0.1.34 also reconciles repeated rejected changes without an owner property
change. Operation `1b55cb9c-45b7-453d-89ee-675755a0fc72` Succeeded/Completed.

Repeat current UI fixture with prepared `artifacts/wish6-tasks-0134-final/tasks`
and a new output directory using the commands below. `installed.mjs` verifies the
real installed control without mutations; it only changes browser-local selection
in its fresh context and restores All. Keep an immutable prepared Git package for
private tests, e.g. `artifacts/wish6-terminal-git-baseline/git-worktrees`, not a
previous test copy whose manifest was incremented to99.x by collection checks.

## Original checkbox stage and unchanged query contract

Historical tasks0.1.28 evidence follows; the current ordinary selection popup is an
explicitly approved replacement for that stage's permanently visible checkbox row.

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
