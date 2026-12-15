$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
$root = Join-Path (Get-Location) ('artifacts/plugin-import-snapshots/' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root -Force | Out-Null
dotnet publish tests/PluginImportSnapshotsSmoke/Fixture/ImportFixture.csproj -c Release -o (Join-Path $root 'fixture')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet build src/AppHost/AppHost.csproj -c Release
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet run --project tests/PluginImportSnapshotsSmoke/PluginImportSnapshotsSmoke.csproj -c Release -- $root
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& (Join-Path $PSScriptRoot 'updater-contract.ps1')
exit $LASTEXITCODE
