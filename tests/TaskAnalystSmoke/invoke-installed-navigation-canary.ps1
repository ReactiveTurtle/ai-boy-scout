param([string]$Published = 'artifacts/todo-graph')
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
$publishedPath = (Resolve-Path -LiteralPath $Published).Path
$harness = (Resolve-Path -LiteralPath 'tests/TaskAnalystSmoke/bin/Release/net10.0').Path
$stage = Join-Path (Get-Location) ('artifacts/installed-navigation-canary-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stage | Out-Null
Copy-Item -Path (Join-Path $harness '*') -Destination $stage -Recurse
Get-ChildItem -LiteralPath $publishedPath -Filter '*.dll' -File | Copy-Item -Destination $stage -Force
Write-Host "Private exact-published-byte navigation canary: $stage"
$env:TODOGRAPH_SMOKE_UI = Join-Path $publishedPath 'wwwroot'
& dotnet (Join-Path $stage 'TaskAnalystSmoke.dll') --navigation --browser --installed-api $publishedPath
exit $LASTEXITCODE
