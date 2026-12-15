# Native archive command checks

## Current2.3.0: backup keeps worktree

Новый основной сценарий — archive-only, не прежнее archive+delete. Старые тесты
сохраняют контракты прежних квитанций/истории, но не определяют новый UI.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<own-session-id>' -Command 'dotnet run --project tests/WorktreeArchiveCommandSmoke -- --backups'
```

`--backups`: actual ZIP+full bundle while retaining files/index/ref/registration;
selected replacement only after verified/durable success, pending/Unknown protection;
archive-only refuses branch deletion; separate delete worktree keeps ZIP; missing
worktree rejected; full restore after source GC with staged/working/untracked and
literal links without traversing targets; re-archive restored worktree replaces ZIP
only; delete ZIP keeps worktree; disabled guard; shared1active/16queued admission,
cancellation/slot release and conflict with worker's repository lease.

`--recovery-permanent` preserves legacy addressed choices and additionally tests
full restore after branch-only with literal links. New version2 archive-only recovery
uses a fresh addressed choice, never silently reinterprets an old Unknown request.

Actual render/routing/state checks:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<own-session-id>' -Command 'node tests/WorktreeCatalogSmoke/paused-archive-state.mjs; if ($LASTEXITCODE -eq 0) { node tests/WorktreeCatalogSmoke/recovery-choice-state.mjs }; if ($LASTEXITCODE -eq 0) { node tests/WorktreeCatalogSmoke/queue-fresh-read.mjs }; if ($LASTEXITCODE -eq 0) { node tests/WorktreeCatalogSmoke/retained-archive-state.mjs }'
```

Installed Chrome showcase + safely labeled controlled states:
`tests/UIComponentsSmoke/README.md`. Native PASS is not proof of actual user archive
restoration or GPU/browser readiness. Never run destructive live workflows for tests.

Scratch repositories and plugin-owned test queue only. No user worktree, remote,
ZIP, installed plugin activation or live AInbox decisions are changed. All runs
must use the repository build/test lock:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<own-session-id>' -Command 'dotnet run --project tests/WorktreeArchiveCommandSmoke -- --branches'
```

`--branches`: actual unmerged branch archive and deletion, Git GC removing source
objects, branch-only/full worktree restoration, staged/working bytes, no upstream,
link archive branch-only action and external-target preservation, default-off,
permanent deletion, changed/occupied refs, disabled plugin, collision/changed ZIP
refusal, explicit continuation opt-in/revocation, original request preservation,
addressed AInbox contract fake, exact receipts and untouched remote ref fixture.

Other targeted regressions: `--links-and-cleanup`, `--delete-unverified`,
`--availability`, no argument for exact archive-command receipt recovery.
Each prints its unique `artifacts/worktree-archive-lifecycle/.../result.json`.
These are operational native-owner checks, not installed HTTP or visual evidence.

`--recovery-branches` runs the same native branch suite and adds interrupted
ArchiveWorktree recovery: scratch missing `.git`, literal external junction/link,
default-off and explicit opt-in/off, fresh-snapshot rejection after changed files,
immutable original request, exactly one linked successor on replay, and branch
history restoration after source GC without upstream. AInbox is a test fake.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<own-session-id>' -Command 'node tests/WorktreeCatalogSmoke/paused-archive-state.mjs; if ($LASTEXITCODE -eq 0) { node tests/WorktreeCatalogSmoke/recovery-choice-state.mjs }; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/WorktreeArchiveCommandSmoke -- --recovery-branches }'
```

Focused installed2.2.6 read-only recovery popup check (existing flexible-price
Unknown job, never submit a decision). After real captures only, a clearly labeled
client-only GET fixture demonstrates Running; it never changes the server job.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<own-session-id>' -Command '$env:PLAYWRIGHT_MODULE="C:/Users/denis.aktuganov/AppData/Local/npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs"; node tests/WorktreeCatalogSmoke/recovery-popup-installed.mjs artifacts/archive-recovery/ui-repeat-<unique>'
```

Chrome channel, visible maximized OS window, `viewport:null`, no emulated size.
Only API/external-origin requests are intercepted; same-origin fonts/assets are
untouched. All API writes are blocked and reported. Last-job comparison excludes
only computed per-read archive availability, not recovery decisions or durable
archive fields. A failed screenshot leaves the whole browser check failed, while
already obtained screenshots remain individually useful visual evidence.

Installed read-only browser check (real maximized visible Google Chrome,
`viewport:null`, no command submission):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<own-session-id>' -Command '$env:PROJECT_CONTENT_CHROME_MODE="normal"; $env:PLAYWRIGHT_MODULE="C:/Users/denis.aktuganov/AppData/Local/npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs"; node tests/WorktreeCatalogSmoke/archive-popups-installed.mjs artifacts/branches-ui-<unique>'
```

Requires a current2.2.x installation containing the popup correction (first actual
package2.2.2; combined creation changes explicitly disclosed). Records the actual
version and checks it is unchanged during capture. Exercises Archive/Permanent
popups and default-off checkbox, without clicking destructive submits. Continuation
is checked only if a paused worktree still exists; never manufacture one in user
data. Screenshots/result are saved in that output. CDP/font/navigation failures are
blockers, not UI PASS. `--compare-pdb <old.pdb> <new.pdb>` prints exact source-document
hash differences of prepared packages without modifying either package.
