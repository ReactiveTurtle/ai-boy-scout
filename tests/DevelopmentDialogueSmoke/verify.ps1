param([switch]$ResumeRegression, [string]$FromProject = 'DevelopmentExecutionSmoke')
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Run through scripts/invoke-verify.ps1.' }
if (-not $ResumeRegression) {
dotnet build BoyScout.sln
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
npm.cmd run build:todo-graph
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
node scripts/build-plugin-ui.mjs artifacts/plugins-development
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet run --project tests/DevelopmentDialogueSmoke -- --browser
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
$reached = $false
foreach ($project in @('DevelopmentExecutionSmoke', 'DevelopmentAssignmentSmoke', 'TaskSupplementsSmoke', 'ToolWorkSmoke', 'SessionModuleSmoke', 'ModuleArchitectureSmoke', 'TodoGraphMigrationDriftSmoke')) {
    if ($project -eq $FromProject) { $reached = $true }
    if (-not $reached) { continue }
    Write-Host "Verification: $project"
    dotnet run --project (Join-Path tests $project)
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
dotnet test BoyScout.sln
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet run --project tests/DevelopmentDialogueSmoke -- --native
exit $LASTEXITCODE
