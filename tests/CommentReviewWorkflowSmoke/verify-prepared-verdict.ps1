param(
    [Parameter(Mandatory = $true)][string]$PlaywrightModule,
    [string]$PackageDirectory = 'artifacts/remarks-ui/prepared/git-changes-1.0.2-verdict-6cf21a'
)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Run through scripts/invoke-verify.ps1 with your SessionId.' }
if (Test-Path -LiteralPath $PackageDirectory) { throw 'Prepared immutable package already exists; choose another output, do not overwrite it.' }
if (-not (Test-Path -LiteralPath $PlaywrightModule -PathType Leaf)) { throw 'Pass an existing Playwright module.' }

node tests/CommentReviewWorkflowSmoke/dialogue-state-test.mjs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
npm.cmd run build:todo-graph
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet publish src/Plugins/GitChanges/GitChanges.Plugin.csproj -c Debug -o artifacts/plugins-development/git-changes
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Copy-Item -LiteralPath src/Plugins/GitChanges/plugin.json -Destination artifacts/plugins-development/git-changes/plugin.json
node scripts/build-plugin-ui.mjs artifacts/plugins-development --package src/Plugins/GitChanges
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet run --project tests/CommentReviewWorkflowSmoke -- --browser --unified --playwright-module $PlaywrightModule
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

# Snapshot exactly the package exercised above while the shared verify lock is
# still held. This is preparation only: never write into the installed catalog.
New-Item -ItemType Directory -Path (Split-Path $PackageDirectory) -Force | Out-Null
Copy-Item -LiteralPath artifacts/plugins-development/git-changes -Destination $PackageDirectory -Recurse
Write-Host "Prepared verified package (not installed): $PackageDirectory"
