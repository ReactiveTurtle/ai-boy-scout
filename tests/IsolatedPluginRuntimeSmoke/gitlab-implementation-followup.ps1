$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
$output = 'artifacts/gitlab-isolated-followup-82a4d1f6'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/publish-plugins.ps1 -PluginId gitlab-comments -Output $output -Configuration Release
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet run --project tests/GitLabCommentsPluginSmoke -- --implementations --package "$output/gitlab-comments"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet run --project tests/GitLabCommentsPluginSmoke -- --research --package "$output/gitlab-comments"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/PluginWorkshopSmoke/trusted-json-generator.ps1
exit $LASTEXITCODE
