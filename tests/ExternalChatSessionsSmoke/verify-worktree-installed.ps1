param(
    [Parameter(Mandatory = $true)][Guid]$ProjectId,
    [Parameter(Mandatory = $true)][string]$Directory,
    [Parameter(Mandatory = $true)][ValidatePattern('^ses_[A-Za-z0-9_]+$')][string]$NativeSessionId,
    [switch]$ApiOnly,
    [switch]$ExpectDifferentDirectories
)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
if (-not [IO.Path]::IsPathRooted($Directory)) { throw 'Pass the existing absolute worktree root.' }
$oldProject = $env:TODOGRAPH_PROJECT_ID; $oldDirectory = $env:TODOGRAPH_WORKTREE
try {
    $env:TODOGRAPH_PROJECT_ID = $ProjectId.ToString('D'); $env:TODOGRAPH_WORKTREE = $Directory
    $arguments = @($NativeSessionId)
    if ($ApiOnly) { $arguments += '--api-only' }
    if ($ExpectDifferentDirectories) { $arguments += '--expect-different-directories' }
    node tests/ExternalChatSessionsSmoke/installed-browser.mjs @arguments
    $code = $LASTEXITCODE
}
finally { $env:TODOGRAPH_PROJECT_ID = $oldProject; $env:TODOGRAPH_WORKTREE = $oldDirectory }
exit $code
