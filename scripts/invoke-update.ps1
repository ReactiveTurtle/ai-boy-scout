param(
    [ValidatePattern('\S')]
    [string]$SessionId = "local-update-$([Guid]::NewGuid().ToString('N'))",

    [Parameter(Mandatory = $true)]
    [ValidateNotNullOrEmpty()]
    [string]$Command,

    [ValidateSet('Exclusive', 'Shared')]
    [string]$Mode = 'Exclusive'
)

$ErrorActionPreference = 'Stop'
if ($env:BOY_SCOUT_VERIFY_SESSION -or $env:BOY_SCOUT_UPDATE_SESSION -or $env:BOY_SCOUT_PLUGIN_UPDATE_SESSION) {
    throw 'Start updates outside invoke-verify/invoke-update. Lock order must be update, then build/test.'
}
$repositoryRoot = Split-Path -Parent $PSScriptRoot
$artifactsDirectory = Join-Path $repositoryRoot 'artifacts'
[System.IO.Directory]::CreateDirectory($artifactsDirectory) | Out-Null
$lockPath = Join-Path $artifactsDirectory 'todograph-update.lock'
. (Join-Path $PSScriptRoot 'workspace-lock.ps1')
. (Join-Path $PSScriptRoot 'wish-lock-lifecycle.ps1')
$lock = $null
$operation = $null
$exitCode = 1

Write-Host "TodoGraph update requested by session '$SessionId' (PID $PID)."
try {
    $operation=New-WorkspaceOperation -Root $repositoryRoot -LockPath $lockPath -SessionId $SessionId -Command $Command
    $observer={param($event) Update-WorkspaceOperation $operation $event.phase $event $null}
    $lock = Enter-WorkspaceQueueLock -LockPath $lockPath -SessionId $SessionId `
        -Command $Command -Description 'TodoGraph update' -Mode $Mode -RequestId $operation.data.requestId -Observer $observer
    Update-WorkspaceOperation $operation Delegating $null $null
    $env:BOY_SCOUT_UPDATE_SESSION = $SessionId
    $env:BOY_SCOUT_UPDATE_MODE = $Mode
    $env:BOY_SCOUT_LOCK_PARENT = $operation.data.requestId
    & (Join-Path $PSScriptRoot 'invoke-verify.ps1') -SessionId $SessionId -Command $Command
    $exitCode = $LASTEXITCODE
} finally {
    Remove-Item Env:BOY_SCOUT_UPDATE_SESSION -ErrorAction SilentlyContinue
    Remove-Item Env:BOY_SCOUT_UPDATE_MODE -ErrorAction SilentlyContinue
    Remove-Item Env:BOY_SCOUT_LOCK_PARENT -ErrorAction SilentlyContinue
    try { Close-WorkspaceOperation $operation $exitCode }
    finally {
    if ($null -ne $lock) {
        $lock.Dispose()
        Write-Host "TodoGraph update lock released by session '$SessionId'."
    }
    }
}

exit $exitCode
