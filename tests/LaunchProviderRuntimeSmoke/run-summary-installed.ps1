param(
    [string]$SessionId = ('manual-launch-summary-' + [Guid]::NewGuid().ToString('N')),
    [string]$Output = ('artifacts/worktree-launch-status/installed-manual-' + [Guid]::NewGuid().ToString('N')),
    [string]$PlaywrightModule = 'C:/Users/denis.aktuganov/AppData/Local/npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs'
)
$ErrorActionPreference = 'Stop'
if ($env:BOY_SCOUT_VERIFY_SESSION) { throw 'Run this entry directly; it gets the normal verification lock itself.' }
if (-not (Test-Path -LiteralPath $PlaywrightModule)) { throw 'Pass an existing PlaywrightModule; no automatic installation.' }
$env:PLAYWRIGHT_MODULE = $PlaywrightModule
$quotedOutput = "'" + $Output.Replace("'", "''") + "'"
& (Join-Path $PSScriptRoot '../../scripts/invoke-verify.ps1') -SessionId $SessionId -Command "node tests/LaunchProviderRuntimeSmoke/summary-installed.mjs $quotedOutput"
exit $LASTEXITCODE
