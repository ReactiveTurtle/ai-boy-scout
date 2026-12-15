param([string]$Published = 'artifacts/todo-graph')
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
$publishedPath = (Resolve-Path -LiteralPath $Published).Path
$harness = (Resolve-Path -LiteralPath 'tests/TaskAnalystSmoke/bin/Release/net10.0').Path
$stage = Join-Path (Get-Location) ('artifacts/installed-range-canary-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $stage | Out-Null
# Never copy anything into the running installation. This private test stage loads the published
# production DLLs, not potentially newer shared build outputs. --installed-api still demands hashes.
Copy-Item -Path (Join-Path $harness '*') -Destination $stage -Recurse
Get-ChildItem -LiteralPath $publishedPath -Filter '*.dll' -File | Copy-Item -Destination $stage -Force
Write-Host "Private exact-published-byte canary: $stage"
& dotnet (Join-Path $stage 'TaskAnalystSmoke.dll') --range-execution --browser --installed-api $publishedPath
exit $LASTEXITCODE
