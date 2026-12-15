$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
if (-not $env:PLAYWRIGHT_MODULE) { $env:PLAYWRIGHT_MODULE = Join-Path $env:LOCALAPPDATA 'Temp/opencode/workshop-images-browser-itr048-dc8cee/node_modules/playwright/index.mjs' }
if (-not (Test-Path -LiteralPath $env:PLAYWRIGHT_MODULE -PathType Leaf)) { throw 'Select an existing Playwright module. No dependency is installed.' }
. ./tests/ProjectScreenChromeProbe/process.ps1
$output = Join-Path 'artifacts/project-screen-chrome' ('interception-' + [Guid]::NewGuid().ToString('N'))
Write-Output ('Minimal route comparison: ' + $output)
$record = Invoke-OwnedProbeProcess -Arguments ('tests/ProjectScreenChromeProbe/interception.mjs ' + $output) -Output $output -TimeoutMilliseconds 300000
Get-Content -LiteralPath (Join-Path $output 'probe.stdout.log')
Get-Content -LiteralPath (Join-Path $output 'probe.stderr.log')
if ($record.exitCode -ne 0) { throw ('Chrome route comparison failed, exit=' + $record.exitCode + '; ' + $output) }
