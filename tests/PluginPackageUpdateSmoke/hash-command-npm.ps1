param([Parameter(Mandatory=$true)][string]$SessionId,[Parameter(Mandatory=$true)][string]$Output)
$ErrorActionPreference='Stop'
if ($Output -notmatch '^[a-zA-Z0-9_./:-]+$') { throw 'Use an owned simple output path.' }
# Run this entry through npm exec --call, outside verify. The wrapper obtains the
# real lock; the test deliberately retains npm's inherited module search path.
& (Join-Path $PSScriptRoot '../../scripts/invoke-verify.ps1') -SessionId $SessionId -Command "& './tests/PluginPackageUpdateSmoke/hash-command-scope.ps1' -Output '$Output'"
exit $LASTEXITCODE
