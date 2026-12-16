param([Parameter(Mandatory = $true)][string]$LauncherScriptsDirectory)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1 with your own SessionId.' }
$launcher = [IO.Path]::GetFullPath($LauncherScriptsDirectory)
$root = [IO.Path]::GetFullPath((Join-Path (Get-Location) ('artifacts/managed-build-activity-regression/' + [Guid]::NewGuid().ToString('N'))))
$proof = Join-Path $root 'proof'
dotnet publish (Join-Path $launcher 'checks/verify-ui-build.cs') --artifacts-path (Join-Path $root 'bootstrap') -o $proof --nologo
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& (Join-Path $proof 'verify-ui-build.exe') (Join-Path $root 'evidence') --managed
exit $LASTEXITCODE
