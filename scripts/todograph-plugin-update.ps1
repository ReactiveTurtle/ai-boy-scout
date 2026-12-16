# Host-owned external-package replacement. Dot-source after todograph-plugin-installation.ps1.
# Does not execute package code; production callers hold update -> verification locks.
function Move-TodoGraphPluginDirectory([string]$From, [string]$To) {
    [IO.Directory]::Move($From, $To)
}

function Save-TodoGraphPluginUpdate($Prepared, [string]$State) {
    $Prepared.State = $State
    $temporary = $Prepared.Journal + '.tmp'
    [IO.File]::WriteAllText($temporary, ($Prepared | ConvertTo-Json -Depth 8), [Text.UTF8Encoding]::new($false))
    if ([IO.File]::Exists($Prepared.Journal)) { [IO.File]::Replace($temporary, $Prepared.Journal, [NullString]::Value) }
    else { [IO.File]::Move($temporary, $Prepared.Journal) }
}

function Get-TodoGraphInstalledPluginBinding([string]$Directory) {
    $file = Join-Path $Directory '.todograph-installation.json'
    if (-not [IO.File]::Exists($file) -or (Get-Item -LiteralPath $file).Length -gt 8192) {
        throw 'Update requires valid host installation metadata for an explicitly installed external package.'
    }
    Assert-TodoGraphPlainPluginPath $file
    $binding = [IO.File]::ReadAllText($file) | ConvertFrom-Json
    if ($null -eq $binding -or 'projectId' -cnotin @($binding.PSObject.Properties.Name) -or
        @($binding.PSObject.Properties.Name | Where-Object { $_ -cnotin @('projectId', 'projectName') }).Count) {
        throw 'Invalid host installation metadata; ownership was not changed.'
    }
    $project = [Guid]::Empty
    if ($null -ne $binding.projectId -and (-not [Guid]::TryParse([string]$binding.projectId, [ref]$project) -or $project -eq [Guid]::Empty)) {
        throw 'Invalid project ownership; ownership was not changed.'
    }
    if ($null -eq $binding.projectId -and $null -ne $binding.projectName) { throw 'Invalid global ownership metadata.' }
    return $binding
}

