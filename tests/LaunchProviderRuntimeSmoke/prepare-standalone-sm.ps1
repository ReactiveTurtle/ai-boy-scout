param(
    [Parameter(Mandatory=$true)][string]$Output,
    [string]$Source = 'C:/projects/service-management/.todograph/plugins/service-management-launch'
)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
$root = [IO.Path]::GetFullPath($Output)
if (Test-Path -LiteralPath $root) { throw 'Use a new external preparation root.' }
$sdk = Join-Path $root 'sdk'
& dotnet publish src/Plugins/Shared/ApplicationLaunchRuntime/ApplicationLaunch.Runtime.csproj -c Release -o $sdk
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$package = Join-Path $root 'service-management-launch'
& (Join-Path $Source 'build.ps1') -TodoGraphSdkDirectory $sdk -TodoGraphSourceDirectory (Get-Location).Path -OutputDirectory $package
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$manifest = Get-Content -LiteralPath (Join-Path $package 'plugin.json') -Raw | ConvertFrom-Json
if ($manifest.id -cne 'service-management-launch' -or $manifest.version -cne '2.0.0' -or
    $manifest.runtimeMode -cne 'isolated-v1' -or $manifest.dependencies.Count -ne 0 -or
    $manifest.exports.Count -ne 2 -or 'application-launch-engine' -cnotin $manifest.exports -or
    'application-launch-provider' -cnotin $manifest.exports) { throw 'Unexpected standalone package contract.' }
foreach ($file in @('TravelLine.ServiceManagement.TodoGraphLaunch.dll', 'ApplicationLaunch.Runtime.dll', 'Common.Processes.dll', 'ServiceManagement.LocalLaunch.Read.dll', 'ui/main.js', 'THIRD-PARTY-NOTICES.md')) {
    if (-not (Test-Path -LiteralPath (Join-Path $package $file) -PathType Leaf)) { throw ('Missing standalone file: '+$file) }
}
Write-Host "PASS prepared standalone package inventory: $package. This is compile/package evidence, not runtime or installation proof."
