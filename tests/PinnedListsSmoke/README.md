# Pinned projects/worktrees checks

All checks/builds run through `scripts/invoke-verify.ps1` with one own SessionId.
Use a NEW Attempt/output each time. This does not install a plugin.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<own-id>' -Command '& ./tests/PinnedListsSmoke/verify.ps1 -Attempt NEW'
```

- `model.mjs`: real shared preference helper and worktree row model — pin/unpin,
  per-item storage keys, project scopes, reload/cross-tab notification, denied read,
  failed write, malformed flags/retry and lifecycle listener cleanup; every sort/filter.
- `projects.cjs`: actual Angular ProjectsViewModel, stable groups, no pin API/navigation,
  no draft loss, storage failure/retry and two-instance sync.
- `action-labels.mjs`: source-contract check for «Закрепить» / «Открепить» in both
  current templates, retained aria-pressed, accessible names and handlers. Not a
  browser/render/accessibility PASS. Run through invoke-verify with an own SessionId.
- `current-ui.mjs <NEW-output> <installed-version> [projectId]`: current installed
  UI, ordinary visible Chrome with start-maximized/viewport:null and an owned profile.
  Pin/unpin through pointer/Enter/Space, labels/pressed/focus/order/reload, shared
  worktree button and browser-only storage-error/retry fixture. No numeric viewport,
  GPU flags or backend mutations; does not launch/update TodoGraph. Example:

  ```powershell
  powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<own-id>' -Command 'node tests/PinnedListsSmoke/current-ui.mjs artifacts/pinned-ui-repeat-NEW <actual-version>'
  ```
- `publication.mjs <prepared-root> <NEW-output>`: verifies installed version/date,
  prepared/served plugin UI hash and the served host project's visible unpin label.
  This is publication evidence, not a rendered/interaction PASS.

Current shared-toggle package preparation reuses `UIComponentsSmoke/prepare-layout.ps1`
with `-PinnedToggle`, an explicit `-SourceBaseline` (the last UI release before a
metadata-only package), and `-ExpectedReleasedAt`. Only pin catalog/button/SDK inputs,
version and the new release's date may differ; all non-UI managed files stay identical.
The immutable2.3.8 original is `artifacts/plugin-release-date/release-8a3c91-r1/git-worktrees`;
the2.3.9 candidate is `artifacts/pinned-ui-64c9ab/prepared-r1/git-worktrees`.
- `prepare-isolated.mjs <NEW-output>`: approved2.0.7.3 overlay on immutable
  `artifacts/worktree-size/prepared-isolated-r3/git-worktrees` (2.0.7.2), using its saved
  release source plus frozen pin delta in `artifacts/pinned-lists-c15e82/prepared-r2/release-source`.
  No installed data copied; every backend/other package file compared. These local
  immutable inputs must be retained for repetition; source2.0.9 is not substituted.
- `browser.mjs <prepared-root> <NEW-output>`: actual built Angular and Lit UI in
  visible Google Chrome, start-maximized/viewport:null. Owned HTTP fixture and disk
  browser profile; no backend writes. Pointer/keyboard, aria-pressed, retained focus,
  reload, real browser restart, cross-tab updates, error/retry, filters and wide/narrow.
  `verify.ps1 -BrowserOnly -UiDirectory <root> -NormalChrome -Attempt NEW` explicitly
  selects ordinary visible Chrome diagnostics if default Chrome is blocked;
  it does not force actions or pretend a blocked UI passed.
- `baseline.mjs <NEW-output>`: read-only initial installed screenshots.
- `installed.mjs <NEW-output> [projectId]`: actual installed host/plugin2.0.7.3,
  real pointer/keyboard pin/unpin/reload/restart and wide/narrow screenshots in an
  own browser profile, no user-profile changes and all server mutations blocked.

Installed repetition after an authorized update:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<own-id>' -Command 'node tests/PinnedListsSmoke/installed.mjs artifacts/pinned-lists-installed-NEW'
```

Inspect saved PNGs before claiming visual quality. Read `result.json`: a test
script/served JS/build is not proof of actual browser success. Initial source
browser-r1 stalled on pointer actionability despite a rendered button; no force
click was substituted. Complete results are tracked in the task records.

## Explicitly approved Chrome diagnostics

`diagnose-chrome.ps1 -Attempt NEW` reuses documented read-only desktop/session
guards and the existing native trace probe. Its r1 stopped before page creation
because actual expected tracing categories were absent; this is not a GPU finding.

`native-chrome.mjs <NEW-output>` records actual Chrome category response, native
static navigation/frames/geometry/capture and paired WTS state. It never navigates
to the application or counts as a UI test. Optional `--disable-gpu` is a separate
process-local experiment requiring explicit consent, not an automatic fallback.
Only the exact newly owned debug endpoint is closed. No personal browser profile,
Windows setting, driver or installed package is changed. `--browser-log` keeps a
bounded journal of that own Chrome process and target/crash event metadata only.

## Published state and intentional limit

Host UI deploy and exact scoped update2.0.7.2→2.0.7.3 completed. The user explicitly
chose to skip further browser testing; `installed.mjs` was NOT run after publication.
No current-feature screenshot/visual PASS/generated concept exists. Old baseline PNGs
show the pre-change UI only. Browser scripts remain available for later optional use.

`deployment-state.mjs <prepared-root> <NEW-output>` confirms only API health, installed
version and hashes of served plugin/project assets. It does not click or render UI,
does not mutate the server, and must not be presented as a passed browser scenario.
