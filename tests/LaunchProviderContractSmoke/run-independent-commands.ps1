param(
    [Parameter(Mandatory = $true)][string]$ProviderSourceDirectory,
    [Parameter(Mandatory = $true)][string]$LauncherScriptsDirectory,
    [Parameter(Mandatory = $true)][string]$SdkDirectory
)

$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1 with your own SessionId.' }
$source = [IO.Path]::GetFullPath($ProviderSourceDirectory)
$launcher = [IO.Path]::GetFullPath($LauncherScriptsDirectory)
$root = Join-Path (Get-Location) ('artifacts/independent-launch-command/' + [Guid]::NewGuid().ToString('N'))
$package = Join-Path $root 'service-management-launch'
& (Join-Path $source 'build.ps1') -TodoGraphSdkDirectory ([IO.Path]::GetFullPath($SdkDirectory)) -TodoGraphSourceDirectory (Get-Location).Path -OutputDirectory $package
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$control = Join-Path $root 'canonical-control'
dotnet run --file (Join-Path $launcher 'standalone/publish-control.cs') --artifacts-path (Join-Path $root 'bootstrap') -- $control
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$caller = Join-Path $root 'caller'
dotnet publish tests/PluginCommandsSmoke/Fixture/CommandFixture.csproj -c Release -o $caller
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$proof = Join-Path $root 'proof'
dotnet publish tests/LaunchProviderContractSmoke/LaunchProviderContractSmoke.csproj -c Release "-p:LocalLaunchFixtureSource=$launcher" -o $proof
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
# Runtime запускается готовым executable, не через dotnet run с его kill-on-close Job.
& (Join-Path $proof 'LaunchProviderContractSmoke.exe') --independent-commands $package $caller (Join-Path $control 'control.exe') (Join-Path $root 'evidence') $launcher
exit $LASTEXITCODE
