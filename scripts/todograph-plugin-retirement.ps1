# Host-owned coordinated replacement/retirement. Dot-source after installation/update helpers.
# Internal preparation/publication primitives only; callers must hold Exclusive deployment,
# verification and confirmed runtime restart admission. No installed-file operations at load.
function Get-TodoGraphRetirementCatalog([string]$Installed, $Replacement, [string]$RetiredId) {
    Assert-TodoGraphPlainPluginPath $Installed
    $entries = @()
    foreach ($directory in Get-ChildItem -LiteralPath $Installed -Directory -Force | Sort-Object Name) {
        Assert-TodoGraphPlainPluginPath $directory.FullName
        $file = Join-Path $directory.FullName 'plugin.json'
        if (-not [IO.File]::Exists($file) -or (Get-Item -LiteralPath $file).Length -gt 65536) { throw 'Installed catalog contains a missing or oversized manifest.' }
        $manifest = [IO.File]::ReadAllText($file) | ConvertFrom-Json
        if ($manifest.id -cne $directory.Name -or $manifest.id -cnotmatch '^[a-z][a-z0-9-]{1,63}$') { throw 'Installed catalog identity is inconsistent.' }
        $entries += [pscustomobject]@{
            Id=$manifest.id; Manifest=$manifest
            ManifestHash=(Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash
            Binding=(Get-TodoGraphInstalledPluginBinding $directory.FullName | ConvertTo-Json -Compress)
            Disabled=[IO.File]::Exists((Join-Path $directory.FullName 'disabled'))
        }
    }
    if (@($entries | Where-Object Id -CEQ $RetiredId).Count -ne 1 -or @($entries | Where-Object Id -CEQ $Replacement.Id).Count -ne 1) { throw 'Both exact installed IDs are required for coordinated retirement.' }
    $future = @($entries | Where-Object { $_.Id -cne $RetiredId -and $_.Id -cne $Replacement.Id } | ForEach-Object Manifest)
    $future += ([IO.File]::ReadAllText((Join-Path $Replacement.Directory 'plugin.json')) | ConvertFrom-Json)
    foreach ($manifest in $future) {
        if ($RetiredId -cin @($manifest.dependencies)) { throw ('Retirement is blocked by dependency: ' + $manifest.id) }
    }
    $engines = @($future | Where-Object { 'application-launch-engine' -cin @($_.exports) })
    if ($engines.Count -ne 1 -or $engines[0].id -cne $Replacement.Id -or 'application-launch-provider' -cnotin @($engines[0].exports)) {
        throw 'Coordinated engine retirement requires exactly one future engine, exported by the selected replacement provider.'
    }
    # This digest binds catalog identity/ownership/disabled/dependencies, not changing runtime data.
    return ($entries | Select-Object Id,ManifestHash,Binding,Disabled | ConvertTo-Json -Depth 8 -Compress)
}

function New-TodoGraphCoordinatedRetirement {
    param($Replacement, [string]$RetiredId, [string]$ExpectedRetiredVersion, [string]$RetiredOriginalPackage)
    if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use the protected standard updater.' }
    if ($Replacement.Kind -cne 'TodoGraphPluginUpdateV1' -or $Replacement.State -cne 'Prepared' -or
        $RetiredId -cnotmatch '^[a-z][a-z0-9-]{1,63}$' -or $RetiredId -ceq $Replacement.Id) { throw 'Retirement requires a prepared replacement and a distinct explicit retired ID.' }
    $installed = [IO.Path]::GetDirectoryName($Replacement.Destination)
    $transaction = [IO.Path]::GetDirectoryName($Replacement.Journal)
    $destination = Join-Path $installed $RetiredId
    $source = [IO.Path]::GetFullPath($RetiredOriginalPackage).TrimEnd('\','/')
    if ($source -eq $installed -or $source.StartsWith($installed + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Retired baseline must be an external original, never installed code/data.' }
    $original = New-TodoGraphPluginInstallation -PackagePath $source -InstalledDirectory (Join-Path $transaction 'unpublished-retirement') -StageDirectory (Join-Path $transaction 'retired-original')
    if ($original.Id -cne $RetiredId -or $original.Version -cne $ExpectedRetiredVersion) { throw 'Retired original ID/version does not match the explicit request.' }
    $files = @(Get-TodoGraphPluginFiles $destination)
    $before = Get-TodoGraphPluginHash $destination $files
    $binding = Get-TodoGraphInstalledPluginBinding $destination
    if ($binding.projectId -and $binding.projectId -ne $Replacement.ProjectId) { throw 'Cannot retire a package belonging to another project.' }
    $manifest = [IO.File]::ReadAllText((Join-Path $destination 'plugin.json')) | ConvertFrom-Json
    if ($manifest.id -cne $RetiredId -or $manifest.version -cne $ExpectedRetiredVersion -or 'application-launch-engine' -cnotin @($manifest.exports)) { throw 'Retired installed engine identity/version changed.' }
    foreach ($file in Get-TodoGraphPluginFiles $original.Directory) {
        $relative = $file.Substring($original.Directory.TrimEnd('\','/').Length+1)
        if ($relative -ceq '.todograph-installation.json') { continue }
        $actual = Join-Path $destination $relative
        if (-not [IO.File]::Exists($actual) -or (Get-FileHash -LiteralPath $actual -Algorithm SHA256).Hash -cne (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash) { throw ('Retired installed managed file differs from its original: '+$relative) }
    }
    $catalog = Get-TodoGraphRetirementCatalog $installed $Replacement $RetiredId
    if ($before -cne (Get-TodoGraphPluginHash $destination @(Get-TodoGraphPluginFiles $destination))) { throw 'Retired package/data changed during preparation.' }
    $prepared = [pscustomobject]@{
        Kind='TodoGraphCoordinatedRetirementV1'; State='Prepared'; ExecutionPossible=$false
        Id=$RetiredId; PreviousVersion=$ExpectedRetiredVersion; Destination=$destination
        Backup=(Join-Path $transaction 'retired-installed'); OriginalHash=$before; CatalogSnapshot=$catalog
        Replacement=$Replacement; Journal=(Join-Path $transaction 'retirement-state.json')
    }
    Save-TodoGraphPluginUpdate $prepared 'Prepared'
    return $prepared
}

function Assert-TodoGraphCoordinatedRetirement($Prepared) {
    if ($Prepared.Kind -cne 'TodoGraphCoordinatedRetirementV1' -or $Prepared.Id -cnotmatch '^[a-z][a-z0-9-]{1,63}$' -or
        $Prepared.Replacement.Kind -cne 'TodoGraphPluginUpdateV1' -or $Prepared.Replacement.Id -ceq $Prepared.Id) { throw 'Invalid coordinated retirement identity.' }
    $transaction = [IO.Path]::GetDirectoryName($Prepared.Journal)
    $installed = [IO.Path]::GetDirectoryName($Prepared.Replacement.Destination)
    if ($Prepared.Journal -cne (Join-Path $transaction 'retirement-state.json') -or
        $Prepared.Backup -cne (Join-Path $transaction 'retired-installed') -or
        $Prepared.Destination -cne (Join-Path $installed $Prepared.Id) -or
        $Prepared.Replacement.Journal -cne (Join-Path $transaction 'update-state.json') -or
        $Prepared.Replacement.Backup -cne (Join-Path $transaction 'previous-installed') -or
        $Prepared.Replacement.Directory -cne (Join-Path $transaction 'package') -or
        [IO.Path]::GetPathRoot($transaction) -ne [IO.Path]::GetPathRoot($installed) -or
        $transaction -eq $installed -or $transaction.StartsWith($installed + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Invalid coordinated retirement canonical paths.' }
    foreach ($path in @($Prepared.Journal,$Prepared.Destination,$Prepared.Backup,$Prepared.Replacement.Journal,$Prepared.Replacement.Directory,$Prepared.Replacement.Backup,$Prepared.Replacement.Destination)) { Assert-TodoGraphPlainPluginPath $path }
}

function Read-TodoGraphCoordinatedRetirement {
    param([string]$JournalPath, [string]$InstalledDirectory)
    $path = [IO.Path]::GetFullPath($JournalPath)
    $installed = [IO.Path]::GetFullPath($InstalledDirectory).TrimEnd('\','/')
    Assert-TodoGraphPlainPluginPath $path
    Assert-TodoGraphPlainPluginPath $installed
    if (-not [IO.File]::Exists($path) -or (Get-Item -LiteralPath $path).Length -gt 262144) { throw 'Missing or oversized coordinated retirement journal.' }
    $prepared = [IO.File]::ReadAllText($path) | ConvertFrom-Json
    if ($prepared.Journal -cne $path -or $prepared.ExecutionPossible -isnot [bool] -or
        $prepared.State -cnotin @('Prepared','RetiredMoved','Published','Starting','Confirmed','Restored') -or
        $prepared.Replacement.Id -cnotmatch '^[a-z][a-z0-9-]{1,63}$' -or
        $prepared.OriginalHash -cnotmatch '\A[a-fA-F0-9]{64}\z' -or
        $prepared.Destination -cne (Join-Path $installed $prepared.Id) -or
        $prepared.Replacement.Destination -cne (Join-Path $installed $prepared.Replacement.Id)) { throw 'Coordinated retirement journal does not belong to this installed catalog.' }
    Assert-TodoGraphCoordinatedRetirement $prepared
    $childPath = $prepared.Replacement.Journal
    if (-not [IO.File]::Exists($childPath) -or (Get-Item -LiteralPath $childPath).Length -gt 65536) { throw 'Missing or oversized replacement journal.' }
    $child = [IO.File]::ReadAllText($childPath) | ConvertFrom-Json
    foreach ($field in @('Kind','Id','Version','PreviousVersion','ProjectId','Disabled','Directory','Destination','Backup','Journal','OriginalHash','InstallationHash')) {
        if ($child.$field -cne $prepared.Replacement.$field) { throw ('Replacement journal identity/payload changed: '+$field) }
    }
    if ($child.ExecutionPossible -isnot [bool]) { throw 'Invalid replacement execution fence.' }
    foreach ($field in @('OriginalHash','InstallationHash')) {
        if ($child.$field -cnotmatch '\A[a-fA-F0-9]{64}\z') { throw 'Invalid replacement fingerprint.' }
    }
    $prepared.Replacement = $child # Current durable state, never a stale nested execution flag.
    return $prepared
}

function Restore-TodoGraphCoordinatedRetirement($Prepared) {
    if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use the protected standard updater.' }
    Assert-TodoGraphCoordinatedRetirement $Prepared
    $durable = [IO.File]::ReadAllText($Prepared.Journal) | ConvertFrom-Json
    if ($durable.Kind -cne $Prepared.Kind -or $durable.Id -cne $Prepared.Id -or $durable.Destination -cne $Prepared.Destination -or $durable.OriginalHash -cne $Prepared.OriginalHash) { throw 'Durable retirement journal identity changed; recovery refused.' }
    if ($durable.ExecutionPossible -or $Prepared.ExecutionPossible -or $Prepared.Replacement.ExecutionPossible) { throw 'New code may have executed; automatic pair rollback is forbidden. Preserve both journals/backups and agree a data-compatible recovery separately.' }
    # Validate both sides before changing the first. A failed preflight must not
    # leave the original provider depending on an engine that is still retired.
    $null = Restore-TodoGraphPluginUpdate -JournalPath $Prepared.Replacement.Journal -CheckOnly
    if ([IO.Directory]::Exists($Prepared.Destination)) {
        if ($Prepared.OriginalHash -cne (Get-TodoGraphPluginHash $Prepared.Destination @(Get-TodoGraphPluginFiles $Prepared.Destination))) { throw 'Retired destination changed; no overwrite or rollback.' }
    } else {
        if ($Prepared.OriginalHash -cne (Get-TodoGraphPluginHash $Prepared.Backup @(Get-TodoGraphPluginFiles $Prepared.Backup))) { throw 'Retired backup changed; recovery refused.' }
    }
    $null = Restore-TodoGraphPluginUpdate -JournalPath $Prepared.Replacement.Journal
    if (-not [IO.Directory]::Exists($Prepared.Destination)) { Move-TodoGraphPluginDirectory $Prepared.Backup $Prepared.Destination }
    Save-TodoGraphPluginUpdate $Prepared 'Restored'
}

function Install-TodoGraphCoordinatedRetirement($Prepared) {
    if (-not $env:BOY_SCOUT_VERIFY_SESSION -or $env:BOY_SCOUT_UPDATE_MODE -cne 'Exclusive') { throw 'Publication requires protected Exclusive deployment and verify admission.' }
    Assert-TodoGraphCoordinatedRetirement $Prepared
    if ($Prepared.State -cne 'Prepared' -or $Prepared.ExecutionPossible -or (Test-Path -LiteralPath $Prepared.Backup)) { throw 'Retirement is not a new Prepared operation; inspect the original journal instead of replaying.' }
    $installed = [IO.Path]::GetDirectoryName($Prepared.Destination)
    if ($Prepared.CatalogSnapshot -cne (Get-TodoGraphRetirementCatalog $installed $Prepared.Replacement $Prepared.Id) -or
        $Prepared.OriginalHash -cne (Get-TodoGraphPluginHash $Prepared.Destination @(Get-TodoGraphPluginFiles $Prepared.Destination)) -or
        $Prepared.Replacement.OriginalHash -cne (Get-TodoGraphPluginHash $Prepared.Replacement.Destination @(Get-TodoGraphPluginFiles $Prepared.Replacement.Destination)) -or
        $Prepared.Replacement.InstallationHash -cne (Get-TodoGraphPluginHash $Prepared.Replacement.Directory @(Get-TodoGraphPluginFiles $Prepared.Replacement.Directory))) { throw 'Catalog, installed code/data or prepared replacement changed. Pair publication was not started.' }
    Save-TodoGraphPluginUpdate $Prepared 'Prepared'
    Move-TodoGraphPluginDirectory $Prepared.Destination $Prepared.Backup
    try {
        Save-TodoGraphPluginUpdate $Prepared 'RetiredMoved'
        Install-TodoGraphPreparedPluginUpdate $Prepared.Replacement
        Save-TodoGraphPluginUpdate $Prepared 'Published'
    } catch {
        $failure = $_
        try { Restore-TodoGraphCoordinatedRetirement $Prepared }
        catch { throw "Pair publication failed and requires recovery. Copies retained; journal: $($Prepared.Journal). Original error: $($failure.Exception.Message) Recovery error: $($_.Exception.Message)" }
        throw "Pair publication failed; both originals restored before execution. Journal: $($Prepared.Journal). $($failure.Exception.Message)"
    }
}

function Set-TodoGraphRetirementExecutionPossible($Prepared) {
    if (-not $env:BOY_SCOUT_VERIFY_SESSION -or $env:BOY_SCOUT_UPDATE_MODE -cne 'Exclusive') { throw 'Execution intent requires the protected Exclusive updater.' }
    Assert-TodoGraphCoordinatedRetirement $Prepared
    if ($Prepared.State -cne 'Published') { throw 'Pair publication is not confirmed; host must not start.' }
    if ([IO.Directory]::Exists($Prepared.Destination) -or
        $Prepared.OriginalHash -cne (Get-TodoGraphPluginHash $Prepared.Backup @(Get-TodoGraphPluginFiles $Prepared.Backup)) -or
        $Prepared.Replacement.InstallationHash -cne (Get-TodoGraphPluginHash $Prepared.Replacement.Destination @(Get-TodoGraphPluginFiles $Prepared.Replacement.Destination))) { throw 'Published pair or retained data changed; host must not start.' }
    $Prepared.ExecutionPossible = $true
    Save-TodoGraphPluginUpdate $Prepared 'Starting'
    $Prepared.Replacement.ExecutionPossible = $true
    Save-TodoGraphPluginUpdate $Prepared.Replacement 'Starting'
}
