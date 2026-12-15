$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
$root = Join-Path (Get-Location) ('artifacts/tasks-plugin/commands-' + [Guid]::NewGuid().ToString('N'))
dotnet publish tests/PluginCommandsSmoke/Fixture/CommandFixture.csproj -c Release -o (Join-Path $root 'fixture')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet run --project tests/PluginCommandsSmoke/PluginCommandsSmoke.csproj -c Release -- (Join-Path $root 'fixture') (Join-Path $root 'scenario')
exit $LASTEXITCODE
