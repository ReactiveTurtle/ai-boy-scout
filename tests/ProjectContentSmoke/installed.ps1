param(
    [Parameter(Mandatory = $true)][Guid]$ProjectId,
    [string]$PlaywrightModule = $env:PLAYWRIGHT_MODULE
)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
if (-not $PlaywrightModule) {
    $PlaywrightModule = Join-Path $env:LOCALAPPDATA 'Temp/opencode/workshop-images-browser-itr048-dc8cee/node_modules/playwright/index.mjs'
}
if (-not (Test-Path -LiteralPath $PlaywrightModule -PathType Leaf)) { throw 'Pass an existing Playwright index.mjs with -PlaywrightModule.' }
$env:PLAYWRIGHT_MODULE = (Resolve-Path -LiteralPath $PlaywrightModule).Path
$env:PROJECT_CONTENT_CHROME_MODE = 'normal'
node tests/ProjectContentSmoke/installed.mjs $ProjectId.ToString()
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
