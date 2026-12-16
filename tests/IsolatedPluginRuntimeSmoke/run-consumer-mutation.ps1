$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1 with your own SessionId.' }
$root = Join-Path (Get-Location) ('artifacts/consumer-worktree-mutation/' + [Guid]::NewGuid().ToString('N'))
foreach ($owner in @('owner','consumer')) {
    foreach ($version in @('1.0.0','1.1.0')) {
        $id = if ($owner -eq 'owner') { 'mutation-owner' } else { 'mutation-consumer' }
        $guard = if ($owner -eq 'owner') { 'valid' } else { '' }
        dotnet publish tests/IsolatedPluginRuntimeSmoke/Fixture/RuntimeFixture.csproj -c Release "-p:FixtureVersion=$version" "-p:FixturePluginId=$id" "-p:MutationGuardExport=$guard" -o (Join-Path $root "$owner-$version")
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    }
}
dotnet run --project tests/IsolatedPluginRuntimeSmoke -c Release -- --consumer-mutation $root
exit $LASTEXITCODE
