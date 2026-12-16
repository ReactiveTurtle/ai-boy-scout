param([Parameter(Mandatory=$true)][string]$ProviderSourceDirectory)
$ErrorActionPreference='Stop'
if(!$env:BOY_SCOUT_VERIFY_SESSION){throw 'Use invoke-verify.ps1 with your own SessionId.'}
$root=Join-Path (Get-Location) ('artifacts/addressed-recovery-binaries/'+[guid]::NewGuid().ToString('N'))
dotnet build src/Modules/Contracts/ModuleContracts.csproj -c Release
if($LASTEXITCODE){exit $LASTEXITCODE}
& (Join-Path $ProviderSourceDirectory 'build.ps1') -TodoGraphSdkDirectory (Resolve-Path 'src/Modules/Contracts/bin/Release/net10.0').Path -TodoGraphSourceDirectory (Get-Location).Path -OutputDirectory (Join-Path $root 'service-management-launch')
if($LASTEXITCODE){exit $LASTEXITCODE}
dotnet publish tests/CommandOnlyLaunchFixture/CommandOnlyLaunchFixture.csproj -c Release -o (Join-Path $root 'fixture')
if($LASTEXITCODE){exit $LASTEXITCODE}
dotnet publish tests/LaunchProviderRuntimeSmoke/LaunchProviderRuntimeSmoke.csproj -c Release -o (Join-Path $root 'proof')
if($LASTEXITCODE){exit $LASTEXITCODE}
& (Join-Path $root 'proof/LaunchProviderRuntimeSmoke.exe') --addressed-recovery (Join-Path $root 'fixture') (Join-Path $root 'service-management-launch')
if($LASTEXITCODE){exit $LASTEXITCODE}
& (Join-Path $root 'proof/LaunchProviderRuntimeSmoke.exe') --legacy-recovery-evidence (Join-Path $root 'service-management-launch')
exit $LASTEXITCODE
