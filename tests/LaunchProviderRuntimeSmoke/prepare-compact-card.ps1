param(
    [Parameter(Mandatory=$true)][string]$Original,
    [Parameter(Mandatory=$true)][string]$Baseline,
    [Parameter(Mandatory=$true)][string]$Output,
    [string]$OldVersion = '1.2.16',
    [string]$NewVersion = '1.2.17',
    [switch]$LaunchAndBuildOnly,
    [switch]$IndicatorPopover
)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
. (Join-Path $PSScriptRoot '../../scripts/todograph-plugin-installation.ps1')
$originalRoot = [IO.Path]::GetFullPath($Original)
$outputRoot = [IO.Path]::GetFullPath($Output)
$installed = [IO.Path]::GetFullPath('artifacts/todo-graph/plugins')
foreach ($directory in @($originalRoot,$outputRoot)) {
    Assert-TodoGraphPlainPluginPath $directory
    if ($directory -eq $installed -or $directory.StartsWith($installed + [IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) { throw 'Installed directories are not preparation inputs/outputs.' }
}
if (Test-Path -LiteralPath $outputRoot) { throw 'Choose a fresh output directory.' }
$oldManifest = Get-Content (Join-Path $originalRoot 'plugin.json') -Raw | ConvertFrom-Json
$manifest = Get-Content 'src/Plugins/Optional/ApplicationLaunch/plugin.json' -Raw | ConvertFrom-Json
if ($oldManifest.id -cne 'application-launch' -or $oldManifest.runtimeMode -cne 'isolated-v1' -or $oldManifest.version -cne $OldVersion -or $manifest.version -cne $NewVersion) { throw 'Original/source package identity or version changed.' }
$tabs = @($oldManifest.contributions | Where-Object slot -eq 'worktree.tab')
if ($IndicatorPopover) {
    $actions = @($oldManifest.contributions | Where-Object slot -ceq 'repository.row-actions')
    if ($actions.Count -ne 1 -or $actions[0].element -cne 'tg-application-launch-summary') { throw 'Unexpected original summary contribution.' }
    $actions[0].slot = 'repository.row-tags'
}
if ($tabs.Count) {
    if ($tabs.Count -ne 1 -or $tabs[0].element -cne 'tg-application-launch') { throw 'Unexpected original tab contract.' }
    $oldManifest.contributions = @($oldManifest.contributions | Where-Object slot -ne 'worktree.tab')
}
$oldManifest.PSObject.Properties.Remove('version'); $manifest.PSObject.Properties.Remove('version')
if (($oldManifest | ConvertTo-Json -Depth 50 -Compress) -cne ($manifest | ConvertTo-Json -Depth 50 -Compress)) { throw 'Only the approved worktree.tab removal and version may change.' }
function Inventory([string]$Root) {
    @(Get-ChildItem -LiteralPath $Root -Recurse -Force | ForEach-Object {
        if (($_.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw 'Package contains a link/reparse point.' }
        if (-not $_.PSIsContainer) { [pscustomobject]@{Path=$_.FullName.Substring($Root.Length + 1).Replace('\','/'); Hash=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash} }
    } | Sort-Object Path)
}
function Inputs {
    $files = @(
        Get-Item 'src/Plugins/Optional/ApplicationLaunch/plugin.json'
        Get-ChildItem 'src/Plugins/Optional/ApplicationLaunch/Web' -File -Recurse
        Get-ChildItem 'src/Plugins/UI' -File -Recurse | Where-Object FullName -NotMatch '[\\/](bin|obj|node_modules)[\\/]'
        Get-ChildItem 'src/ui' -File
        Get-Item 'src/TodoGraph.WebApp/src/app/tokens.scss','src/TodoGraph.WebApp/package-lock.json','scripts/build-plugin-ui.mjs'
    )
    @($files | Sort-Object FullName -Unique | ForEach-Object { [pscustomobject]@{Path=$_.FullName;Hash=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash} })
}
$before = Inputs
$baselineHashes = @{}; foreach ($entry in (Get-Content $Baseline -Raw | ConvertFrom-Json)) { $baselineHashes[$entry.Path] = $entry.Hash }
$newInputs = @($before | Where-Object { -not $baselineHashes.ContainsKey($_.Path) })
$expectedNew = if ($IndicatorPopover) { 2 } else { 0 }
if ($before.Count -ne $baselineHashes.Count + $expectedNew -or $newInputs.Count -ne $expectedNew -or
    @($newInputs | Where-Object { $_.Path -notmatch '[\\/]Web[\\/]indicator-(view|state)\.mjs$' }).Count) { throw 'UI input inventory changed outside the approved patch.' }
foreach ($entry in $before) {
    if ($baselineHashes[$entry.Path] -eq $entry.Hash) { continue }
    $relative = $entry.Path.Substring((Get-Location).Path.Length + 1).Replace('\','/')
    $allowed = $relative -match '^src/Plugins/Optional/ApplicationLaunch/(Web/(summary\.mjs|summary-view\.mjs|summary\.scss|main\.mjs)|plugin\.json)$' -or
        ($IndicatorPopover -and $relative -match '^src/Plugins/Optional/ApplicationLaunch/Web/(summary-state|indicator-view|indicator-state)\.mjs$') -or
        ($LaunchAndBuildOnly -and $relative -ceq 'src/Plugins/Optional/ApplicationLaunch/Web/action-commands.mjs')
    if (-not $allowed) { throw ('Unapproved build input changed: ' + $relative) }
}
$oldFiles = Inventory $originalRoot
if (-not ($oldFiles | Where-Object Path -eq 'ApplicationLaunch.Plugin.dll')) { throw 'Clean original backend is missing.' }
New-Item -ItemType Directory -Path $outputRoot | Out-Null
$target = Join-Path $outputRoot 'application-launch'
Copy-Item -LiteralPath $originalRoot -Destination $target -Recurse
node scripts/build-plugin-ui.mjs $outputRoot --package src/Plugins/Optional/ApplicationLaunch
if ($LASTEXITCODE -ne 0) { throw 'UI build failed; package must not be installed.' }
Copy-Item -LiteralPath 'src/Plugins/Optional/ApplicationLaunch/plugin.json' -Destination (Join-Path $target 'plugin.json')
$after = Inputs
if (($before | ConvertTo-Json -Compress) -cne ($after | ConvertTo-Json -Compress)) { throw 'UI inputs changed while building.' }
if (($oldFiles | ConvertTo-Json -Compress) -cne ((Inventory $originalRoot) | ConvertTo-Json -Compress)) { throw 'Clean original changed while preparing.' }
$nextFiles = Inventory $target
$nextHashes = @{}; foreach ($entry in $nextFiles) { $nextHashes[$entry.Path] = $entry.Hash }
if ($oldFiles.Count -ne $nextFiles.Count) { throw 'Prepared package inventory changed.' }
$changed = @()
foreach ($entry in $oldFiles) {
    if (-not $nextHashes.ContainsKey($entry.Path)) { throw ('Original managed file missing: ' + $entry.Path) }
    if ($nextHashes[$entry.Path] -eq $entry.Hash) { continue }
    if ($entry.Path -notin @('plugin.json','ui/main.js')) { throw ('Non-UI package file changed: ' + $entry.Path) }
    $changed += $entry.Path
}
$before | ConvertTo-Json -Depth 3 | Set-Content (Join-Path $outputRoot 'source-before.json') -Encoding utf8
$after | ConvertTo-Json -Depth 3 | Set-Content (Join-Path $outputRoot 'source-after.json') -Encoding utf8
[pscustomobject]@{Passed=$true;Original=$originalRoot;Package=$target;Version=$NewVersion;ChangedFiles=$changed;BackendByteIdentical=$true;RemovedContribution=$(if ($tabs.Count) { 'worktree.tab/tg-application-launch' } else { $null })} | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $outputRoot 'preparation.json') -Encoding utf8
Write-Host ('PASS UI-only package with approved tab removal. Backend byte-identical; changed files: ' + ($changed -join ', '))
