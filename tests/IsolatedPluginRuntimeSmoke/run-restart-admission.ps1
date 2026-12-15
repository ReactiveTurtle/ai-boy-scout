param([Parameter(Mandatory=$true)][string]$Output)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
$root = [IO.Path]::GetFullPath($Output)
if (Test-Path -LiteralPath $root) { throw 'Use a new fixture output.' }
foreach ($case in @(@{Folder='engine-v1';Id='engine-proof';Launch='engine'},@{Folder='provider';Id='provider-proof';Launch='provider'})) {
    & dotnet publish tests/IsolatedPluginRuntimeSmoke/Fixture/RuntimeFixture.csproj -c Release -p:FixtureVersion=1.0.0 "-p:FixturePluginId=$($case.Id)" "-p:LaunchExport=$($case.Launch)" -o (Join-Path $root $case.Folder)
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
& dotnet run --project tests/IsolatedPluginRuntimeSmoke -c Release -- --restart-admission $root
exit $LASTEXITCODE
