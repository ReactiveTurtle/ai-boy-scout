$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
& (Join-Path $PSScriptRoot 'installation.ps1')
$root = Join-Path (Get-Location) ('artifacts/plugin-discovery/' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root -Force | Out-Null
dotnet publish tests/PluginDiscoverySmoke/Fixture/DiscoveryFixture.csproj -c Release -o (Join-Path $root 'fixture')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet run --project tests/PluginDiscoverySmoke/PluginDiscoverySmoke.csproj -c Release -- (Join-Path $root 'fixture') (Join-Path $root 'scenario')
exit $LASTEXITCODE
