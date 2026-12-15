# Host-only registration of an already installed globally scoped bundled package.
# Call under Exclusive deployment -> verification locks; never infer managed files from extensions.
function Register-TodoGraphBundledBaseline {
    param([string]$PackagePath, [string]$InstalledDirectory, [string]$BaselineDirectory, [string]$PluginId)
    if (-not $env:BOY_SCOUT_UPDATE_SESSION -or -not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Registration requires update then verification locks.' }
    if ($PluginId -cnotmatch '^[a-z][a-z0-9-]{1,63}$') { throw 'Invalid plugin ID.' }
    foreach ($path in @($PackagePath, $InstalledDirectory, $BaselineDirectory)) { Assert-TodoGraphPlainPluginPath $path }
    $catalog = [IO.Path]::GetFullPath($InstalledDirectory).TrimEnd('\', '/')
    $source = [IO.Path]::GetFullPath($PackagePath).TrimEnd('\', '/')
    $root = [IO.Path]::GetFullPath($BaselineDirectory).TrimEnd('\', '/')
    foreach ($path in @($source, $root)) {
        if ($path -eq $catalog -or $path.StartsWith($catalog + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or
            $catalog.StartsWith($path + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Original source and baseline store must be outside the installed catalog.' }
    }
    if ($source -eq $root -or $source.StartsWith($root + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or
        $root.StartsWith($source + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) { throw 'Original package and baseline snapshot store must not overlap.' }
    if ([IO.Path]::GetPathRoot($catalog) -ne [IO.Path]::GetPathRoot($root)) { throw 'Baseline store and installed catalog must share a volume for atomic binding publication.' }
    $destination = Join-Path $catalog $PluginId
    if (-not (Test-Path -LiteralPath (Join-Path $destination 'plugin.json') -PathType Leaf)) { throw 'Registration requires an already installed ID; it cannot install or activate a new package.' }
    $sourceFiles = @(Get-TodoGraphPluginFiles $source)
    if (@($sourceFiles | Where-Object { [IO.Path]::GetFileName($_) -in @('.todograph-installation.json', 'disabled') }).Count) { throw 'Original package cannot supply host ownership or disabled markers.' }
    $digest = Get-TodoGraphPluginHash $source $sourceFiles
    $transaction = Join-Path (Join-Path $root $PluginId) $digest
    $receipt = Join-Path $transaction 'registration.json'
    $snapshot = Join-Path $transaction 'package'
    Assert-TodoGraphPlainPluginPath $transaction
    Assert-TodoGraphPlainPluginPath $receipt
    Assert-TodoGraphPlainPluginPath $snapshot
    $previous = $null
    if (Test-Path -LiteralPath $receipt -PathType Leaf) {
        if ((Get-Item -LiteralPath $receipt).Length -gt 65536) { throw 'Oversized baseline registration receipt.' }
        $previous = [IO.File]::ReadAllText($receipt) | ConvertFrom-Json
        if ($previous.kind -cne 'TodoGraphBundledBaselineV1' -or $previous.id -cne $PluginId -or $previous.sha256 -cne $digest -or
            $previous.destination -cne $destination) { throw 'Baseline receipt belongs to another installation.' }
        if ($previous.package -cne $snapshot) { throw 'Baseline snapshot address changed.' }
        if ((Get-TodoGraphPluginHash $snapshot @(Get-TodoGraphPluginFiles $snapshot)) -cne $previous.snapshotSha256) { throw 'Recorded original baseline was modified.' }
    } else {
        if (Test-Path -LiteralPath $transaction) { throw 'Incomplete registration snapshot; inspect it, do not overwrite or guess recovery.' }
        $prepared = New-TodoGraphPluginInstallation -PackagePath $source -InstalledDirectory (Join-Path $transaction 'not-installed') -StageDirectory $snapshot
        if ($prepared.Id -cne $PluginId) { throw 'Original package ID does not match selected bundled ID.' }
        # Validator adds global ownership to its private install snapshot. Remove only that
        # exact host-created file from our clean original snapshot; no source/user files removed.
        [IO.File]::Delete((Join-Path $snapshot '.todograph-installation.json'))
        if ((Get-TodoGraphPluginHash $snapshot @(Get-TodoGraphPluginFiles $snapshot)) -cne $digest) { throw 'Original package changed while preparing its baseline.' }
    }
    $manifest = [IO.File]::ReadAllText((Join-Path $snapshot 'plugin.json')) | ConvertFrom-Json
    if ($manifest.id -cne $PluginId -or $manifest.runtimeMode -cne 'isolated-v1') { throw 'Only the explicitly migrated existing isolated package can be registered.' }
    foreach ($file in Get-TodoGraphPluginFiles $snapshot) {
        $relative = $file.Substring($snapshot.Length + 1)
        $installed = Join-Path $destination $relative
        Assert-TodoGraphPlainPluginPath $installed
        if (-not (Test-Path -LiteralPath $installed -PathType Leaf) -or
            (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -cne (Get-FileHash -LiteralPath $installed -Algorithm SHA256).Hash) { throw "Installed managed file differs from original baseline: $relative. No installed files changed." }
    }
    $metadata = Join-Path $destination '.todograph-installation.json'
    Assert-TodoGraphPlainPluginPath $metadata
    if (Test-Path -LiteralPath $metadata) {
        $binding = Get-TodoGraphInstalledPluginBinding $destination
        if ($null -ne $binding.projectId -or $null -ne $binding.projectName) { throw 'Registration cannot change existing project ownership.' }
    }
    $record = [ordered]@{ kind='TodoGraphBundledBaselineV1'; id=$PluginId; version=$manifest.version; sha256=$digest; snapshotSha256=$digest;
        destination=$destination; package=$snapshot; state='Prepared'; registeredAt=[DateTimeOffset]::UtcNow.ToString('o') }
    function Save-Registration($Value) {
        $temporary = $receipt + '.' + [Guid]::NewGuid().ToString('N') + '.tmp'
        $bytes = [Text.UTF8Encoding]::new($false).GetBytes(($Value | ConvertTo-Json -Depth 5))
        $stream = [IO.FileStream]::new($temporary, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
        try { $stream.Write($bytes, 0, $bytes.Length); $stream.Flush($true) } finally { $stream.Dispose() }
        if (Test-Path -LiteralPath $receipt) { [IO.File]::Replace($temporary, $receipt, [NullString]::Value) } else { [IO.File]::Move($temporary, $receipt) }
    }
    if ($previous -and $previous.state -ceq 'Completed') {
        if (-not [IO.File]::Exists($metadata)) { throw 'Registered binding disappeared; inspect instead of recreating it silently.' }
        return $previous
    }
    Save-Registration $record # Durable intent before the only installed-tree write.
    if (-not [IO.File]::Exists($metadata)) {
        $bytes = [Text.UTF8Encoding]::new($false).GetBytes('{"projectId":null,"projectName":null}')
        $temporary = Join-Path $transaction ('binding-' + [Guid]::NewGuid().ToString('N') + '.tmp')
        $stream = [IO.FileStream]::new($temporary, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
        try { $stream.Write($bytes, 0, $bytes.Length); $stream.Flush($true) } finally { $stream.Dispose() }
        [IO.File]::Move($temporary, $metadata) # Atomic create, never replace existing ownership.
    }
    $binding = Get-TodoGraphInstalledPluginBinding $destination
    if ($null -ne $binding.projectId -or $null -ne $binding.projectName) { throw 'Global binding was not confirmed.' }
    $record.state = 'Completed'; Save-Registration $record
    return [PSCustomObject]$record
}
