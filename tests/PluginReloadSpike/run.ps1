param([switch]$RequireUnload)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Run through scripts/invoke-verify.ps1.' }
$root = Join-Path (Get-Location) ('artifacts/plugin-reload-spike/' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root -Force | Out-Null
foreach ($version in @('1.0.0', '1.1.0')) {
    $folder = if ($version -eq '1.0.0') { 'v1' } else { 'v2' }
    $safe = if ($RequireUnload) { 'true' } else { 'false' }
    dotnet publish tests/PluginReloadSpike/Fixture/ReloadablePlugin.csproj -c Release -p:PluginFixtureVersion=$version -p:ExplicitServiceBinding=$safe -p:OwnedJsonMetadata=$safe -o (Join-Path $root $folder)
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
if ($RequireUnload) {
    dotnet run --project tests/PluginReloadSpike/PluginReloadSpike.csproj -c Release -- --require-unload $root
} else {
    dotnet run --project tests/PluginReloadSpike/PluginReloadSpike.csproj -c Release -- $root
}
exit $LASTEXITCODE
