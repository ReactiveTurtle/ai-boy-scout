# Host/updater orchestration of the existing local named-pipe restart admission.
# No plugin replacement, process Stop or independent launch registry.
function Invoke-TodoGraphRestartClient {
    param([string]$HostDll, [string]$Action, [string]$SessionId, [Guid]$OperationId,
        [string]$PluginId, [string]$Version, [string]$SecondPluginId, [string]$SecondVersion)
    $arguments = @($HostDll, 'plugin-maintenance', '--action', $Action, '--session-id', $SessionId,
        '--operation-id', $OperationId.ToString('D'))
    if ($Action -in @('RestartPrepare','RestartRecoverPrepare')) {
        $arguments += @('--plugin-id', $PluginId, '--expected-version', $Version,
            '--second-plugin-id', $SecondPluginId, '--second-expected-version', $SecondVersion)
    }
    $output = @(& dotnet.exe @arguments 2>&1 | ForEach-Object { "$_" })
    $code = $LASTEXITCODE
    foreach ($line in $output) { Write-Host $line }
    [pscustomobject]@{ ExitCode = $code; Output = ($output -join "`n") }
}

function Enter-TodoGraphRestartAdmission {
    param([string]$HostDll, [string]$SessionId, [Guid]$OperationId,
        [string]$PluginId, [string]$Version, [string]$SecondPluginId, [string]$SecondVersion, [switch]$RetirementRecovery)
    if ($env:BOY_SCOUT_UPDATE_SESSION -cne $SessionId -or $env:BOY_SCOUT_VERIFY_SESSION -cne $SessionId -or
        $env:BOY_SCOUT_UPDATE_MODE -cne 'Exclusive' -or $OperationId -eq [Guid]::Empty) {
        throw 'Restart admission requires the standard updater and its own Exclusive update/build leases.'
    }
    if (!(Test-Path -LiteralPath $HostDll -PathType Leaf)) { throw 'Installed maintenance client is missing; host was not stopped.' }
    if (![Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes($HostDll)).Contains('PluginMaintenanceClient')) {
        throw 'Installed AppHost has no client-only maintenance entrypoint; host was not stopped.'
    }
    $hostAssembly = Join-Path ([IO.Path]::GetDirectoryName($HostDll)) 'TodoGraph.Plugins.Host.dll'
    if (!(Test-Path -LiteralPath $hostAssembly -PathType Leaf) -or
        ![Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes($hostAssembly)).Contains('PluginRestartController')) {
        throw 'Installed host does not support restart admission; host was not stopped. No fallback.'
    }
    if ($RetirementRecovery -and ![Text.Encoding]::UTF8.GetString([IO.File]::ReadAllBytes($hostAssembly)).Contains('PrepareRetirementRecoveryRestartAsync')) {
        throw 'Installed host does not support addressed retirement recovery admission. Host was not stopped; preserve the original pair journal.'
    }
    $action = if ($RetirementRecovery) { 'RestartRecoverPrepare' } else { 'RestartPrepare' }
    $result = Invoke-TodoGraphRestartClient -HostDll $HostDll -Action $action -SessionId $SessionId -OperationId $OperationId `
        -PluginId $PluginId -Version $Version -SecondPluginId $SecondPluginId -SecondVersion $SecondVersion
    if ($result.ExitCode -ne 0 -or $result.Output -cnotmatch '(?m)^RestartPrepared:') {
        throw "Restart admission is not confirmed. Host was not stopped; reconcile original RestartStatus $OperationId."
    }
}

function Undo-TodoGraphRestartAdmission {
    param([string]$HostDll, [string]$SessionId, [Guid]$OperationId)
    # A lost Prepare reply permits only Status, not another Prepare/new UUID.
    $deadline = [DateTimeOffset]::UtcNow.AddSeconds(40)
    do {
        $status = Invoke-TodoGraphRestartClient -HostDll $HostDll -Action RestartStatus -SessionId $SessionId -OperationId $OperationId
        if ($status.ExitCode -ne 0) { throw "RestartStatus $OperationId is unavailable. Preserve the operation; no automatic replay." }
        if ($status.Output -cmatch '(?m)^(RestartFailed|RestartCancelled):') { return }
        if ($status.Output -cmatch '(?m)^RestartPrepared:') {
            $cancel = Invoke-TodoGraphRestartClient -HostDll $HostDll -Action RestartCancel -SessionId $SessionId -OperationId $OperationId
            if ($cancel.ExitCode -ne 0 -or $cancel.Output -cnotmatch '(?m)^RestartCancelled:') { throw "Addressed RestartCancel $OperationId is not confirmed." }
            return
        }
        if ($status.Output -cnotmatch '(?m)^(RestartPreparing|RestartCancelling):') { throw "Unexpected RestartStatus $OperationId; no cancellation or retry was guessed." }
        Start-Sleep -Milliseconds 250
    } while ([DateTimeOffset]::UtcNow -lt $deadline)
    throw "Restart admission $OperationId is still pending. Host was not stopped; inspect its original Status."
}
