# Unused code cleanup regression

Visible maximized Google Chrome (`viewport: null`), then a narrow native window.
Uses built Angular assets, a synthetic task and read-only process/feedback snapshots
from `TODOGRAPH_URL` (default `http://127.0.0.1:5207`). No production writes or model
calls. Checks the current graph inspector, node keyboard movement, task stage,
rendered Markdown/local comment draft and feedback page. Not a backend E2E test.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<unique-id>' -Command 'npm.cmd run build:todo-graph; if ($LASTEXITCODE -eq 0) { node tests/UnusedCodeCleanupSmoke/browser.mjs }'
```

Existing Playwright is loaded from `%USERPROFILE%/.config/opencode/node_modules/playwright/index.mjs`;
`PLAYWRIGHT_MODULE` can override the module path. No new dependencies.
Screenshots and result: `artifacts/unused-code-cleanup/<timestamp>/`.
`--installed` checks installed static assets with the same controlled API fixtures,
not the user's task data.
