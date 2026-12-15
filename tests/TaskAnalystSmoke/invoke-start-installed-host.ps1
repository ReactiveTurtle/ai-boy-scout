$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION -or -not $env:BOY_SCOUT_UPDATE_SESSION) { throw 'Use invoke-update.ps1.' }
$task = Get-ScheduledTask -TaskName 'TodoGraph.Api' -ErrorAction Stop
if ($task.State -eq 'Running') { throw 'Production task is already running; no duplicate startup.' }
Start-ScheduledTask -TaskName 'TodoGraph.Api'
$deadline = (Get-Date).AddSeconds(45)
do {
    try {
        $health = Invoke-RestMethod -Uri 'http://127.0.0.1:5207/api/health' -TimeoutSec 2
        $ui = Invoke-WebRequest -Uri 'http://127.0.0.1:5207/' -UseBasicParsing -TimeoutSec 2
        if ($health.status -eq 'ok' -and $ui.StatusCode -eq 200 -and (Get-ScheduledTask -TaskName 'TodoGraph.Api').State -eq 'Running') {
            Write-Host 'PASS: production Scheduled Task Running, installed API/UI HTTP-ready. No fallback/republish/analysis action.'
            exit 0
        }
    } catch { }
    Start-Sleep -Milliseconds 300
} while ((Get-Date) -lt $deadline)
Get-ScheduledTaskInfo -TaskName 'TodoGraph.Api' | Select-Object LastRunTime,LastTaskResult | Format-List
throw 'Production task startup did not become HTTP-ready; no further retry.'
