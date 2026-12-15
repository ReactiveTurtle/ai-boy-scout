param([string]$PlaywrightModule = $env:PLAYWRIGHT_MODULE, [switch]$AutomationChrome)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
if (-not $PlaywrightModule) { $PlaywrightModule = Join-Path $env:LOCALAPPDATA 'Temp/opencode/workshop-images-browser-itr048-dc8cee/node_modules/playwright/index.mjs' }
if (-not (Test-Path -LiteralPath $PlaywrightModule -PathType Leaf)) { throw 'Pass an existing Playwright index.mjs. No installation or other browser fallback is supported.' }
$env:PLAYWRIGHT_MODULE = (Resolve-Path -LiteralPath $PlaywrightModule).Path
$env:PROJECT_CONTENT_CHROME_MODE = if ($AutomationChrome) { 'automation' } else { 'normal' }
$output = 'artifacts/project-screen/' + [Guid]::NewGuid().ToString('N')
function SourceFingerprint {
    $files = @(Get-ChildItem src/Plugins/ProjectScreen -Recurse -File) + @(Get-ChildItem tests/ProjectScreenSmoke -File)
    return ($files | Sort-Object FullName | ForEach-Object { [ordered]@{ path = $_.FullName; hash = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash } } | ConvertTo-Json -Compress)
}
$before = SourceFingerprint
node tests/ProjectScreenSmoke/controller.mjs $output
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& ./scripts/publish-plugins.ps1 -PluginId project-screen -Output ($output + '/packages')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
npm.cmd run build:todo-graph
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet run --project tests/ProjectScreenSmoke -c Release -- $output
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
if ((SourceFingerprint) -cne $before) { throw 'Candidate source/scenario changed during verification. Do not claim this package proves the new source.' }
$before | Set-Content -LiteralPath ($output + '/source-fingerprint.json') -Encoding UTF8
