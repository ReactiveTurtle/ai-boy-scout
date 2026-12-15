$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
node tests/IsolatedPluginRuntimeSmoke/installed-migration.mjs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/IsolatedPluginRuntimeSmoke/installed-exports.ps1 -ExpectedPluginId service-management-launch -ExpectedVersion 1.0.1 -ExpectedProjectId 37db93da-0111-4b8f-ba22-db7b003d91bb
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$env:PLAYWRIGHT_MODULE = Join-Path $env:LOCALAPPDATA 'Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs'
node tests/SessionManagerSmoke/installed-browser.mjs http://127.0.0.1:5207 artifacts/plugin-migration-installed/session-manager-82a4d1f6 0.2.2
exit $LASTEXITCODE
