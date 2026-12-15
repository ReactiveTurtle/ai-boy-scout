param(
    [string]$EnginePackage,
    [Parameter(Mandatory = $true)][string]$ProviderPackage
)

$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1 with your own SessionId.' }
if ($EnginePackage) {
    dotnet run --project tests/LaunchProviderContractSmoke -- --observations $EnginePackage $ProviderPackage
} else {
    dotnet run --project tests/LaunchProviderContractSmoke -- --standalone-observations $ProviderPackage
}
exit $LASTEXITCODE
