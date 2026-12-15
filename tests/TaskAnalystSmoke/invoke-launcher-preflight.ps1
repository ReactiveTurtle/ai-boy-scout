param([switch]$RunOriginal)
$ErrorActionPreference = 'Stop'
if (-not $env:BOY_SCOUT_VERIFY_SESSION -or -not $env:BOY_SCOUT_UPDATE_SESSION) { throw 'Use invoke-update.ps1 (update then verification locks).' }
$root = (Get-Location).Path
$output = Join-Path $root ('artifacts/launcher-preflight-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $output | Out-Null
$production = Get-ScheduledTask -TaskName 'TodoGraph.Api' -ErrorAction Stop
$name = 'TodoGraph.Api.Preflight.' + [Guid]::NewGuid().ToString('N')
$probe = Join-Path $PSScriptRoot 'launcher-preflight.ps1'
$log = Join-Path $output 'scheduled-context.log'
$runArgument = if ($RunOriginal) { ' -RunOriginal' } else { '' }
$action = New-ScheduledTaskAction -Execute $production.Actions[0].Execute -Argument "-NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File `"$probe`" -OutputPath `"$log`"$runArgument" -WorkingDirectory $root
$settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Minutes 1)
try {
    Export-ScheduledTask -TaskName 'TodoGraph.Api' | Set-Content -LiteralPath (Join-Path $output 'production-task.xml') -Encoding UTF8
    Register-ScheduledTask -TaskName $name -Action $action -Principal $production.Principal -Settings $settings | Out-Null
    $started = Get-Date
    Start-ScheduledTask -TaskName $name
    $deadline = $started.AddSeconds(35)
    do {
        Start-Sleep -Milliseconds 200
        $task = Get-ScheduledTask -TaskName $name
        $info = Get-ScheduledTaskInfo -TaskName $name
    } while ((($info.LastRunTime -lt $started.AddSeconds(-1)) -or $task.State -eq 'Running') -and (Get-Date) -lt $deadline)
    $info | Select-Object LastRunTime,LastTaskResult | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $output 'result.json') -Encoding UTF8
    if (Test-Path -LiteralPath $log) { Get-Content -LiteralPath $log }
    Write-Host "Launcher prerequisite evidence: $output"
    if ($info.LastTaskResult -ne 0 -or $task.State -eq 'Running') { throw "Scheduled prerequisite probe failed: $($info.LastTaskResult)" }
} finally {
    if (Get-ScheduledTask -TaskName $name -ErrorAction SilentlyContinue) {
        Stop-ScheduledTask -TaskName $name -ErrorAction SilentlyContinue
        Unregister-ScheduledTask -TaskName $name -Confirm:$false
    }
}
