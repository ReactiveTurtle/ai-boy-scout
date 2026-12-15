param([switch]$Live)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Run this script through scripts/invoke-verify.ps1.' }
& (Join-Path $PSScriptRoot 'Installer.ps1')
$scratch = Join-Path $env:TEMP 'opencode\v2-regression-9f7c'
New-Item -ItemType Directory -Path $scratch -Force | Out-Null
foreach ($test in @('OpenCodeSharedServiceSmoke', 'ITR076InboxSmoke', 'ITR136TelegramRepliesSmoke',
    'ITR127StageResultRequestSmoke', 'ITR174AiProcessRefreshSmoke', 'ITR130ProcessAuthoringSmoke',
    'ITR152ConnectionRecoverySmoke', 'ITR097AgentActivitySmoke', 'ITR126SessionCleanupSmoke')) {
    if ($test -eq 'ITR130ProcessAuthoringSmoke') { dotnet run --project "tests/$test" }
    else { dotnet run --project "tests/$test" -- $scratch }
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
if ($Live) {
    dotnet run --project tests/OpenCodeSharedServiceSmoke --no-build -- --protocol-live
    exit $LASTEXITCODE
}
