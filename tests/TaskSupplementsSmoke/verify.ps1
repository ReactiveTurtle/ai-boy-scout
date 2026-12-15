param([switch]$IncludeLegacyStop)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Run through scripts/invoke-verify.ps1.' }

dotnet build BoyScout.sln
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
npm.cmd run build:todo-graph
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet run --project tests/TaskSupplementsSmoke/TaskSupplementsSmoke.csproj -- --browser
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$tempRoot = [System.IO.Path]::GetFullPath((Join-Path $env:LOCALAPPDATA 'Temp\opencode'))
# ITR103 hardcodes headless Edge and stale tab selectors (BSR-000304 / BSR-000245).
# This feature's configured approval gate is exercised in TaskSupplementsSmoke/visible Chrome instead.
foreach ($suite in @('TodoGraphMigrationDriftSmoke', 'ITR108LateResultSmoke', 'ITR120IndependentRunsSmoke')) {
    dotnet run --project "tests/$suite/$suite.csproj" -- $tempRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
if ($IncludeLegacyStop) {
    # Known paused-write fixture deadlock, BSR-000239; intentionally not suppressed or rewritten.
    dotnet run --project tests/ITR089StopSmoke/ITR089StopSmoke.csproj -- $tempRoot
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
exit 0
