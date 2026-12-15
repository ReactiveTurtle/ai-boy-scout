# Launch provider selection in project settings

From the repository root, under the common lock:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<unique-session-id>' -Command 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/LaunchProviderSelectionSmoke/build-packages.ps1; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; npm.cmd run build:todo-graph; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/LaunchProviderSelectionSmoke -- --browser }'
```

The isolated host discovers actual published provider DLLs and the common engine. No
launch callback is authorized in this proof: calling the fixture provider writes a marker
and fails the test. One owned legacy Windows Job exercises native admission before any
binding; a synthetic durable Unknown exercises the saved-admission fence without a process.
No ServiceManagement, production binding/package, native AI session or real AInbox is used.
The AInbox consumer is an owned idempotent contract double. Its `/fixture/*` control routes
exist only in this test host, never in production.

Checks: actual capability vs UI-only/engine/foreign package; explicit confirmation and
CAS; disabled provider/dependency before save; one runtime admission; unchanged profiles;
reconstruction with missing selected package. Visible maximized Chrome (`viewport:null`)
exercises the real HTTP save, failed/stale/lost acknowledgement and reload reconciliation,
late preconditions, no launch/install/enable by the selector, addressed request/defer/failure/
answer/cancel and unchanged immutable request across reload. Explicit read-only response
fixtures cover empty/missing/Unknown, long Russian names, wide/narrow/large text and GET error.
Display fixtures never rewrite actual binding/catalog data. Narrow is a real resized Chrome
window, not an artificial viewport.

After the loading-rule update, refresh keeps the existing card/draft mounted. Separate
last-success timestamps for provider GET and AInbox advance only on successful source
responses, not on timers/start/failure. Controlled delayed/failed refresh and AInbox reads
check retained question/input/time and the absence of periodic flickering loaders.

Local setup answers use the separately approved additive Inbox SDK, the same AInbox
request ID and immutable original address. The question remains visible during publishing;
agree-next-step/reject/defer/free-text/cancel do not install, enable, bind or start anything.
Answers from another channel are reflected by addressed reads, not a second question.
The actual HTTP consumer can be checked independently without touching the user's profile:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<unique-session-id>' -Command 'dotnet run --project tests/AInboxTextRepliesSmoke'
```

Evidence: `artifacts/launch-provider-selection/<unique-id>/result.json` and `browser-result.json`
plus PNG files in that directory. The script can also run against a live isolated fixture:
`node tests/LaunchProviderSelectionSmoke/browser.mjs <base-url> <project-id> <owned-evidence-dir>`
(still requires the verify wrapper/environment).

## Installed read-only verification

Do not overwrite an existing baseline. These wrappers use lifecycle → verify locks and
do not publish. Capture before the standard update, check afterward:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-update.ps1 -SessionId '<unique-session-id>' -Command 'node tests/LaunchProviderRuntimeSmoke/installed.mjs --capture artifacts/launch-provider-selection/installed-repeat; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/LaunchProviderSelectionSmoke -- --capture-installed artifacts/launch-provider-selection/installed-repeat }'
npm.cmd run update:todo-graph -- -SessionId '<unique-session-id>'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-update.ps1 -SessionId '<unique-session-id>' -Command 'node tests/LaunchProviderRuntimeSmoke/installed.mjs --check artifacts/launch-provider-selection/installed-repeat; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet run --project tests/LaunchProviderSelectionSmoke -- --check-installed artifacts/launch-provider-selection/installed-repeat; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet run --project tests/LaunchAttemptJournalSmoke -- --installed-schema artifacts/launch-provider-selection/installed-repeat; if ($LASTEXITCODE -eq 0) { node tests/LaunchProviderSelectionSmoke/browser.mjs --installed artifacts/launch-provider-selection/installed-repeat/browser }'
```

The installed browser mode permits GETs only and never presses save/request/toggles.
The read-only SQLite snapshot compares all binding rows exactly; public selector results
must match storage. Existing profiles, panel, preferences, task states and package ownership
are checked separately by the runtime helper. Both opt-in launch packages remain absent.
Schema/Module+Infrastructure Release identities are checked by the existing journal helper.
This is **not** a proof of a real bound Start, a running ServiceManagement stand or live
AInbox/Telegram delivery. Installation/enablement and choosing a real project's binding
still require their own explicit authorization and a separately approved test scope.

### An already installed engine from another operation

The absent-package proof above must stop if another operation has installed a launch
package. Do not uninstall it or replace the original baseline. Only after the user
explicitly chooses to preserve the current installed state, use a **new** evidence
directory and pass `--preserve-installed-launch-packages` to the runtime helper in
both capture/check commands. The flag does not install, enable, update or bind a
package: exact package IDs/ownership and saved preferences must still match that
new baseline after the ordinary host/UI update. The default absent-package guard
remains unchanged for the original scenario. Selection/storage checks still require
no real launch provider and never write a binding; an engine alone is not a provider.

In this session the original evidence remains `installed-20261125-c7a46e/`; the
separately authorized preservation baseline is `installed-preserved-20261125-c7a46e/`.
Capture is refused when before.json already exists. No before file is overwritten.
