param(
    [Parameter(Mandatory=$true)][string]$Original,
    [Parameter(Mandatory=$true)][string]$Output,
    [string]$OldVersion = '2.3.1',
    [string]$NewVersion = '2.3.2',
    [switch]$RestoredCard,
    [switch]$ChangedFilesChip,
    [switch]$PinnedToggle,
    [string]$SourceBaseline,
    [string]$ExpectedReleasedAt
)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
. (Join-Path $PSScriptRoot '../../scripts/todograph-plugin-installation.ps1')
$originalRoot = [IO.Path]::GetFullPath($Original)
$outputRoot = [IO.Path]::GetFullPath($Output)
$installed = [IO.Path]::GetFullPath('artifacts/todo-graph/plugins')
foreach ($directory in @($originalRoot,$outputRoot)) {
    Assert-TodoGraphPlainPluginPath $directory
    if ($directory -eq $installed -or $directory.StartsWith($installed + [IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) { throw 'Installed directories are not package preparation inputs/outputs.' }
}
if (Test-Path -LiteralPath $outputRoot) { throw 'Choose a fresh output directory.' }
$oldManifest = Get-Content (Join-Path $originalRoot 'plugin.json') -Raw | ConvertFrom-Json
$manifest = Get-Content 'src/Plugins/GitWorktrees/plugin.json' -Raw | ConvertFrom-Json
if ($oldManifest.id -cne 'git-worktrees' -or $oldManifest.runtimeMode -cne 'isolated-v1' -or $oldManifest.version -cne $OldVersion -or $manifest.version -cne $NewVersion) { throw 'Original/source package identity or version changed.' }
if ($PinnedToggle) {
    Assert-TodoGraphReleaseMetadata $oldManifest
    Assert-TodoGraphReleaseMetadata $manifest
    if (-not $ExpectedReleasedAt -or $manifest.releasedAt -cne $ExpectedReleasedAt -or
        [DateTimeOffset]::Parse($manifest.releasedAt) -le [DateTimeOffset]::Parse($oldManifest.releasedAt)) { throw 'Pin UI release requires its own explicit newer release date.' }
    $oldManifest.PSObject.Properties.Remove('releasedAt'); $manifest.PSObject.Properties.Remove('releasedAt')
}
$oldManifest.PSObject.Properties.Remove('version'); $manifest.PSObject.Properties.Remove('version')
if (($oldManifest | ConvertTo-Json -Depth 50 -Compress) -cne ($manifest | ConvertTo-Json -Depth 50 -Compress)) { throw 'Only the manifest version and explicitly selected release metadata may change.' }
function Inventory([string]$Root) {
    @(Get-ChildItem -LiteralPath $Root -Recurse -Force | ForEach-Object {
        if (($_.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw 'Package contains a link/reparse point.' }
        if (-not $_.PSIsContainer) { [pscustomobject]@{Path=$_.FullName.Substring($Root.Length + 1).Replace('\','/'); Hash=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash} }
    } | Sort-Object Path)
}
function Inputs {
    # This path does not compile C#. Only actual UI build inputs are admitted;
    # ModuleContracts/PluginSupport stay byte-identical to the clean original.
    $files = @(
        Get-Item 'src/Plugins/GitWorktrees/plugin.json'
        Get-ChildItem 'src/Plugins/GitWorktrees/Web' -File -Recurse
        Get-ChildItem 'src/Plugins/UI' -File -Recurse | Where-Object FullName -NotMatch '[\\/](bin|obj|node_modules)[\\/]'
        Get-ChildItem 'src/ui' -File
        Get-Item 'src/TodoGraph.WebApp/src/app/tokens.scss','src/TodoGraph.WebApp/package-lock.json','scripts/build-plugin-ui.mjs'
    )
    @($files | Sort-Object FullName -Unique | ForEach-Object { [pscustomobject]@{Path=$_.FullName;Hash=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash} })
}
$before = Inputs
if (-not $SourceBaseline) { $SourceBaseline = Join-Path (Split-Path $originalRoot -Parent) 'source-after.json' }
$baseline = Get-Content $SourceBaseline -Raw | ConvertFrom-Json
$baselineHashes = @{}; foreach ($entry in $baseline) { $baselineHashes[$entry.Path] = $entry.Hash }
$buildScript = [IO.Path]::GetFullPath('scripts/build-plugin-ui.mjs')
foreach ($entry in $before) {
    if ($baselineHashes[$entry.Path] -eq $entry.Hash -or $entry.Path -eq $buildScript) { continue }
    $relative = $entry.Path.Substring((Get-Location).Path.Length + 1).Replace('\','/')
    $allowed = $relative -match '^src/Plugins/GitWorktrees/(Web/(catalog\.scss|styles\.scss)|plugin\.json)$' -or
        ($ChangedFilesChip -and $relative -match '^src/Plugins/GitWorktrees/Web/(catalog-model\.mjs|catalog\.mjs)$') -or
        ($RestoredCard -and $relative -match '^src/Plugins/GitWorktrees/Web/(archive-model\.mjs|catalog-model\.mjs|catalog\.mjs)$') -or
        ($PinnedToggle -and $relative -match '^src/Plugins/(GitWorktrees/Web/catalog\.mjs|UI/(button\.mjs|sdk\.mjs))$')
    if (-not $allowed) { throw ('Unapproved UI build input changed: ' + $relative) }
}
$oldFiles = Inventory $originalRoot
if (-not ($oldFiles | Where-Object Path -eq 'GitWorktrees.Plugin.dll')) { throw 'Clean original backend is missing.' }
New-Item -ItemType Directory -Path $outputRoot | Out-Null
$target = Join-Path $outputRoot 'git-worktrees'
Copy-Item -LiteralPath $originalRoot -Destination $target -Recurse
node scripts/build-plugin-ui.mjs $outputRoot --package src/Plugins/GitWorktrees
if ($LASTEXITCODE -ne 0) { throw 'UI build failed; package must not be installed.' }
Copy-Item -LiteralPath 'src/Plugins/GitWorktrees/plugin.json' -Destination (Join-Path $target 'plugin.json')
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
[pscustomobject]@{Passed=$true;Original=$originalRoot;Package=$target;Version=$NewVersion;ChangedFiles=$changed;BackendByteIdentical=$true} | ConvertTo-Json -Depth 5 | Set-Content (Join-Path $outputRoot 'preparation.json') -Encoding utf8
Write-Host ('PASS UI-only immutable package. Backend byte-identical; changed files: ' + ($changed -join ', '))
