param(
    [Parameter(Mandatory = $true)][string]$PlaywrightModule,
    [string]$PackageRoot = 'artifacts/remarks-ui/prepared/reply-after-correction-1.0.3-6cf21a'
)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Run through scripts/invoke-verify.ps1 with your SessionId.' }
if (-not (Test-Path -LiteralPath $PlaywrightModule -PathType Leaf)) { throw 'Pass an existing Playwright module.' }
$package = Join-Path $PackageRoot 'git-changes'
if (Test-Path -LiteralPath $package) { throw 'Choose a new clean immutable package output.' }
& ./scripts/publish-plugins.ps1 -PluginId git-changes -Output $PackageRoot -Configuration Release
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
node tests/CommentReviewWorkflowSmoke/dialogue-state-test.mjs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
npm.cmd run build:todo-graph
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet run --project tests/CommentReviewWorkflowSmoke -- --browser --unified --git-changes-package $package --playwright-module $PlaywrightModule
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Write-Host "PASS prepared git-changes reply-after-correction package: $package (not installed)."
