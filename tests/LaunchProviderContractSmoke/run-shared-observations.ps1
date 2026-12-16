param([Parameter(Mandatory = $true)][string]$ProviderSourceDirectory)

$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1 with your own SessionId.' }
$source = [IO.Path]::GetFullPath($ProviderSourceDirectory)
$root = Join-Path (Get-Location) ('artifacts/shared-launch-observation/' + [Guid]::NewGuid().ToString('N'))
$sdk = Join-Path $root 'sdk'
$id = (Get-Content -LiteralPath (Join-Path $source 'plugin.json') -Raw | ConvertFrom-Json).id
if ($id -notmatch '^[a-z][a-z0-9-]{1,63}$') { throw 'Invalid provider package ID.' }
$package = Join-Path $root $id
dotnet build src/Plugins/Shared/ApplicationLaunchRuntime/ApplicationLaunch.Runtime.csproj -c Release
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
New-Item -ItemType Directory -Path $sdk | Out-Null
$runtime = Join-Path (Get-Location) 'src/Plugins/Shared/ApplicationLaunchRuntime/bin/Release/net10.0'
foreach ($file in @('ModuleContracts.dll', 'ModuleContracts.pdb', 'Common.Processes.dll', 'Common.Processes.pdb',
    'ApplicationLaunch.Runtime.dll', 'ApplicationLaunch.Runtime.pdb', 'ApplicationLaunch.Runtime.deps.json')) {
    Copy-Item -LiteralPath (Join-Path $runtime $file) -Destination $sdk
}
& (Join-Path $source 'build.ps1') -TodoGraphSdkDirectory $sdk -TodoGraphSourceDirectory (Get-Location).Path -OutputDirectory $package
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet run --project tests/LaunchProviderContractSmoke -- --observation-admission $package
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet run --project tests/LaunchProviderContractSmoke -- --standalone-observations $package
exit $LASTEXITCODE
