$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
if (-not $env:PLAYWRIGHT_MODULE) { $env:PLAYWRIGHT_MODULE = Join-Path $env:LOCALAPPDATA 'Temp/opencode/workshop-images-browser-itr048-dc8cee/node_modules/playwright/index.mjs' }
if (-not (Test-Path -LiteralPath $env:PLAYWRIGHT_MODULE -PathType Leaf)) { throw 'Select an existing Playwright module. No dependency is installed.' }
$output = Join-Path 'artifacts/project-screen-chrome' ([Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $output -Force | Out-Null
& ./tests/ProjectScreenChromeProbe/desktop.ps1 -Output (Join-Path $output 'desktop.json')
. ./tests/ProjectScreenChromeProbe/process.ps1
Write-Output ('Minimal Chrome probe: ' + $output)
$record = Invoke-OwnedProbeProcess -Arguments 'tests/DevelopmentDialogueSmoke/chrome-navigation-probe.mjs --fresh --slow-startup' -Output $output
Get-Content -LiteralPath (Join-Path $output 'probe.stdout.log')
Get-Content -LiteralPath (Join-Path $output 'probe.stderr.log')
if ($record.exitCode -ne 0) { throw ('Minimal Chrome probe failed, exit=' + $record.exitCode + '; ' + $output) }
