param([ValidateSet('capture','verify')][string]$Mode, [string]$Output)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
New-Item -ItemType Directory -Path $Output -Force | Out-Null
$active = Join-Path $Output "native-active-$Mode.json"
& opencode api get /api/session/active | Out-File -LiteralPath $active -Encoding utf8
if ($LASTEXITCODE -ne 0) { throw 'Native preflight failed.' }
& node tests/TaskAnalystSmoke/navigation-preservation.cjs $Mode 'http://127.0.0.1:5207/projects/37db93da-0111-4b8f-ba22-db7b003d91bb/tasks/d32863e9-6c0b-4d0e-a73d-8240569cfdaf' $Output $active
exit $LASTEXITCODE
