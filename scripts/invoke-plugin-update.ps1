param(
    [ValidatePattern('\S')]
    [string]$SessionId = "local-plugin-update-$([Guid]::NewGuid().ToString('N'))",

    [Parameter(Mandatory = $true)]
    [ValidatePattern('^[a-z][a-z0-9-]{1,63}$')]
    [string]$PluginId,

    [string]$BuildCommand,

    [Parameter(Mandatory = $true)]
    [ValidateNotNullOrEmpty()]
    [string]$Command
)

$ErrorActionPreference = 'Stop'
if ($env:BOY_SCOUT_VERIFY_SESSION -or $env:BOY_SCOUT_UPDATE_SESSION -or $env:BOY_SCOUT_PLUGIN_UPDATE_SESSION) {
    throw 'Start plugin maintenance outside verify/update/plugin wrappers. Lock order: plugin ID, shared deployment admission, then build/test.'
}
$repositoryRoot = Split-Path -Parent $PSScriptRoot
$artifactsDirectory = Join-Path $repositoryRoot 'artifacts'
$pluginLocks = Join-Path $artifactsDirectory 'plugin-update-locks'
[System.IO.Directory]::CreateDirectory($pluginLocks) | Out-Null
. (Join-Path $PSScriptRoot 'workspace-lock.ps1')
. (Join-Path $PSScriptRoot 'wish-lock-lifecycle.ps1')
$pluginLock = $null
$admission = $null
$operation = $null
$exitCode = 1
try {
    $pluginLock = Enter-WorkspaceQueueLock -LockPath (Join-Path $pluginLocks "$PluginId.lock") `
        -SessionId $SessionId -Command $Command -Description "Plugin '$PluginId' update"
    # Same file and FIFO protocol as full updates, including already-running legacy updaters.
    # Shared holders run concurrently; an earlier queued full update fences new admission.
    $gatePath=Join-Path $artifactsDirectory 'todograph-update.lock'
    $operation=New-WorkspaceOperation -Root $repositoryRoot -LockPath $gatePath -SessionId $SessionId -Command "Plugin ${PluginId}: $Command"
    $observer={param($event) Update-WorkspaceOperation $operation $event.phase $event $null}
    $admission = Enter-WorkspaceQueueLock -LockPath $gatePath `
        -SessionId $SessionId -Command "Plugin ${PluginId}: $Command" -Description 'TodoGraph deployment admission' -Mode Shared -RequestId $operation.data.requestId -Observer $observer
    Update-WorkspaceOperation $operation Delegating $null $null
    $env:BOY_SCOUT_PLUGIN_UPDATE_SESSION = $SessionId
    $env:BOY_SCOUT_PLUGIN_UPDATE_ID = $PluginId
    $env:BOY_SCOUT_LOCK_PARENT = $operation.data.requestId
    $exitCode = 0
    if (-not [string]::IsNullOrWhiteSpace($BuildCommand)) {
        & (Join-Path $PSScriptRoot 'invoke-verify.ps1') -SessionId $SessionId -Command $BuildCommand
        $exitCode = $LASTEXITCODE
    }
    if ($exitCode -eq 0) {
        Update-WorkspaceOperation $operation Executing $null $null
        # Compilation must stay in BuildCommand. Command consumes a validated immutable artifact;
        # runtime drain/publication/readiness must not hold the shared build/test outputs hostage.
        Push-Location -LiteralPath $repositoryRoot
        try {
            $global:LASTEXITCODE = 0
            & ([scriptblock]::Create($Command))
            $succeeded = $?
            $exitCode = $LASTEXITCODE
            if (-not $succeeded -and $exitCode -eq 0) { $exitCode = 1 }
        } finally { Pop-Location }
    }
} finally {
    Remove-Item Env:BOY_SCOUT_PLUGIN_UPDATE_ID -ErrorAction SilentlyContinue
    Remove-Item Env:BOY_SCOUT_PLUGIN_UPDATE_SESSION -ErrorAction SilentlyContinue
    Remove-Item Env:BOY_SCOUT_LOCK_PARENT -ErrorAction SilentlyContinue
    try { Close-WorkspaceOperation $operation $exitCode }
    finally {
    if ($null -ne $admission) { $admission.Dispose() }
    if ($null -ne $pluginLock) {
        $pluginLock.Dispose()
        Write-Host "Plugin '$PluginId' maintenance locks released by session '$SessionId'."
    }
    }
}
exit $exitCode
