$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1 with your own SessionId.' }
$root = Join-Path (Get-Location) ('artifacts/guarded-worktree-removal-binaries/' + [Guid]::NewGuid().ToString('N'))
& ./scripts/publish-plugins.ps1 -PluginId git-worktrees -Output (Join-Path $root 'packages')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet publish tests/IsolatedPluginRuntimeSmoke/Fixture/RuntimeFixture.csproj -c Release '-p:FixtureVersion=1.0.0' '-p:FixturePluginId=mutation-owner' '-p:MutationGuardExport=valid' -o (Join-Path $root 'owner')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet run --project tests/LaunchProviderRuntimeSmoke -c Release -- --guarded-removal (Join-Path $root 'packages/git-worktrees') (Join-Path $root 'owner')
exit $LASTEXITCODE
