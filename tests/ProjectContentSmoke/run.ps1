param([string]$PlaywrightModule = $env:PLAYWRIGHT_MODULE, [switch]$NormalChrome)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
if (-not $PlaywrightModule -or -not (Test-Path -LiteralPath $PlaywrightModule -PathType Leaf)) {
    throw 'Pass -PlaywrightModule with an existing local Playwright index.mjs (or set PLAYWRIGHT_MODULE). No dependency is installed automatically.'
}
$env:PLAYWRIGHT_MODULE = (Resolve-Path -LiteralPath $PlaywrightModule).Path
if ($NormalChrome) { $env:PROJECT_CONTENT_CHROME_MODE = 'normal' }
node tests/ProjectContentSmoke/view-model.cjs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
node tests/ProjectPluginsSmoke/view-model.cjs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
npm.cmd run build:todo-graph
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet run --project tests/ProjectContentSmoke -c Release -- --browser
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
