param([string]$Attempt = ('run-' + [Guid]::NewGuid().ToString('N')), [switch]$BrowserOnly, [switch]$NormalChrome, [string]$UiDirectory)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
$root = 'artifacts/pinned-lists-c15e82'
$env:PIN_NORMAL_CHROME = if ($NormalChrome) { 'true' } else { 'false' }
if (-not $BrowserOnly) {
    node tests/PinnedListsSmoke/model.mjs
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    node tests/PinnedListsSmoke/projects.cjs
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    node tests/BackgroundSnapshotsSmoke/catalog-model.mjs
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    npm.cmd run build:todo-graph
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    node tests/PinnedListsSmoke/prepare-isolated.mjs "$root/prepared-$Attempt"
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    $UiDirectory = "$root/prepared-$Attempt"
}
if (-not $UiDirectory) { throw 'BrowserOnly requires a prepared UiDirectory.' }
node tests/PinnedListsSmoke/browser.mjs $UiDirectory "$root/browser-$Attempt"
exit $LASTEXITCODE
