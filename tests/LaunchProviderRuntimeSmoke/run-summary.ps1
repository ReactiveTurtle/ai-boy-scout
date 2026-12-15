param([Parameter(Mandatory = $true)][string]$PackageOutput, [switch]$Replay, [switch]$Actions, [string]$ObservationPackage, [ValidateSet('playwright', 'normal')][string]$ChromeMode = 'playwright', [switch]$DisableGpu)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
if (-not $Replay) {
if (Test-Path -LiteralPath $PackageOutput) { throw 'Choose a new immutable package output.' }
node --test tests/LaunchProviderRuntimeSmoke/summary-state.test.mjs tests/LaunchProviderRuntimeSmoke/component-commands.test.mjs tests/LaunchProviderRuntimeSmoke/intent-sync.test.mjs tests/LaunchProviderRuntimeSmoke/action-commands.test.mjs tests/LaunchProviderRuntimeSmoke/observations.test.mjs tests/LaunchProviderRuntimeSmoke/compact-summary.test.mjs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& ./src/Plugins/Optional/ApplicationLaunch/build.ps1 -Output $PackageOutput -Configuration Release
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
dotnet publish tests/LaunchProviderRuntimeSmoke/FixturePlugin -c Release -o (Join-Path $PackageOutput 'provider')
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
& ./scripts/publish-plugins.ps1 -PluginId git-worktrees -Output (Join-Path $PackageOutput 'catalog') -Configuration Release
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
$env:APPLICATION_LAUNCH_UI_PACKAGE = Join-Path $PackageOutput 'application-launch'
$env:LAUNCH_RUNTIME_PROVIDER_PACKAGE = Join-Path $PackageOutput 'provider'
$env:WORKTREE_CATALOG_PACKAGE = Join-Path $PackageOutput 'catalog/git-worktrees'
if (-not $env:PLAYWRIGHT_MODULE) { $env:PLAYWRIGHT_MODULE = 'C:/Users/denis.aktuganov/AppData/Local/npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs' }
if (-not (Test-Path -LiteralPath $env:PLAYWRIGHT_MODULE)) { throw 'Set PLAYWRIGHT_MODULE to an existing Playwright installation.' }
$env:PROJECT_CONTENT_CHROME_MODE = $ChromeMode
$env:LAUNCH_UI_DISABLE_GPU = if ($DisableGpu) { '1' } else { '0' }
if ($ObservationPackage) { $env:LAUNCH_OBSERVATION_PACKAGE = $ObservationPackage; dotnet run --project tests/LaunchProviderRuntimeSmoke -- --observations-browser }
elseif ($Actions) { dotnet run --project tests/LaunchProviderRuntimeSmoke -- --summary-actions-browser }
else { dotnet run --project tests/LaunchProviderRuntimeSmoke -- --summary-browser }
exit $LASTEXITCODE
