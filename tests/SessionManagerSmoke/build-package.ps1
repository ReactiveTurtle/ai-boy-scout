param([string]$Output = 'artifacts/session-manager-package')
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
node scripts/build-plugin-ui.mjs $Output --package src/Plugins/Optional/SessionManager
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$target = Join-Path $Output 'session-manager'
dotnet publish src/Plugins/Optional/SessionManager/SessionManager.Plugin.csproj -c Debug -o $target
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
Copy-Item src/Plugins/Optional/SessionManager/plugin.json $target
Copy-Item src/Plugins/Optional/SessionManager/README.md $target
Copy-Item src/Plugins/THIRD-PARTY-NOTICES.md $target
$licenses = Join-Path $target 'licenses'
New-Item -ItemType Directory -Path $licenses -Force | Out-Null
foreach ($dependency in @('lit', 'lit-element', 'lit-html', '@lit/reactive-element', 'marked')) {
    $package = Join-Path 'src/TodoGraph.WebApp/node_modules' $dependency
    foreach ($license in Get-ChildItem -LiteralPath $package -File | Where-Object { $_.Name -match '^(LICENSE|LICENCE|COPYING)' }) {
        Copy-Item -LiteralPath $license.FullName -Destination (Join-Path $licenses (($dependency -replace '[/@]', '_') + '-' + $license.Name)) -Force
    }
}
