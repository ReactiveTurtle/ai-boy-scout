# Public read projection of the existing queue owner, not a second registry.
function Get-WishPoolStatus {
    param([string]$Root,[object[]]$Items,[int]$Limit=20,[int]$Offset=0,[string]$Status,[int]$Id)
    if ($Status -and $Status -notin @('new','active','waiting','review','done')) { throw 'Неизвестный статус очереди.' }
    $directory=Join-Path $Root '.agent-work/wishes'
    $statusPath=Join-Path $directory 'pool.status'
    $processor=[ordered]@{state='Stopped';pid=$null;updatedAt=$null;issues=@();error=$null;paused=[IO.File]::Exists((Join-Path $directory 'pool.paused'))}
    $busy=$false; $lease=$null
    try {
        if ([IO.File]::Exists((Join-Path $directory 'pool.lock'))) {
            try { $lease=[IO.File]::Open((Join-Path $directory 'pool.lock'),'Open','ReadWrite','None') }
            catch [IO.IOException] { if (($_.Exception.HResult -band 0xffff) -in @(32,33)) { $busy=$true } else { throw } }
        }
        if ([IO.File]::Exists($statusPath)) {
            if ((Get-Item -LiteralPath $statusPath).Length -gt 65536) { throw 'Heartbeat превышает допустимый размер.' }
            $heartbeat=[IO.File]::ReadAllText($statusPath)|ConvertFrom-Json -DateKind String
            $updated=[DateTimeOffset]::Parse($heartbeat.updated)
            $processor.pid=$heartbeat.pid; $processor.updatedAt=$updated; $processor.issues=@($heartbeat.issues)
            $process=Get-Process -Id $heartbeat.pid -ErrorAction SilentlyContinue
            $alive=$process -and $process.ProcessName -in @('pwsh','powershell') -and $process.StartTime.ToUniversalTime() -le $updated.UtcDateTime
            if ($busy -and $alive) {
                $fresh=$updated -ge [DateTimeOffset]::UtcNow.AddSeconds(-90) -and $updated -le [DateTimeOffset]::UtcNow.AddSeconds(5)
                $processor.state=if ($fresh -and !$processor.issues.Count) {'Running'} else {'Degraded'}
            } elseif ($busy) { $processor.state='Unknown';$processor.error='Блокировка занята, но владелец heartbeat не подтверждён.' }
        } elseif ($busy) { $processor.state='Starting' }
        if ($processor.paused) { $processor.state=if ($busy) {'Stopping'} else {'Paused'} }
    } catch { $processor.state='Unknown';$processor.error=$_.Exception.Message }
    finally { if ($lease) { $lease.Dispose() } }
    $task=$null; $taskError=$null
    try { $task=& (Join-Path $PSScriptRoot 'wish-pool-task.ps1') -Action Info -RepositoryRoot $Root }
    catch { $taskError=$_.Exception.Message }
    $filtered=@($Items|Where-Object { (!$Status -or $_.Status -eq $Status) -and (!$Id -or $_.Id -eq $Id) }|Sort-Object Id -Descending)
    $rows=@($filtered|Select-Object -Skip $Offset -First $Limit|ForEach-Object {
        [ordered]@{id=$_.Id;title=$_.Title;status=$_.Status;agent=$_.Agent;session=$_.Session;branch=$_.Branch;worktree=$_.Worktree;commit=$_.Commit}
    })
    return [ordered]@{contract='wish-queue-status-v1';observedAt=[DateTimeOffset]::UtcNow;processor=$processor;
        supervision=$task;supervisionError=$taskError;total=$filtered.Count;nextOffset=$(if ($Offset+$rows.Count -lt $filtered.Count) {$Offset+$rows.Count} else {$null});
        counts=@{new=@($Items|Where-Object Status -eq new).Count;active=@($Items|Where-Object Status -eq active).Count;waiting=@($Items|Where-Object Status -eq waiting).Count};
        slots=@(foreach($number in 1..3) { $owner=@($Items|Where-Object {$_.Status -eq 'active' -and $_.Agent -ceq "pool-$number"});@{agent="pool-$number";taskIds=@($owner|ForEach-Object Id)} });tasks=$rows}
}
