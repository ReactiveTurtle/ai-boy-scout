#requires -Version 7.5
$ErrorActionPreference='Stop'
if (!$env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
$source=Split-Path $PSScriptRoot
$root=Join-Path $source ('artifacts/wish-pool-status-proof/'+[guid]::NewGuid().ToString('N'))
$scripts=Join-Path $root 'scripts';$queue=Join-Path $root '.agent-work/wishes'
[IO.Directory]::CreateDirectory($scripts)|Out-Null
[IO.Directory]::CreateDirectory($queue)|Out-Null
foreach($name in @('wish-pool.ps1','wish-pool-corrections.ps1','wish-pool-task.ps1','wish-pool-status.ps1','wishes.ps1','workspace-lock.ps1','wish-lock-lifecycle.ps1')) {
    Copy-Item (Join-Path $source ('scripts/'+$name)) (Join-Path $scripts $name)
}
git -C $root init --initial-branch=main | Out-Null
if($LASTEXITCODE){throw 'Own fixture git init failed.'}
function Check($Value,$Message){if(!$Value){throw $Message}}
function Heartbeat([int]$Age=0,[string[]]$Issues=@()) {
    [IO.File]::WriteAllText((Join-Path $queue 'pool.status'),(@{pid=$PID;updated=[DateTimeOffset]::UtcNow.AddSeconds(-$Age);issues=$Issues}|ConvertTo-Json -Compress))
}
. (Join-Path $scripts 'wish-pool-status.ps1')
$task=Join-Path $scripts 'wish-pool-task.ps1';$dispatcher=Join-Path $scripts 'wish-pool.ps1'
$stop=Join-Path $queue 'pool.stop';$paused=Join-Path $queue 'pool.paused';$status=Join-Path $queue 'pool.status'
# Execute the real production entry point; no queued wishes exist and native API is never called.
[IO.File]::WriteAllText($stop,'old explicit stop')
& $dispatcher -Once | Out-Null
Check ((Test-Path $stop) -and !(Test-Path $status)) 'Dispatcher cleared an existing Stop or entered a paused queue.'
[IO.File]::Delete($stop);[IO.File]::WriteAllText($paused,'explicit pause')
& $dispatcher -Once | Out-Null
Check (!(Test-Path $status)) 'Paused dispatcher entered the queue.'
[IO.File]::Delete($paused)
$lease=[IO.File]::Open((Join-Path $queue 'pool.lock'),'OpenOrCreate','ReadWrite','None')
try {
    & $dispatcher -Once | Out-Null
    Check (!(Test-Path $status)) 'A duplicate dispatcher acquired the queue.'
    Heartbeat
    $running=Get-WishPoolStatus -Root $root -Items @()
    Check ($running.processor.state -eq 'Running' -and !$running.supervision.installed) 'Fresh owned heartbeat/held lock was not running.'
    Heartbeat -Age 120
    # This fixture process may be younger than the stale heartbeat: that is an
    # unconfirmed owner (Unknown), not permission to claim Running or PID identity.
    Check ((Get-WishPoolStatus -Root $root -Items @()).processor.state -in @('Degraded','Unknown')) 'Stale heartbeat appeared healthy.'
    Heartbeat -Issues @('Own controlled API failure')
    Check ((Get-WishPoolStatus -Root $root -Items @()).processor.state -eq 'Degraded') 'A dispatcher error appeared healthy.'
    Heartbeat -Age -120
    Check ((Get-WishPoolStatus -Root $root -Items @()).processor.state -eq 'Degraded') 'Future heartbeat appeared healthy.'
    [IO.File]::WriteAllText($status,'{')
    Check ((Get-WishPoolStatus -Root $root -Items @()).processor.state -eq 'Unknown') 'Corrupt heartbeat became an empty success.'
} finally {$lease.Dispose()}
Heartbeat
Check ((Get-WishPoolStatus -Root $root -Items @()).processor.state -eq 'Stopped') 'Free lock with stale process metadata appeared running.'
[IO.File]::WriteAllText($paused,'explicit pause')
Check ((Get-WishPoolStatus -Root $root -Items @()).processor.state -eq 'Paused') 'Persistent pause was lost.'
[IO.File]::Delete($paused)
$unavailable=& {
    function Get-ScheduledTask { throw [UnauthorizedAccessException]::new('Own controlled Task Scheduler access denial') }
    Get-WishPoolStatus -Root $root -Items @()
}
Check ($null -eq $unavailable.supervision -and $unavailable.supervisionError -match 'controlled') 'Scheduler access failure was misreported as NotInstalled.'
$empty=& (Join-Path $scripts 'wishes.ps1') status -Json | ConvertFrom-Json
Check ($empty.contract -eq 'wish-queue-status-v1' -and $empty.total -eq 0 -and $empty.tasks.Count -eq 0) 'Empty owner CLI projection was invalid.'
& $dispatcher -Once | Out-Null
Check ((Test-Path $status)) 'Actual dispatcher did not complete an empty own cycle.'
@{passed=$true;actualDispatcherEntry=$true;stopPreserved=$true;singleton=$true;heartbeatStates=$true;schedulerUnavailable=$true;emptyOwnerCli=$true;productionQueueTouched=$false;nativeCalls=0} |
    ConvertTo-Json | Set-Content (Join-Path $root 'result.json') -Encoding utf8
Write-Host ('PASS actual dispatcher stop/singleton/status/unavailable scheduler: '+$root)
