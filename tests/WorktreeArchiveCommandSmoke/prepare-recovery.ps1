param([string]$Output = 'artifacts/archive-recovery/prepared-8a3c91-r1',
    [string]$Original = 'artifacts/tasks-plugin/prepared-026-worktrees-7d3e61bf-04/git-worktrees',
    [string]$OldVersion = '2.2.5', [string]$NewVersion = '2.2.6', [switch]$RecoveryActions, [switch]$BackupLifecycle)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
$beforeManifest = Get-Content "$original/plugin.json" -Raw | ConvertFrom-Json
$manifest = Get-Content 'src/Plugins/GitWorktrees/plugin.json' -Raw | ConvertFrom-Json
if ($beforeManifest.version -ne $OldVersion -or $manifest.version -ne $NewVersion) { throw 'Source/original version changed. Reconcile package scope before building.' }
$beforeManifest.PSObject.Properties.Remove('version'); $manifest.PSObject.Properties.Remove('version')
if (($beforeManifest | ConvertTo-Json -Depth 50 -Compress) -cne ($manifest | ConvertTo-Json -Depth 50 -Compress)) { throw 'Unapproved non-version manifest change.' }
function Inputs {
    $files = @(
        Get-ChildItem 'src/Plugins/GitWorktrees' -File
        Get-ChildItem 'src/Plugins/GitWorktrees/Web' -File -Recurse
        Get-ChildItem 'src/Plugins/Shared' -File
        Get-ChildItem 'src/Plugins/UI' -File -Recurse | Where-Object FullName -NotMatch '[\\/](bin|obj|node_modules)[\\/]'
        Get-ChildItem 'src/Modules/Contracts' -File -Recurse | Where-Object FullName -NotMatch '[\\/](bin|obj)[\\/]'
        Get-ChildItem 'src/ui' -File
        Get-Item 'src/TodoGraph.WebApp/src/app/tokens.scss','src/TodoGraph.WebApp/package-lock.json'
    )
    @($files | Sort-Object FullName -Unique | ForEach-Object { [pscustomobject]@{ Path=$_.FullName; Hash=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash } })
}
$before = Inputs
if ($BackupLifecycle) {
    $baselinePath = Join-Path (Split-Path $Original -Parent) 'source-after.json'
    # Windows PowerShell 5 emits the JSON array as one pipeline item; assigning
    # directly preserves its elements instead of wrapping a nested Object[].
    $baseline = Get-Content $baselinePath -Raw | ConvertFrom-Json
    $baselineHashes = @{}; foreach ($entry in $baseline) { $baselineHashes[$entry.Path] = $entry.Hash }
    $expectedUi = @('main.mjs','removal-queue.mjs','archive-actions.mjs','archive-model.mjs','catalog.mjs','catalog-model.mjs','styles.scss')
    $unexpected = @()
    foreach ($entry in $before) {
        if ($baselineHashes[$entry.Path] -eq $entry.Hash) { continue }
        $relative = $entry.Path.Substring((Get-Location).Path.Length + 1).Replace('\','/')
        $allowed = $relative -match '^src/Plugins/GitWorktrees/[^/]+$' -or
            ($relative -match '^src/Plugins/GitWorktrees/Web/([^/]+)$' -and $expectedUi -contains $Matches[1]) -or
            $relative -match '^src/Plugins/UI/(button\.mjs|button\.scss|sdk\.mjs|styles\.scss)$'
        if (-not $allowed) { $unexpected += $relative }
    }
    $currentPaths = @{}; foreach ($entry in $before) { $currentPaths[$entry.Path] = $true }
    foreach ($entry in $baseline) { if (-not $currentPaths.ContainsKey($entry.Path)) { $unexpected += ('Removed: ' + $entry.Path) } }
    if ($unexpected.Count) { throw ('Unapproved build input changes vs clean original: ' + ($unexpected -join ', ')) }
}
New-Item -ItemType Directory -Path $Output -Force | Out-Null
$before | ConvertTo-Json -Depth 3 | Set-Content "$Output/source-before.json" -Encoding utf8
& ./scripts/publish-plugins.ps1 -PluginId git-worktrees -Output $Output -Configuration Release
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$after = Inputs
$after | ConvertTo-Json -Depth 3 | Set-Content "$Output/source-after.json" -Encoding utf8
if (($before | ConvertTo-Json -Compress) -cne ($after | ConvertTo-Json -Compress)) { throw 'Inputs changed while building. Package must not be installed.' }
$pdbCheck = if ($BackupLifecycle) { '--verify-backup-pdb' } elseif ($RecoveryActions) { '--verify-recovery-actions-pdb' } else { '--verify-recovery-pdb' }
dotnet run --project tests/WorktreeArchiveCommandSmoke -- $pdbCheck "$original/GitWorktrees.Plugin.pdb" "$Output/git-worktrees/GitWorktrees.Plugin.pdb"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
if ($BackupLifecycle) { 'PASS source input guard and PDB scope: approved archive-only/full-restore lifecycle + shared UI buttons.' }
elseif ($RecoveryActions) { 'PASS source input guard and PDB scope: Recovery/QueueStore/WorktreesPlugin/ArchiveCommands.FailedAttempts + generated JSON.' }
else { 'PASS source input guard and original PDB scope (Recovery/QueueStore only).' }
