$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
dotnet publish src/Plugins/Optional/ApplicationLaunch/ApplicationLaunch.Plugin.csproj -c Debug -o artifacts/launch-selection-packages-c7a46e/application-launch
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
node scripts/build-plugin-ui.mjs artifacts/launch-selection-packages-c7a46e --package src/Plugins/Optional/ApplicationLaunch
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
foreach ($id in @('selection-proof', 'selection-alternate', 'selection-foreign')) {
    dotnet publish tests/LaunchProviderSelectionSmoke/FixturePlugin/Selection.Plugin.csproj -c Debug "-p:ProofAssemblyName=$id" -o "artifacts/launch-selection-packages-c7a46e/$id"
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
