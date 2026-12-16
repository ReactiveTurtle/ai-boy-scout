$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1 with your own SessionId.' }
$root = Join-Path (Get-Location) ('artifacts/isolated-worktree-mutation/' + [Guid]::NewGuid().ToString('N'))
foreach ($mode in @('valid','missing','singleton','keyed','duplicate','wrong-id','wrong-contract','v2')) {
    $registration = if ($mode -eq 'v2') { 'valid' } else { $mode }
    $version = if ($mode -eq 'v2') { '1.1.0' } else { '1.0.0' }
    dotnet publish tests/IsolatedPluginRuntimeSmoke/Fixture/RuntimeFixture.csproj -c Release "-p:FixtureVersion=$version" '-p:FixturePluginId=mutation-owner' "-p:MutationGuardExport=$registration" -o (Join-Path $root $mode)
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
dotnet run --project tests/IsolatedPluginRuntimeSmoke -c Release -- --mutation-guards $root
exit $LASTEXITCODE
