param(
    [string]$SessionId = "manual-minimal-composer-$([Guid]::NewGuid().ToString('N'))",
    [string]$Target = 'artifacts/plugin-discovery/installed-target-89b3.json',
    [string]$Output = "artifacts/plugin-discovery/minimal-composer-replay-$([Guid]::NewGuid().ToString('N'))"
)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$targetPath = [IO.Path]::GetFullPath((Join-Path $root $Target)).Replace("'", "''")
$outputPath = [IO.Path]::GetFullPath((Join-Path $root $Output)).Replace("'", "''")
& (Join-Path $root 'scripts/invoke-verify.ps1') -SessionId $SessionId -Command "node tests/RemarksPluginSmoke/installed.mjs --target '$targetPath' --output '$outputPath' --minimal-composer"
exit $LASTEXITCODE
