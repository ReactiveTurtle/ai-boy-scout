param([Parameter(Mandatory=$true)][string]$Package)
$ErrorActionPreference='Stop'
if(!$env:BOY_SCOUT_VERIFY_SESSION){throw 'Use invoke-verify'}
$env:APPLICATION_LAUNCH_UI_PACKAGE=(Resolve-Path $Package).Path
$env:LAUNCH_RUNTIME_PROVIDER_PACKAGE=Join-Path $env:LOCALAPPDATA ('Temp/opencode/indicators-'+[guid]::NewGuid().ToString('N'))
dotnet publish tests/LaunchProviderRuntimeSmoke/FixturePlugin -c Release -o $env:LAUNCH_RUNTIME_PROVIDER_PACKAGE -v:q
if($LASTEXITCODE){exit $LASTEXITCODE}
dotnet run --project tests/LaunchProviderRuntimeSmoke -- --fast-indicators
exit $LASTEXITCODE
