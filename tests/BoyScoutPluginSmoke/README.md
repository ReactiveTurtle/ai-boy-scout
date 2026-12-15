# Boy Scout plugin operational checks

Run all build/smoke commands through `scripts/invoke-verify.ps1`, with one stable
SessionId. No package is installed by these fixtures. Outputs must be NEW paths.

Canonical saved chain (chooses the discovered Playwright package, prepares a fresh
package, verifies migration/runtime/Chrome/MCP and publishes a separate MCP client):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<own-id>' -Command '& ./tests/BoyScoutPluginSmoke/verify.ps1 -Attempt <NEW-attempt>'
```

```powershell
$env:PLAYWRIGHT_MODULE = 'C:\Users\denis.aktuganov\AppData\Local\Temp\opencode\workshop-images-browser-itr048-dc8cee\node_modules\playwright\index.mjs'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<own-id>' -Command 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/publish-plugins.ps1 -PluginId boy-scout -Output artifacts/boy-scout-prepared-NEW; if ($LASTEXITCODE -eq 0) { node tests/BoyScoutPluginSmoke/migration.mjs artifacts/boy-scout-migration-NEW }; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/BoyScoutPluginSmoke -- artifacts/boy-scout-prepared-NEW/boy-scout artifacts/boy-scout-runtime-NEW --browser }'
```

Actual private PluginCatalog/HTTP/owned durable data; the session adapter and
AInbox are controlled fixtures, not a real provider or delivery to a human.
Checks: project and Origin guards, stable receipts/CAS, original imported IDs/text/
dates/proposal/BST history, missing model→AInbox→defer, read-only host file tool,
pause/recover without another prompt, restart, MCP HTTP, six collected generations.
The host bridge test also rejects reads/writes of another plugin's AI profile.

Browser script: `tests/BoyScoutPluginSmoke/browser.mjs`, visible Google Chrome,
start-maximized / viewport:null, real narrow-window resize. Report list/detail,
creation, history, import entry point, model panel, independent slow load,
refresh failure/last-good freshness, double submit, lost response/receipt recovery,
late-project response, reload and computed text/overflow checks. PNGs/result.json
are written to the owned runtime output; inspect screenshots before claiming UI ready.

`migration.mjs` creates an owned SQLite fixture and invokes the real read-only
exporter. It checks the source fingerprint is unchanged and that unknown tables,
empty projects, full original text and historical tasks/proposals survive.

Not established by these checks: live-model quality, the actual installed app,
real AInbox delivery, user-local data cutover or recovery of an uncertain native
create. Installation and operational migration require their own explicit checks.

## Installed read-only verification

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<own-id>' -Command 'node tests/BoyScoutPluginSmoke/retired-source.mjs; if ($LASTEXITCODE -eq 0) { node tests/BoyScoutPluginSmoke/installed-api.mjs C:/Users/denis.aktuganov/AppData/Local/todo-graph-v2/boy-scout-migration-final-8f31c4 artifacts/boy-scout-installed-NEW }'
```

This compares every imported project's raw archive tables and report totals through
the installed API, checks AI is paused and assets are served. It does not render UI.
`installed.mjs <projectId> <reportId> <NEW-output>` is the saved visible-Chrome,
read-only original-report/history and wide/narrow scenario (requires PLAYWRIGHT_MODULE).

Current cutover: 519 reports/27 projects imported and individually compared; global
MCP switched to the plugin. Runtime-r7 passed without browser. Chrome automation
stayed at about:blank; ordinary Chrome CDP attachment also timed out before opening
the app. Evidence is under `artifacts/boy-scout-plugin-8f31c4/runtime-r5` and
`runtime-r6`. No valid UI screenshot or generated UI concept was obtained;
user explicitly authorized cutover with UI unverified. Do not equate asset HTTP200
or the assertions in browser.mjs with a passed visual check.
