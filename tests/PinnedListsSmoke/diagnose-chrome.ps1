param([string]$Attempt = ('run-' + [Guid]::NewGuid().ToString('N')))
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
$root = "artifacts/pinned-lists-c15e82/chrome-$Attempt"
if (Test-Path -LiteralPath $root) { throw 'Choose a NEW diagnostic Attempt.' }
& ./tests/WorktreeCatalogSmoke/read-display-state.ps1 -OutputPath "$root/display-state.json"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$env:COMPACT_OUTPUT = "$root/native"
node tests/WorktreeCatalogSmoke/native-graphics-probe.mjs
exit $LASTEXITCODE
