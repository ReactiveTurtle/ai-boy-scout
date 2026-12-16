param([Parameter(Mandatory=$true)][string]$ApplicationPackage,
    [string]$Output = ('artifacts/restart-root-packages/' + [guid]::NewGuid().ToString('N')))
$ErrorActionPreference='Stop'
if (!$env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
if (Test-Path -LiteralPath $Output) { throw 'Choose a new owned output.' }
$package=[IO.Path]::GetFullPath($ApplicationPackage)
if (!(Test-Path -LiteralPath (Join-Path $package 'ApplicationLaunch.Plugin.dll'))) { throw 'Supply a verified managed application-launch fixture package; never the installed catalog.' }
$env:APPLICATION_LAUNCH_UI_PACKAGE=$package
$env:LAUNCH_RUNTIME_PROVIDER_PACKAGE=[IO.Path]::GetFullPath((Join-Path $Output 'provider'))
dotnet publish tests/LaunchProviderRuntimeSmoke/FixturePlugin -c Release -o $env:LAUNCH_RUNTIME_PROVIDER_PACKAGE
if ($LASTEXITCODE) { exit $LASTEXITCODE }
dotnet run --project tests/LaunchProviderRuntimeSmoke -c Release -- --restart-root-admission
exit $LASTEXITCODE
