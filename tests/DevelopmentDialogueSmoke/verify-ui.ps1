$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Run through scripts/invoke-verify.ps1.' }
npm.cmd run build:todo-graph
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/publish-plugins.ps1 -Output artifacts/plugins-development -Configuration Debug
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet run --project tests/DevelopmentDialogueSmoke -- --browser
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet run --project tests/WorkspaceProcessSmoke -- --browser
exit $LASTEXITCODE
