$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'todograph-launcher-log.ps1')
$todo = Get-TodoGraphLogDirectory
$inbox = Join-Path $env:LOCALAPPDATA 'AInbox\logs'
$health = Invoke-RestMethod 'http://127.0.0.1:5207/api/health' -TimeoutSec 5
if ($health.status -ne 'ok') { throw 'TodoGraph health failed.' }
$ainbox = Invoke-WebRequest 'http://127.0.0.1:5218/health' -UseBasicParsing -TimeoutSec 5
if ($ainbox.StatusCode -ne 200) { throw 'AInbox health failed.' }
if (Test-Path -LiteralPath (Join-Path $todo 'api.log')) { throw 'Legacy TodoGraph log still exists.' }
$hostFiles = @(Get-ChildItem -LiteralPath $todo -File -Filter 'host-*.log')
$launcherFiles = @(Get-ChildItem -LiteralPath $todo -File -Filter 'launcher*.log')
$serviceFiles = @(Get-ChildItem -LiteralPath $inbox -File | Where-Object { $_.Name -eq 'service' -or $_.Name -like 'service.*' })
function Read-LiveLogMetadata {
    param($File)
    $stream = [IO.File]::Open($File.FullName, [IO.FileMode]::Open, [IO.FileAccess]::Read, ([IO.FileShare]::ReadWrite -bor [IO.FileShare]::Delete))
    try { [pscustomobject]@{ FullName=$File.FullName; Length=$stream.Length; LastWriteTimeUtc=$File.LastWriteTimeUtc } } finally { $stream.Dispose() }
}
$hostFiles = @($hostFiles | ForEach-Object { Read-LiveLogMetadata $_ })
$launcherFiles = @($launcherFiles | ForEach-Object { Read-LiveLogMetadata $_ })
$serviceFiles = @($serviceFiles | ForEach-Object { Read-LiveLogMetadata $_ })
if (-not $hostFiles.Count -or $hostFiles.Count -gt 8 -or $launcherFiles.Count -gt 2 -or -not $serviceFiles.Count -or $serviceFiles.Count -gt 10) { throw 'Managed log count failed.' }
if (@($serviceFiles | Where-Object Length -gt 52428800).Count) { throw 'AInbox log size failed.' }
if (@($launcherFiles | Where-Object Length -gt 52428800).Count) { throw 'Launcher log size failed.' }
if (-not @($hostFiles | Where-Object Length -gt 0).Count -or -not @($serviceFiles | Where-Object Length -gt 0).Count) { throw 'Active managed logs are empty.' }
# Serilog may exceed its threshold by one complete structured event.
Write-Host 'PASS: both services healthy, legacy log absent, bounded managed files present.'
@($hostFiles) + @($launcherFiles) + @($serviceFiles) | Select-Object FullName,Length,LastWriteTimeUtc
Get-PSDrive C,D | Select-Object Name,Free,Used
