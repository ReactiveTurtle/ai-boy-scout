$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1 with your own SessionId.' }
$root = Join-Path (Get-Location) ('artifacts/durable-worktree-guard-fixtures/' + [Guid]::NewGuid().ToString('N'))
dotnet publish tests/PluginCommandsSmoke/Fixture/CommandFixture.csproj -c Release -p:WorktreeGuardExport=true -o (Join-Path $root 'owner')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet publish tests/PluginCommandsSmoke/Fixture/CommandFixture.csproj -c Release -p:WorktreeGuardExport=false -o (Join-Path $root 'caller')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet run --project tests/LaunchProviderRuntimeSmoke -- --durable-worktree-guard (Join-Path $root 'owner') (Join-Path $root 'caller')
exit $LASTEXITCODE
