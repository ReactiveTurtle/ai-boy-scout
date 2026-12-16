param([Parameter(Mandatory = $true)][string]$LauncherScriptsDirectory)

$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1 with your own SessionId.' }
$launcher = [IO.Path]::GetFullPath($LauncherScriptsDirectory)
$root = [IO.Path]::GetFullPath((Join-Path (Get-Location) ('artifacts/independent-ui-build/' + [Guid]::NewGuid().ToString('N'))))
$library = Join-Path $launcher 'library/ServiceManagement.LocalLaunch.Read.csproj'
dotnet restore $library --locked-mode
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet build $library --no-restore -c Release
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet format whitespace $library --verify-no-changes --no-restore --include (Join-Path $launcher 'runtime/LocalLaunch.cs') (Join-Path $launcher 'runtime/LocalLaunch.Control.cs')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$proof = Join-Path $root 'proof'
dotnet publish (Join-Path $launcher 'checks/verify-independent-build.cs') --artifacts-path (Join-Path $root 'bootstrap') -o $proof --nologo
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
# Прямой exe не вносит SDK kill-on-close Job в native runtime проверку.
& (Join-Path $proof 'verify-independent-build.exe') (Join-Path $root 'evidence') --managed
exit $LASTEXITCODE
