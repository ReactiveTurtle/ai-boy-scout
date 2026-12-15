param([Parameter(Mandatory = $true)][string]$Package, [switch]$Browser)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
$env:WORKTREE_REMOVAL_TEST_PACKAGE = [IO.Path]::GetFullPath($Package)
dotnet run --project tests/WorktreeRemovalQueueSmoke -- --permanent-only
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet run --project tests/WorktreeRemovalQueueSmoke -- --path-guards-only
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet run --project tests/WorktreeRemovalQueueSmoke -- --archive-removal-only --nested-layout
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
if ($Browser) {
    $env:PROJECT_CONTENT_CHROME_MODE = 'normal'
    $env:PLAYWRIGHT_MODULE = Join-Path $env:LOCALAPPDATA 'npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs'
    dotnet run --project tests/WorktreeRemovalQueueSmoke -- --permanent-only --browser
}
exit $LASTEXITCODE
