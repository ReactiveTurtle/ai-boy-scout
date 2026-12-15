param(
    [string]$SessionId = "manual-background-$([Guid]::NewGuid().ToString('N'))",
    [string]$PlaywrightModule = 'C:/Users/denis.aktuganov/AppData/Local/npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs',
    [string]$Output,
    [switch]$CaptureOnly
)
$ErrorActionPreference = 'Stop'
if ($env:BOY_SCOUT_VERIFY_SESSION) { throw 'Run this entry point directly; it acquires the verification lock itself.' }
if (-not (Test-Path -LiteralPath $PlaywrightModule -PathType Leaf)) { throw 'Pass -PlaywrightModule with an existing Playwright installation; no automatic installation or browser substitution.' }
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$env:PLAYWRIGHT_MODULE = [IO.Path]::GetFullPath($PlaywrightModule)
$env:WORKTREE_PROFILE_OUTPUT = if ($Output) { [IO.Path]::GetFullPath($Output) } else { Join-Path $root ('artifacts/worktree-loading/manual-' + [Guid]::NewGuid().ToString('N')) }
$command = if ($CaptureOnly) { 'node tests/BackgroundSnapshotsSmoke/capture-current.mjs' } else { 'node tests/BackgroundSnapshotsSmoke/installed-browser.mjs' }
& (Join-Path $root 'scripts/invoke-verify.ps1') -SessionId $SessionId -Command $command
exit $LASTEXITCODE
