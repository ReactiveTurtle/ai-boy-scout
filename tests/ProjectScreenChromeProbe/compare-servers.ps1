$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
if (-not $env:PLAYWRIGHT_MODULE) { $env:PLAYWRIGHT_MODULE = Join-Path $env:LOCALAPPDATA 'Temp/opencode/workshop-images-browser-itr048-dc8cee/node_modules/playwright/index.mjs' }
if (-not (Test-Path -LiteralPath $env:PLAYWRIGHT_MODULE -PathType Leaf)) { throw 'Select an existing Playwright module. No dependency is installed.' }
. ./tests/ProjectScreenChromeProbe/process.ps1
dotnet build tests/ProjectScreenChromeProbe/AspNet/AspNetProbe.csproj -c Release
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$output = Join-Path 'artifacts/project-screen-chrome' ('servers-' + [Guid]::NewGuid().ToString('N'))
Write-Output ('Minimal Node/ASP.NET comparison: ' + $output)
$record = Invoke-OwnedProbeProcess -Arguments ('tests/ProjectScreenChromeProbe/interception.mjs ' + $output + ' --servers') -Output $output -TimeoutMilliseconds 300000
Get-Content -LiteralPath (Join-Path $output 'probe.stdout.log')
Get-Content -LiteralPath (Join-Path $output 'probe.stderr.log')
if ($record.exitCode -ne 0) { throw ('Node/ASP.NET comparison failed, exit=' + $record.exitCode + '; ' + $output) }
