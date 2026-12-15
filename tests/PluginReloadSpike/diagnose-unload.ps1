$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Run through scripts/invoke-verify.ps1.' }
$root = Join-Path (Get-Location) ('artifacts/plugin-reload-spike/' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root -Force | Out-Null
dotnet publish tests/PluginReloadSpike/Fixture/ReloadablePlugin.csproj -c Release -p:PluginFixtureVersion=1.0.0 -p:ExplicitServiceBinding=false -p:OwnedJsonMetadata=false -o (Join-Path $root 'v1')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet publish tests/PluginReloadSpike/Fixture/ReloadablePlugin.csproj -c Release -p:PluginFixtureVersion=1.0.0 -p:ExplicitServiceBinding=true -p:OwnedJsonMetadata=false -o (Join-Path $root 'v1-explicit')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet publish tests/PluginReloadSpike/Fixture/ReloadablePlugin.csproj -c Release -p:PluginFixtureVersion=1.0.0 -p:ExplicitServiceBinding=true -p:OwnedJsonMetadata=true -o (Join-Path $root 'v1-owned-json')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet run --project tests/PluginReloadSpike/PluginReloadSpike.csproj -c Release -- --diagnose-unload $root
exit $LASTEXITCODE
