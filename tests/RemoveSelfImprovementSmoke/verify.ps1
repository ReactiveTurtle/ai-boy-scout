$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Run this script through scripts/invoke-verify.ps1.' }
& npm.cmd run build:todo-graph
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& dotnet build src/AppHost/AppHost.csproj
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
foreach ($project in @('RemoveSelfImprovementSmoke', 'AppHostSmoke')) {
    & dotnet run --project "tests/$project"
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
& "$PSScriptRoot/verify-independent.ps1"
exit $LASTEXITCODE
