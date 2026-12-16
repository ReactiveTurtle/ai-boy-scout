$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
$root = Join-Path (Get-Location) ('artifacts/membership-imports/' + [Guid]::NewGuid().ToString('N'))
foreach ($case in @(@{Folder='v1'; Version='1.0.0'}, @{Folder='v2'; Version='1.1.0'})) {
    dotnet publish tests/IsolatedPluginRuntimeSmoke/Fixture/RuntimeFixture.csproj -c Release `
        "-p:FixtureVersion=$($case.Version)" '-p:FixturePluginId=isolated-proof' `
        -o (Join-Path $root $case.Folder)
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
dotnet run --project tests/IsolatedPluginRuntimeSmoke -c Release -- --membership-imports $root
exit $LASTEXITCODE
