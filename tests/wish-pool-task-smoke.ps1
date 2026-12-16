#requires -Version 7.5
$ErrorActionPreference='Stop'
if (!$env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
$root=[IO.Path]::GetFullPath(('artifacts/wish-pool-task-proof/'+[guid]::NewGuid().ToString('N')))
[IO.Directory]::CreateDirectory((Join-Path $root 'scripts'))|Out-Null
[IO.Directory]::CreateDirectory((Join-Path $root '.agent-work/wishes'))|Out-Null
[IO.File]::WriteAllText((Join-Path $root 'scripts/wishes.ps1'),'throw "Inert fixture; never call the real queue"')
[IO.File]::WriteAllText((Join-Path $root 'scripts/wish-pool.ps1'),@'
$ErrorActionPreference='Stop'
$dir=Join-Path (Split-Path $PSScriptRoot) '.agent-work/wishes'
if(Test-Path (Join-Path $dir 'pool.paused')) { return }
$lock=$null
try { $lock=[IO.File]::Open((Join-Path $dir 'pool.lock'),'OpenOrCreate','ReadWrite','None') }
catch [IO.IOException] { if(($_.Exception.HResult -band 0xffff) -in @(32,33)){return};throw }
try {
    [IO.File]::AppendAllText((Join-Path $dir 'starts.txt'),[string]$PID+"`n")
    do {
        if(Test-Path (Join-Path $dir 'crash')) { [IO.File]::Delete((Join-Path $dir 'crash')); throw 'Own injected dispatcher crash' }
        $temp=Join-Path $dir 'heartbeat.tmp'
        [IO.File]::WriteAllText($temp,(@{pid=$PID;updated=[DateTimeOffset]::UtcNow}|ConvertTo-Json -Compress))
        [IO.File]::Move($temp,(Join-Path $dir 'heartbeat.json'),$true)
        Start-Sleep -Milliseconds 200
    } until(Test-Path (Join-Path $dir 'pool.stop'))
} finally { $lock.Dispose() }
'@)
$taskScript=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../scripts/wish-pool-task.ps1'))
$queue=Join-Path $root '.agent-work/wishes'
function Check($Value,$Message) { if(!$Value){throw $Message} }
function Until([scriptblock]$Condition,[int]$Seconds=20) {
    $deadline=[DateTimeOffset]::UtcNow.AddSeconds($Seconds)
    do { if (& $Condition) { return };Start-Sleep -Milliseconds 250 } while([DateTimeOffset]::UtcNow -lt $deadline)
    throw 'Owned scheduled task did not reach the expected state before deadline.'
}
function Heartbeat { if(Test-Path (Join-Path $queue 'heartbeat.json')) { Get-Content (Join-Path $queue 'heartbeat.json') -Raw|ConvertFrom-Json } }
$installed=$false
try {
    $info=& $taskScript -Action Install -RepositoryRoot $root -NoStart
    $installed=$true
    Check ($info.installed -and $info.restartOnFailure -and $info.periodicRecovery) 'Missing restart/logon/repeated recovery policy.'
    & $taskScript -Action Start -RepositoryRoot $root|Out-Null
    Until { (Heartbeat).pid }
    $before=(Heartbeat).pid
    # A second launch may not acquire the singleton or create another dispatcher generation.
    & pwsh -NoLogo -NoProfile -File (Join-Path $root 'scripts/wish-pool.ps1')
    Check (@(Get-Content (Join-Path $queue 'starts.txt')).Count -eq 1) 'Duplicate dispatcher entered the queue.'
    [IO.File]::WriteAllText((Join-Path $queue 'crash'),'own fixture only')
    # Periodic trigger is the independent recovery safety net, including hosts where
    # Task Scheduler does not classify an action's nonzero exit as a restartable failure.
    Until { (Heartbeat).pid -and (Heartbeat).pid -ne $before } 150
    $after=(Heartbeat).pid
    Check (@(Get-Content (Join-Path $queue 'starts.txt')).Count -eq 2) 'Crash recovery spawned more than one replacement.'
    & $taskScript -Action Stop -RepositoryRoot $root|Out-Null
    $stopped=& $taskScript -Action Info -RepositoryRoot $root
    Check ($stopped.paused -and $stopped.state -eq 'Disabled') 'Explicit pause did not disable recovery.'
    $count=@(Get-Content (Join-Path $queue 'starts.txt')).Count
    & pwsh -NoLogo -NoProfile -File (Join-Path $root 'scripts/wish-pool.ps1')
    Check (@(Get-Content (Join-Path $queue 'starts.txt')).Count -eq $count) 'Paused queue restarted.'
    & $taskScript -Action Start -RepositoryRoot $root|Out-Null
    Until { (Heartbeat).pid -ne $after }
    @{passed=$true;realWindowsTaskScheduler=$true;ownFixtureOnly=$true;crashRecovery=$true;singleton=$true;pauseAndResume=$true;productionQueueTouched=$false;root=$root}|
        ConvertTo-Json|Set-Content (Join-Path $root 'result.json') -Encoding utf8
    Write-Host ('PASS real scheduled dispatcher restart / singleton / explicit pause-resume: '+$root)
} catch {
    if ($installed) {
        & $taskScript -Action Info -RepositoryRoot $root | ConvertTo-Json -Depth 6 | Set-Content (Join-Path $root 'failure-task.json') -Encoding utf8
    }
    throw
} finally {
    if ($installed) { & $taskScript -Action Remove -RepositoryRoot $root|Out-Null }
}
