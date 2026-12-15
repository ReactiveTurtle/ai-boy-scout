param(
    [string]$Output = ('artifacts/plugins-prepared/' + [Guid]::NewGuid().ToString('N')),
    [string]$Configuration = 'Release',
    [ValidatePattern('^[a-z][a-z0-9-]{1,63}$')][string]$PluginId
)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1 or the standard update command.' }
$outputRoot = [IO.Path]::GetFullPath($Output)
$installed = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../artifacts/todo-graph/plugins'))
if ($outputRoot -eq $installed -or $outputRoot.StartsWith($installed + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Independent builds must not target the installed plugin catalog. Use a new package output directory, then the scoped updater.'
}
$manifests = @(Get-ChildItem -Path 'src/Plugins/*/plugin.json')
if ($PluginId) {
    $manifests = @($manifests | Where-Object { ([IO.File]::ReadAllText($_.FullName) | ConvertFrom-Json).id -ceq $PluginId })
    if ($manifests.Count -ne 1) { throw 'Select exactly one existing bundled source PluginId.' }
    . (Join-Path $PSScriptRoot 'todograph-plugin-installation.ps1')
    Assert-TodoGraphPlainPluginPath $outputRoot
    $target = Join-Path $outputRoot $PluginId
    if (Test-Path -LiteralPath $target) { throw 'Independent package output must be absent; stale build files cannot define the managed baseline.' }
    node scripts/build-plugin-ui.mjs $Output --package $manifests[0].DirectoryName
} else {
    node scripts/build-plugin-ui.mjs $Output
}
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
foreach ($manifestFile in $manifests) {
    $manifest = Get-Content -LiteralPath $manifestFile.FullName -Raw | ConvertFrom-Json
    $project = @(Get-ChildItem -LiteralPath $manifestFile.DirectoryName -Filter '*.csproj')
    $target = Join-Path $Output $manifest.id
    # A UI-only package is identified by its manifest too; it does not need a dummy
    # .csproj or executable backend. Never special-case a particular plugin ID here.
    if ($manifest.assembly) {
        if ($project.Count -ne 1) { throw "Expected one backend project for $($manifest.id)." }
        dotnet publish $project[0].FullName -c $Configuration -o $target
        if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    }
    New-Item -ItemType Directory -Path $target -Force | Out-Null
    Copy-Item -LiteralPath $manifestFile.FullName -Destination (Join-Path $target 'plugin.json') -Force
    Copy-Item -LiteralPath 'src/Plugins/THIRD-PARTY-NOTICES.md' -Destination $target -Force
    $licenses = Join-Path $target 'licenses'
    New-Item -ItemType Directory -Path $licenses -Force | Out-Null
    foreach ($dependency in @('lit', 'lit-element', 'lit-html', '@lit/reactive-element', '@floating-ui/dom', '@floating-ui/core', '@floating-ui/utils', 'diff', 'lowlight', 'highlight.js', 'devlop', 'marked')) {
        $package = Join-Path 'src/TodoGraph.WebApp/node_modules' $dependency
        foreach ($license in Get-ChildItem -LiteralPath $package -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -match '^(LICENSE|LICENCE|COPYING)' }) {
            Copy-Item -LiteralPath $license.FullName -Destination (Join-Path $licenses (($dependency -replace '[/@]', '_') + '-' + $license.Name)) -Force
        }
    }
}
