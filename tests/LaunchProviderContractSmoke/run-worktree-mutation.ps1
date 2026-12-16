param([Parameter(Mandatory = $true)][string]$LauncherScriptsDirectory)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1 with your own SessionId.' }
$launcher = [IO.Path]::GetFullPath($LauncherScriptsDirectory)
$root = [IO.Path]::GetFullPath((Join-Path (Get-Location) ('artifacts/canonical-worktree-mutation/' + [Guid]::NewGuid().ToString('N'))))
$library = Join-Path $launcher 'library/ServiceManagement.LocalLaunch.Read.csproj'
dotnet restore $library --locked-mode
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet build $library --no-restore -c Release
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$proof = Join-Path $root 'proof'
dotnet publish (Join-Path $launcher 'checks/verify-worktree-mutation.cs') --artifacts-path (Join-Path $root 'bootstrap') -o $proof --nologo
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& (Join-Path $proof 'verify-worktree-mutation.exe') (Join-Path $root 'evidence') --managed
exit $LASTEXITCODE
