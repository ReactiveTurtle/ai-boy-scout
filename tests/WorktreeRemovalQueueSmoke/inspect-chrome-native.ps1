param([switch]$TempProfile, [switch]$Foreground, [string]$RunId = ([Guid]::NewGuid().ToString('N')))
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
if ($RunId -notmatch '^[a-zA-Z0-9-]+$') { throw 'RunId must be a simple owned diagnostic key.' }
$snapshot = 'artifacts/permanent-removal-a82f19/chrome-native-' + $RunId + '-session.json'
& tests/WorktreeCatalogSmoke/read-session-lock-state.ps1 -OutputPath $snapshot
$state = Get-Content -LiteralPath $snapshot -Raw | ConvertFrom-Json
if ($state.lockState -ne 'Unlocked') { throw ('Visible Chrome inspection requires an unlocked desktop: ' + $state.lockState) }
$env:PLAYWRIGHT_MODULE = Join-Path $env:LOCALAPPDATA 'npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs'
if ($TempProfile) {
    $output = Join-Path $env:LOCALAPPDATA ('Temp/opencode/permanent-removal-chrome-a82f19-' + $RunId)
    if (Test-Path -LiteralPath $output) { throw 'Use an absent owned directory for the location control; do not overwrite diagnostics.' }
    if ($Foreground) {
        node tests/DevelopmentDialogueSmoke/chrome-navigation-probe.mjs --fresh --output $output --foreground-before-navigation
    } else {
        node tests/DevelopmentDialogueSmoke/chrome-navigation-probe.mjs --fresh --output $output
    }
} else {
    node tests/DevelopmentDialogueSmoke/chrome-navigation-probe.mjs --fresh
}
exit $LASTEXITCODE
