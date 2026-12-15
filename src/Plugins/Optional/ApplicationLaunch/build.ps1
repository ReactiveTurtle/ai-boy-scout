param(
    [string]$Output = 'artifacts/application-launch-ui-package-c7a46e',
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release'
)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Run from the repository root through scripts/invoke-verify.ps1.' }
$package = Join-Path $Output 'application-launch'
dotnet publish src/Plugins/Optional/ApplicationLaunch/ApplicationLaunch.Plugin.csproj -c $Configuration -o $package
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
node scripts/build-plugin-ui.mjs $Output --package src/Plugins/Optional/ApplicationLaunch
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Copy-Item -LiteralPath src/Plugins/THIRD-PARTY-NOTICES.md -Destination $package -Force
$licenses = Join-Path $package 'licenses'
New-Item -ItemType Directory -Path $licenses -Force | Out-Null
foreach ($dependency in @('lit', 'lit-element', 'lit-html', '@lit/reactive-element', '@floating-ui/dom', '@floating-ui/core', '@floating-ui/utils')) {
    $folder = Join-Path src/TodoGraph.WebApp/node_modules $dependency
    foreach ($license in Get-ChildItem -LiteralPath $folder -File | Where-Object { $_.Name -match '^(LICENSE|LICENCE|COPYING)' }) {
        Copy-Item -LiteralPath $license.FullName -Destination (Join-Path $licenses (($dependency -replace '[/@]', '_') + '-' + $license.Name)) -Force
    }
}
Write-Host "Prepared application-launch package only: $package. Not installed or enabled."