function New-TodoGraphPluginUpdate {
    param([string]$PackagePath, [string]$PreviousPackagePath, [string]$ExpectedVersion,
        [string]$InstalledDirectory, [string]$TransactionDirectory)
    if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use the protected standard updater.' }
    # npm can carry PS7's PSModulePath into Windows PowerShell 5.1. Load the
    # built-in from this interpreter, not an incompatible same-name module.
    Import-Module (Join-Path $PSHOME 'Modules/Microsoft.PowerShell.Utility/Microsoft.PowerShell.Utility.psd1') -Global -ErrorAction Stop
    $null = Get-Command 'Microsoft.PowerShell.Utility\Get-FileHash' -ErrorAction Stop
    if ([string]::IsNullOrWhiteSpace($PreviousPackagePath) -or [string]::IsNullOrWhiteSpace($ExpectedVersion)) {
        throw 'Update requires PreviousPluginPackagePath and ExpectedPluginVersion; do not guess which files are user data.'
    }
    $transaction = [IO.Path]::GetFullPath($TransactionDirectory).TrimEnd('\', '/')
    $installed = [IO.Path]::GetFullPath($InstalledDirectory).TrimEnd('\', '/')
    Assert-TodoGraphPlainPluginPath $transaction
    Assert-TodoGraphPlainPluginPath $installed
    if ($transaction.StartsWith($installed + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or
        [IO.Path]::GetPathRoot($transaction) -ne [IO.Path]::GetPathRoot($installed)) {
        throw 'Update transaction must be outside the plugin catalog on the same volume.'
    }
    foreach ($source in @($PackagePath, $PreviousPackagePath)) {
        $full = [IO.Path]::GetFullPath($source).TrimEnd('\', '/')
        if ($full -eq $installed -or $full.StartsWith($installed + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
            throw 'Update sources must be original package directories, not installed code or data.'
        }
    }
    if (Test-Path -LiteralPath $transaction) { throw 'Update transaction directory already exists.' }
    # Reuse the install validator/snapshot without authorizing installation at its private destination.
    $private = Join-Path $transaction 'unpublished'
    $previous = New-TodoGraphPluginInstallation -PackagePath $PreviousPackagePath -InstalledDirectory $private `
        -StageDirectory (Join-Path $transaction 'previous-package')
    $next = New-TodoGraphPluginInstallation -PackagePath $PackagePath -InstalledDirectory $private `
        -StageDirectory (Join-Path $transaction 'package')
    Assert-TodoGraphPreparedBackendLifecycle $next.Directory
    if ($previous.Id -cne $next.Id) { throw 'Update cannot change the plugin ID.' }
    if ($previous.Version -cne $ExpectedVersion -or [Version]$next.Version -le [Version]$previous.Version) {
        throw 'Update requires the exact expected previous version and a strictly newer package version.'
    }
    $destination = Join-Path $installed $previous.Id
    if (-not [IO.Directory]::Exists($destination)) { throw 'Update target is not installed; use explicit new-ID installation instead.' }
    $files = @(Get-TodoGraphPluginFiles $destination)
    $before = Get-TodoGraphPluginHash $destination $files
    $binding = Get-TodoGraphInstalledPluginBinding $destination
    $manifest = [IO.File]::ReadAllText((Join-Path $destination 'plugin.json')) | ConvertFrom-Json
    if ($manifest.id -cne $previous.Id -or $manifest.version -cne $ExpectedVersion) { throw 'Installed ID/version changed; prepare a new explicitly reviewed update.' }
    if ((Test-Path -LiteralPath (Join-Path $destination 'disabled')) -and -not [IO.File]::Exists((Join-Path $destination 'disabled'))) { throw 'Invalid disabled marker.' }
    $managed = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($file in Get-TodoGraphPluginFiles $previous.Directory) {
        $relative = $file.Substring($previous.Directory.TrimEnd('\', '/').Length + 1)
        if ($relative -eq '.todograph-installation.json') { continue }
        [void]$managed.Add($relative)
        $actual = Join-Path $destination $relative
        # Do not depend on unqualified command discovery in nested PS5.1 updater
        # scopes. Resolve the built-in explicitly; keep the per-file SHA256 check.
        if (-not [IO.File]::Exists($actual) -or
            (Microsoft.PowerShell.Utility\Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne (Microsoft.PowerShell.Utility\Get-FileHash -LiteralPath $actual -Algorithm SHA256).Hash) {
            throw "Installed managed file differs from the previous package: $relative. Nothing was replaced."
        }
    }
    foreach ($file in $files) {
        $relative = $file.Substring($destination.Length + 1)
        if ($managed.Contains($relative)) { continue }
        $target = Join-Path $next.Directory $relative
        if ($relative -ne '.todograph-installation.json' -and (Test-Path -LiteralPath $target)) {
            throw "New package collides with preserved data: $relative. Choose a compatible package; data were not overwritten."
        }
        [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target)) | Out-Null
        [IO.File]::Copy($file, $target, $relative -eq '.todograph-installation.json')
    }
    # Keep empty runtime directories too. Path/file collisions fail during preparation, before stop.
    foreach ($directory in [IO.Directory]::EnumerateDirectories($destination, '*', [IO.SearchOption]::AllDirectories)) {
        [IO.Directory]::CreateDirectory((Join-Path $next.Directory $directory.Substring($destination.Length + 1))) | Out-Null
    }
    if ($before -ne (Get-TodoGraphPluginHash $destination @(Get-TodoGraphPluginFiles $destination))) {
        throw 'Installed package/data changed during preparation. Retry preparation; no replacement was performed.'
    }
    $preserved = @($files | Where-Object { -not $managed.Contains($_.Substring($destination.Length + 1)) })
    $copied = @($preserved | ForEach-Object { Join-Path $next.Directory $_.Substring($destination.Length + 1) })
    if ((Get-TodoGraphPluginHash $destination $preserved) -ne (Get-TodoGraphPluginHash $next.Directory $copied)) {
        throw 'Copied runtime data does not match the installed snapshot. Retry preparation after quiescing the plugin.'
    }
    $prepared = [PSCustomObject]@{
        Kind = 'TodoGraphPluginUpdateV1'; State = 'Prepared'; ExecutionPossible = $false; Id = $next.Id; Version = $next.Version
        PreviousVersion = $previous.Version; ProjectId = $binding.projectId; Disabled = [IO.File]::Exists((Join-Path $destination 'disabled'))
        Directory = $next.Directory; Destination = $destination; Backup = (Join-Path $transaction 'previous-installed')
        Journal = (Join-Path $transaction 'update-state.json'); OriginalHash = $before
        InstallationHash = (Get-TodoGraphPluginHash $next.Directory @(Get-TodoGraphPluginFiles $next.Directory))
    }
    Save-TodoGraphPluginUpdate $prepared 'Prepared'
    Write-Host "Prepared external update '$($prepared.Id)' $ExpectedVersion -> $($prepared.Version); data, ownership and disabled preserved. Journal: $($prepared.Journal)"
    return $prepared
}

function Install-TodoGraphPreparedPluginUpdate($Prepared) {
    if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use the protected standard updater.' }
    foreach ($path in @($Prepared.Directory, $Prepared.Destination, $Prepared.Backup, $Prepared.Journal)) { Assert-TodoGraphPlainPluginPath $path }
    if ($Prepared.Kind -ne 'TodoGraphPluginUpdateV1' -or $Prepared.State -ne 'Prepared') { throw 'Unsupported or already applied update; use journal recovery, not replay.' }
    if ((Test-Path -LiteralPath $Prepared.Backup) -or
        $Prepared.OriginalHash -ne (Get-TodoGraphPluginHash $Prepared.Destination @(Get-TodoGraphPluginFiles $Prepared.Destination)) -or
        $Prepared.InstallationHash -ne (Get-TodoGraphPluginHash $Prepared.Directory @(Get-TodoGraphPluginFiles $Prepared.Directory))) {
        throw 'Installed package/data or prepared snapshot changed. Update refused; both versions retained.'
    }
    # Two same-volume renames, not an atomic pair. Durable intent precedes the first move.
    Save-TodoGraphPluginUpdate $Prepared 'Prepared'
    Move-TodoGraphPluginDirectory $Prepared.Destination $Prepared.Backup
    try {
        Save-TodoGraphPluginUpdate $Prepared 'BackupMoved'
        Move-TodoGraphPluginDirectory $Prepared.Directory $Prepared.Destination
        Save-TodoGraphPluginUpdate $Prepared 'Published'
    } catch {
        $failure = $_
        if (-not (Test-Path -LiteralPath $Prepared.Destination) -and
            $Prepared.OriginalHash -eq (Get-TodoGraphPluginHash $Prepared.Backup @(Get-TodoGraphPluginFiles $Prepared.Backup))) {
            Move-TodoGraphPluginDirectory $Prepared.Backup $Prepared.Destination
            Save-TodoGraphPluginUpdate $Prepared 'Restored'
            throw "Package publication failed; the original package was restored. Journal: $($Prepared.Journal). $($failure.Exception.Message)"
        }
        throw "Package publication is incomplete. Both copies retained; recover with -RecoverPluginUpdate '$($Prepared.Journal)'. $($failure.Exception.Message)"
    }
    Write-Host "Updated external package '$($Prepared.Id)' to $($Prepared.Version). Previous code/data retained at $($Prepared.Backup)."
}

function Restore-TodoGraphPluginUpdate {
    param([string]$JournalPath, [switch]$CheckOnly, [switch]$ConfirmDataCompatible, [string]$CoordinatedRetirementJournal)
    if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use the protected standard updater.' }
    Assert-TodoGraphPlainPluginPath $JournalPath
    $pairJournal = Join-Path ([IO.Path]::GetDirectoryName([IO.Path]::GetFullPath($JournalPath))) 'retirement-state.json'
    if ([IO.File]::Exists($pairJournal) -or $CoordinatedRetirementJournal) {
        if (-not $CoordinatedRetirementJournal -or [IO.Path]::GetFullPath($CoordinatedRetirementJournal) -cne $pairJournal) { throw 'This replacement belongs to a coordinated retirement. Use its pair journal; single-package recovery cannot restore half of the operation.' }
        Assert-TodoGraphPlainPluginPath $pairJournal
        if (-not [IO.File]::Exists($pairJournal) -or (Get-Item -LiteralPath $pairJournal).Length -gt 262144) { throw 'Missing/oversized coordinated retirement journal.' }
        $pair = [IO.File]::ReadAllText($pairJournal) | ConvertFrom-Json
        if ($pair.Kind -cne 'TodoGraphCoordinatedRetirementV1' -or $pair.Journal -cne $pairJournal -or
            $pair.Replacement.Journal -cne [IO.Path]::GetFullPath($JournalPath) -or $pair.ExecutionPossible -or $pair.Replacement.ExecutionPossible) { throw 'Coordinated retirement does not permit this pre-execution child recovery.' }
    }
    if (-not [IO.File]::Exists($JournalPath) -or (Get-Item -LiteralPath $JournalPath).Length -gt 65536) { throw 'Missing or oversized update journal.' }
    $prepared = [IO.File]::ReadAllText($JournalPath) | ConvertFrom-Json
    if ($prepared.Kind -ne 'TodoGraphPluginUpdateV1' -or $prepared.Id -cnotmatch '^[a-z][a-z0-9-]{1,63}$' -or
        [IO.Path]::GetFullPath($JournalPath) -ne $prepared.Journal -or
        $prepared.Backup -ne (Join-Path ([IO.Path]::GetDirectoryName($prepared.Journal)) 'previous-installed') -or
        $prepared.Directory -ne (Join-Path ([IO.Path]::GetDirectoryName($prepared.Journal)) 'package') -or
        [IO.Path]::GetFileName($prepared.Destination) -cne $prepared.Id) { throw 'Invalid update journal paths/identity.' }
    foreach ($path in @($prepared.Directory, $prepared.Destination, $prepared.Backup)) { Assert-TodoGraphPlainPluginPath $path }
    if ([IO.Directory]::Exists($prepared.Destination)) {
        $current = Get-TodoGraphPluginHash $prepared.Destination @(Get-TodoGraphPluginFiles $prepared.Destination)
        if ($current -eq $prepared.OriginalHash) {
            Assert-TodoGraphPreparedBackendLifecycle $prepared.Destination
            if (-not $CheckOnly) { Save-TodoGraphPluginUpdate $prepared 'Restored' }
            $prepared.Version = $prepared.PreviousVersion
            return $prepared
        }
        if ($current -ne $prepared.InstallationHash) { throw 'Published code/data changed after update. Automatic rollback would lose changes; both versions retained for an explicit data-compatible recovery.' }
    }
    Assert-TodoGraphPreparedBackendLifecycle $prepared.Backup
    if ($prepared.ExecutionPossible -and -not $ConfirmDataCompatible) {
        throw 'New plugin code may have changed external data. Recovery requires an explicit ConfirmPluginDataCompatible decision after checking data/schema compatibility; a package fingerprint alone cannot prove it.'
    }
    if (-not [IO.Directory]::Exists($prepared.Backup) -or
        $prepared.OriginalHash -ne (Get-TodoGraphPluginHash $prepared.Backup @(Get-TodoGraphPluginFiles $prepared.Backup))) { throw 'Original backup is missing or changed; recovery refused.' }
    if ($CheckOnly) { $prepared.Version = $prepared.PreviousVersion; return $prepared }
    $failed = Join-Path ([IO.Path]::GetDirectoryName($prepared.Journal)) 'replaced-package'
    if ([IO.Directory]::Exists($prepared.Destination)) {
        if (Test-Path -LiteralPath $failed) { throw 'Recovery copy already exists; inspect the journal instead of overwriting it.' }
        Move-TodoGraphPluginDirectory $prepared.Destination $failed
    }
    try { Move-TodoGraphPluginDirectory $prepared.Backup $prepared.Destination }
    catch {
        if (-not (Test-Path -LiteralPath $prepared.Destination) -and [IO.Directory]::Exists($failed)) { Move-TodoGraphPluginDirectory $failed $prepared.Destination }
        throw
    }
    Save-TodoGraphPluginUpdate $prepared 'Restored'
    $prepared.Version = $prepared.PreviousVersion
    Write-Host "Restored original plugin '$($prepared.Id)'; newer package retained at $failed."
    return $prepared
}
