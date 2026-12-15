param(
    [string]$PackagePath = 'artifacts/project-screen/e57f34d8e2ef453aaa0f9778d0d4c0e0/packages/project-screen',
    [string]$PlaywrightModule = $env:PLAYWRIGHT_MODULE,
    [switch]$AutomationChrome
)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
if (-not $PlaywrightModule) { $PlaywrightModule = Join-Path $env:LOCALAPPDATA 'Temp/opencode/workshop-images-browser-itr048-dc8cee/node_modules/playwright/index.mjs' }
if (-not (Test-Path -LiteralPath $PlaywrightModule -PathType Leaf)) { throw 'Pass an existing Playwright module. No dependency is installed.' }
$env:PLAYWRIGHT_MODULE = (Resolve-Path -LiteralPath $PlaywrightModule).Path
$env:PROJECT_CONTENT_CHROME_MODE = if ($AutomationChrome) { 'automation' } else { 'normal' }
$original = (Resolve-Path -LiteralPath $PackagePath).Path
$manifest = [IO.File]::ReadAllText((Join-Path $original 'plugin.json')) | ConvertFrom-Json
if ($manifest.id -cne 'project-screen' -or $manifest.version -cne '1.0.0' -or $manifest.assembly) { throw 'Replay expects the selected prepared UI-only project-screen1.0.0, not another executable package.' }
$bundle = [IO.File]::ReadAllText((Join-Path $original 'ui/main.js'))
if (-not $bundle.Contains('status-badge') -or -not $bundle.Contains('plugin-setting') -or -not $bundle.Contains(':focus-within')) { throw 'Selected package lacks the approved refinements. Do not rebuild it silently.' }
if (-not (Test-Path -LiteralPath 'src/TodoGraph.Api/wwwroot/index.html' -PathType Leaf)) { throw 'Existing host UI is absent; replay never rebuilds it automatically.' }
function TreeFingerprint([string]$Root) {
    $absolute = [IO.Path]::GetFullPath($Root).TrimEnd([IO.Path]::DirectorySeparatorChar)
    return (Get-ChildItem -LiteralPath $absolute -Recurse -File | Sort-Object FullName | ForEach-Object { [ordered]@{ path = $_.FullName.Substring($absolute.Length); sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash } } | ConvertTo-Json -Compress)
}
function ScenarioFingerprint {
    return (@('tests/ProjectScreenSmoke/Program.cs', 'tests/ProjectScreenSmoke/browser.mjs', 'tests/ProjectScreenSmoke/replay.ps1', 'tests/ProjectContentSmoke/chrome.mjs') | ForEach-Object { [ordered]@{ path = $_; sha256 = (Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash } } | ConvertTo-Json -Compress)
}
$before = TreeFingerprint $original
$scenario = ScenarioFingerprint
$output = Join-Path 'artifacts/project-screen' ('replay-' + [Guid]::NewGuid().ToString('N'))
$packages = Join-Path $output 'packages'
New-Item -ItemType Directory -Path $packages -Force | Out-Null
$copy = Join-Path $packages 'project-screen'
Copy-Item -LiteralPath $original -Destination $copy -Recurse
if ((TreeFingerprint $copy) -cne $before) { throw 'Candidate copy fingerprint mismatch.' }
$before | Set-Content -LiteralPath (Join-Path $output 'package-fingerprint.json') -Encoding UTF8
(TreeFingerprint 'src/TodoGraph.Api/wwwroot') | Set-Content -LiteralPath (Join-Path $output 'host-ui-fingerprint.json') -Encoding UTF8
[ordered]@{ original = $original; version = $manifest.version; packageRebuilt = $false; hostUiRebuilt = $false; chromeMode = $env:PROJECT_CONTENT_CHROME_MODE } | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $output 'replay.json') -Encoding UTF8
# Only the private fixture/SDK is compiled. No package publisher/npm/host UI build.
dotnet run --project tests/ProjectScreenSmoke -c Release -- $output
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
if ((TreeFingerprint $original) -cne $before -or (TreeFingerprint $copy) -cne $before -or (ScenarioFingerprint) -cne $scenario) { throw 'Candidate or scenario changed during replay; do not claim a new baseline.' }
$scenario | Set-Content -LiteralPath (Join-Path $output 'scenario-fingerprint.json') -Encoding UTF8
Write-Output ('PASS selected immutable package replay, no package/UI rebuild: ' + $output)
