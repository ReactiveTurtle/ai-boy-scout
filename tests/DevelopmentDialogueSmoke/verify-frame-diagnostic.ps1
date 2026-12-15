param([switch]$CapturePaths)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use scripts/invoke-verify.ps1.' }
$output = [IO.Path]::GetFullPath('artifacts/coordinator-frame-diagnostic-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $output | Out-Null
& ./tests/ProjectScreenChromeProbe/desktop.ps1 -Output (Join-Path $output 'desktop.json')
. ./tests/ProjectScreenChromeProbe/process.ps1
$arguments = 'tests/DevelopmentDialogueSmoke/frame-diagnostic.mjs "' + $output + '"'
if ($CapturePaths) { $arguments += ' --capture-paths' }
$receipt = Invoke-OwnedProbeProcess -Arguments $arguments -Output $output -TimeoutMilliseconds 300000
Write-Output ('Frame diagnostic evidence: ' + $output)
Get-Content -LiteralPath (Join-Path $output 'probe.stdout.log')
Get-Content -LiteralPath (Join-Path $output 'probe.stderr.log')
exit $receipt.exitCode
