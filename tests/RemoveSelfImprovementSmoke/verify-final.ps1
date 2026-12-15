$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Run this script through scripts/invoke-verify.ps1.' }
& node tests/RemoveSelfImprovementSmoke/installed.mjs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& node tests/RemoveSelfImprovementSmoke/browser.mjs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& dotnet run --project tests/RemoveSelfImprovementSmoke
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& "$PSScriptRoot/verify-independent.ps1"
exit $LASTEXITCODE
