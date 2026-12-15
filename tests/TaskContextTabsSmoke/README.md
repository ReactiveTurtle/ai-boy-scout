# Task context tabs browser regression

Uses the real production-built UI with an isolated in-memory HTTP fixture. No real task/backend mutations. Chrome is visible and maximized with `viewport: null`; narrow sizes are explicit scenarios. Screenshots: `artifacts/task-context-tabs/`.

Timing is checked in the Now panel only, including the aggregate across all task runs, unchanged fixture totals, computed typography and clipping in wide/narrow windows. Narrow scenarios resize the real Chrome window via CDP rather than overriding the viewport.

Run from repository root (use a unique session ID):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId <session-id> -Command 'npm.cmd run build:todo-graph; if ($LASTEXITCODE -eq 0) { node tests/TaskContextTabsSmoke/browser.mjs }'
```

The default Playwright location is the existing local installation in `%LOCALAPPDATA%/Temp/opencode/repair-chain-browser-a91d/node_modules/playwright/index.mjs`. Set `PLAYWRIGHT_MODULE` to another installed `playwright/index.mjs` when needed; no installation is performed.

After static UI deployment, inspect the first active task read-only (all mutating browser API requests are blocked):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId <session-id> -Command 'node tests/TaskContextTabsSmoke/browser.mjs --live'
```

Optional `TODOGRAPH_URL` overrides `http://127.0.0.1:5207` for the deployed check. It visits all seven tabs (including Diff) and wide/narrow layouts without typing or submitting data on the real task. Actual backend execution of process actions is outside this UI regression. The dedicated real Git/HTTP Diff scenario is documented in `tests/TaskGitDiffSmoke/README.md`; adding the tab does not resolve the unrelated historical analysis-form failure BSR-000326.
