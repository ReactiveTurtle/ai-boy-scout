if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1 with your own SessionId.' }
$ErrorActionPreference = 'Stop'
$output = Join-Path (Get-Location) ('artifacts/public-command-admission-fixture/' + [Guid]::NewGuid().ToString('N'))
dotnet publish tests/PluginCommandsSmoke/Fixture/CommandFixture.csproj -c Release -o $output
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet run --project tests/LaunchProviderRuntimeSmoke -- --public-command-admission $output
exit $LASTEXITCODE
