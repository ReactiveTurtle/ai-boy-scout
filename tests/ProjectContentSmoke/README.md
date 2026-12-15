# Project screen host slot (ITR-097)

From the repository root:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<your-session-id>' -Command '& ./tests/ProjectContentSmoke/run.ps1 -NormalChrome -PlaywrightModule "C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/workshop-images-browser-itr048-dc8cee/node_modules/playwright/index.mjs"'
```

The runner holds the shared verification lock through VM tests, the actual host UI
build and the private HTTP/visible Google Chrome scenario. Chrome starts maximized,
`viewport:null`; narrow checks resize its real window via CDP. Pass an existing
local Playwright module via `-PlaywrightModule` or `PLAYWRIGHT_MODULE`. The example
path was present when verified; there is deliberately no permanent dependency on
that temporary installation and no automatic install. Preflight fails before the
build if the module is missing (the broader test-suite issue is BSR-000486).

`-NormalChrome` explicitly starts the ordinary installed Google Chrome with its
own fresh profile, a loopback CDP port, and no headless/other browser. It then uses
Playwright's existing CDP support and `viewport:null`. The user's profile is not
used. This mode is explicit, never automatically selected after a failure. The
normal startup helper is local to this fixture; there is no new browser dependency.
An ordinary zero-code launcher handoff waits for this profile's actual CDP port;
it is not treated as failure or permission to launch a second browser. Final
cleanup sends `Browser.close` to that owned browser, not just disconnecting the
CDP client (Chrome may re-execute outside the original launcher process tree).
The initial navigation waits for document commit followed by strict visible loader
and content assertions, not a document lifecycle event behind the deliberately
held initial availability request. No timeout or functional assertion is relaxed.
Same-document URL changes also wait for commit, followed by exact target element/
scope checks: they must not wait for `load` of the old document whose native module
response is deliberately held by the late-import test. Route handlers are drained
with the library's `unrouteAll({behavior:'wait'})` before removing a delay/closing Chrome.

`view-model.cjs` exercises the actual Angular signal VMs (no browser): initial
unknown versus empty; persistent mounted lifetime during background reads/failures;
confirmed timestamp; disabled/no fallback, foreign/global refusal, project route
reuse, unsubscribe and late outputs after disposal. The first regression failed
before `project.content` was added to persistent host surfaces.

`Program.cs` creates **only owned synthetic UI-only packages**, an ephemeral
loopback ASP.NET host using the actual `PluginCatalog`/project settings guards,
and three isolated in-memory project contexts. It serves the built Angular app.
No installed package, real project, session provider, AInbox or database is used.

`browser.mjs` checks the real `/projects/<id>/content` route and actual generic
loader: delayed initial read without false empty; plugin-owned content/navigation
without the legacy project wrapper; project-only scope/no invented directory;
background read/error preserves DOM, input and last-success time; local retry;
real host setting disable/re-enable; a delayed real ESM import during SPA project
switch; missing-owner recovery links, keyboard focus, wide/narrow overflow and
host typography. Browser requests are read-only; the test driver toggles only
its own synthetic package through the actual host API. Screenshots and JSON
evidence are saved under a fresh `artifacts/project-content/<UUID>/`.

Synthetic buttons/drafts prove content ownership/lifecycle, **not** a ready
«Проект» plugin, a real plugin-settings workflow, a full screen migration or a
removed launch provider. The default project route is unchanged. The new real
plugin and explicit installation/cutover are separate iterations. No runtime
launch, durable data migration, process cleanup, production update or UI concept
is performed by this runner.

## Read-only publication preflight

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<your-session-id>' -Command 'node tests/ProjectContentSmoke/publication-preflight.mjs'
```

This separate inventory reads all registered projects, their registered existing
worktrees and task application states through host GET APIs. It never sends
Start/Stop/recovery/update or edits a database. Any live/pending evidence or incomplete
read blocks the report (`allowedAtObservation:false`, exit 2). A green snapshot is
not an atomic deployment fence, proof of no external effects, or permission to stop
an instance that appeared later; preconditions must be rechecked before publication.
Output is fresh `artifacts/project-content/preflight-<UUID>/preflight.json`.
The main checkout is excluded only from the worktree-specific API that explicitly
rejects it (`WorktreeApplicationLaunch.Address`); all legacy task states remain
included. Unsupported reads/409s are recorded with their reason, never assumed stopped.

## Installed read-only entry (after compatible host publication)

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<your-session-id>' -Command '& ./tests/ProjectContentSmoke/installed.ps1 -ProjectId <explicit-project-guid>'
```

This verifies the actual installed slot catalogue and additive route, the current
missing-owner state (no real project-screen package has been installed by this task),
visible recovery links, ordinary maximized Chrome/wide+narrow/typography and unchanged
project settings. Browser writes are blocked and must remain absent. It does not
install/enable anything or read/correct old launch attempts. A host without the new
slot or a project with an already connected owner fails explicitly; the test does
not replace an existing owner's workflow. Evidence: fresh
`artifacts/project-content/installed-<UUID>/`. This is not a full «Проект» plugin or
proof that the launch provider was removed.

`installed.ps1` sets the ordinary-Chrome mode and resolves an existing Playwright
module before Node starts, avoiding nested inline PowerShell quoting. Pass
`-PlaywrightModule` when the documented local installation is unavailable. Captures
use the native visible-view CDP command with a 15-second deadline, not viewport
emulation or a longer screenshot timeout.
Capture failures record their phase and do not prevent independent navigation/
settings checks; they still make `passed:false` and the command fail. Only both
successful PNG captures plus all runtime assertions produce a successful result.
