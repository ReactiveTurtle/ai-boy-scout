param(
    [string]$SessionId = "manual-long-paths-$([Guid]::NewGuid().ToString('N'))",
    [string]$Target = 'artifacts/git-long-paths-target-35158.json',
    [string]$Output = "artifacts/git-long-paths-installed-$([Guid]::NewGuid().ToString('N'))"
)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$targetPath = [IO.Path]::GetFullPath((Join-Path $root $Target)).Replace("'", "''")
$outputPath = [IO.Path]::GetFullPath((Join-Path $root $Output)).Replace("'", "''")
& (Join-Path $root 'scripts/invoke-verify.ps1') -SessionId $SessionId -Command "node tests/GitLongPathsSmoke/installed.mjs '$targetPath' '$outputPath'"
exit $LASTEXITCODE
