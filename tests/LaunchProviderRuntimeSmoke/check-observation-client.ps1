$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }

$files = @(
    'tests/LaunchProviderRuntimeSmoke/chrome-software-probe.mjs',
    'tests/LaunchProviderRuntimeSmoke/observations-browser.mjs',
    'tests/LaunchProviderRuntimeSmoke/summary-actions-browser.mjs',
    'tests/LaunchProviderRuntimeSmoke/summary-browser.mjs'
    'src/Plugins/Optional/ApplicationLaunch/Web/compact-summary.mjs'
    'src/Plugins/Optional/ApplicationLaunch/Web/summary-view.mjs'
    'src/Plugins/Optional/ApplicationLaunch/Web/summary.mjs'
    'src/Plugins/Optional/ApplicationLaunch/Web/observation-view.mjs'
)
foreach ($file in $files) {
    node --check $file
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
$parseErrors = $null
[void][System.Management.Automation.Language.Parser]::ParseFile(
    (Join-Path $PWD 'tests/LaunchProviderRuntimeSmoke/run-summary.ps1'),
    [ref]$null,
    [ref]$parseErrors)
if ($parseErrors.Count) { $parseErrors; exit 1 }

node --test tests/LaunchProviderRuntimeSmoke/observations.test.mjs tests/LaunchProviderRuntimeSmoke/compact-summary.test.mjs
exit $LASTEXITCODE
