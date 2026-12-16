$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1 with your own SessionId.' }
$root = Join-Path (Get-Location) ('artifacts/command-launch-catalog-binaries/' + [Guid]::NewGuid().ToString('N'))
dotnet publish tests/CommandOnlyLaunchFixture/CommandOnlyLaunchFixture.csproj -c Release -o (Join-Path $root 'owner')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet publish tests/PluginCommandsSmoke/Fixture/CommandFixture.csproj -c Release -p:WorktreeGuardExport=false -o (Join-Path $root 'caller')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet run --project tests/LaunchProviderRuntimeSmoke -c Release -- --command-catalog (Join-Path $root 'owner') (Join-Path $root 'caller')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
foreach ($proof in Get-ChildItem -LiteralPath $root -Directory -Filter 'proof-*') {
    powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/LaunchProviderRuntimeSmoke/command-catalog-metadata.ps1 -Cases (Join-Path $proof.FullName 'cases') -OwnerPackage (Join-Path $root 'owner')
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
dotnet run --project tests/LaunchProviderRuntimeSmoke -c Release -- --command-catalog-compatibility
exit $LASTEXITCODE
