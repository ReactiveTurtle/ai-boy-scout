param(
    [Parameter(Mandatory = $true)][string]$Output,
    [string]$BaseCatalog,
    [string]$GitChangesPackage,
    [switch]$Native
)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1 with your own SessionId.' }
if (Test-Path -LiteralPath $Output) { throw 'Select a NEW output directory.' }
if ($Native -and (-not $BaseCatalog -or -not $GitChangesPackage)) { throw 'Native checks require an explicit clean BaseCatalog and GitChangesPackage.' }
$env:PLAYWRIGHT_MODULE = if ($env:PLAYWRIGHT_MODULE) { $env:PLAYWRIGHT_MODULE } else { Join-Path $env:LOCALAPPDATA 'Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs' }
foreach ($test in @('tests/GitLabCommentsPluginSmoke/comment-relevance-test.mjs', 'tests/RemarksPluginSmoke/model-test.mjs', 'tests/RemarksPluginSmoke/discovery-test.mjs', 'tests/CommentReviewWorkflowSmoke/source-contract-test.mjs')) {
    & node $test
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
& node tests/RemarksPluginSmoke/browser.mjs (Join-Path $Output 'consumer')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& node tests/RemarksPluginSmoke/local-chat-browser.mjs (Join-Path $Output 'local-chat')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
if ($Native) {
    $packages = Join-Path $Output 'packages'
    foreach ($id in @('remarks', 'gitlab-comments')) {
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/publish-plugins.ps1 -PluginId $id -Output $packages -Configuration Release
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    }
    foreach ($directory in Get-ChildItem -LiteralPath $BaseCatalog -Directory) {
        if ($directory.Name -notin @('remarks', 'gitlab-comments', 'git-changes')) {
            Copy-Item -LiteralPath $directory.FullName -Destination $packages -Recurse
        }
    }
    Copy-Item -LiteralPath $GitChangesPackage -Destination (Join-Path $packages 'git-changes') -Recurse
    & dotnet run --project tests/CommentReviewWorkflowSmoke -- --plugin-catalog $packages --browser --unified-only
    exit $LASTEXITCODE
}
