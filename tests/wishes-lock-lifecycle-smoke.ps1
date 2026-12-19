#requires -Version 7.5
$ErrorActionPreference='Stop'
if (!$env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
$source=Split-Path $PSScriptRoot
$proof=Join-Path $source ('artifacts/wishes-lock-proof/'+[guid]::NewGuid().ToString('N'))
$repo=Join-Path $proof 'repo'
[void][IO.Directory]::CreateDirectory((Join-Path $repo 'scripts'))
foreach ($name in @('wishes.ps1','workspace-lock.ps1','wish-lock-lifecycle.ps1','wish-pool-status.ps1','wish-pool-task.ps1','invoke-verify.ps1','invoke-update.ps1','invoke-plugin-update.ps1')) {
    Copy-Item (Join-Path $source "scripts/$name") (Join-Path $repo "scripts/$name")
}
function Check($ok,$message) { if (!$ok) { throw $message } }
function Await([scriptblock]$condition,[string]$message) {
    $timer=[Diagnostics.Stopwatch]::StartNew()
    while (!(& $condition)) { if ($timer.Elapsed.TotalSeconds -gt 40) { throw $message }; Start-Sleep -Milliseconds 150 }
}
function GitFixture { & git -C $repo @args; if ($LASTEXITCODE) { throw "Git fixture: $args" } }
GitFixture init -q -b main
GitFixture config user.name fixture
GitFixture config user.email fixture@example.invalid
@('/.agent-work/','/artifacts/') | Set-Content (Join-Path $repo '.gitignore')
GitFixture add .
GitFixture commit -qm base
$cli=Join-Path $repo 'scripts/wishes.ps1'
foreach ($number in 1..7) { & $cli add -Title "Lock fixture $number" | Out-Null }
$one=& $cli claim -Id 1 -Session ses_one -Agent pool-1
$two=& $cli claim -Id 2 -Session ses_two -Agent pool-2
$children=[Collections.Generic.List[object]]::new()
function Spawn([string]$name,[string]$session,[string]$command,[string]$wrapper='invoke-verify.ps1',[string]$engine='pwsh') {
    $info=[Diagnostics.ProcessStartInfo]::new($engine)
    $info.UseShellExecute=$false;$info.CreateNoWindow=$true
    $info.RedirectStandardOutput=$true;$info.RedirectStandardError=$true
    foreach ($marker in @('BOY_SCOUT_VERIFY_SESSION','BOY_SCOUT_UPDATE_SESSION','BOY_SCOUT_UPDATE_MODE','BOY_SCOUT_PLUGIN_UPDATE_SESSION','BOY_SCOUT_LOCK_PARENT')) { [void]$info.Environment.Remove($marker) }
    foreach ($arg in @('-NoProfile','-File',(Join-Path $repo "scripts/$wrapper"),'-SessionId',$session,'-Command',$command)) { $info.ArgumentList.Add($arg) }
    if ($wrapper -eq 'invoke-plugin-update.ps1') { $info.ArgumentList.Add('-PluginId');$info.ArgumentList.Add($name) }
    $process=[Diagnostics.Process]::Start($info)
    $child=@{name=$name;process=$process;output=$process.StandardOutput.ReadToEndAsync();error=$process.StandardError.ReadToEndAsync()}
    $children.Add($child)
    return $child
}
function FinishChild($child,[int]$expected=0) {
    Check ($child.process.WaitForExit(40000)) "Fixture child hung: $($child.name)"
    $out=$child.output.GetAwaiter().GetResult();$err=$child.error.GetAwaiter().GetResult()
    [IO.File]::WriteAllText((Join-Path $proof "$($child.name).out.txt"),$out)
    [IO.File]::WriteAllText((Join-Path $proof "$($child.name).err.txt"),$err)
    Check ($child.process.ExitCode -eq $expected) "Fixture $($child.name) exit $($child.process.ExitCode), expected $expected. $err"
}
function Hold([string]$name) {
    $ready=Join-Path $proof "$name.ready";$release=Join-Path $proof "$name.release"
    $command="[IO.File]::WriteAllText('$ready','ready'); `$limit=[DateTime]::UtcNow.AddSeconds(90); while (![IO.File]::Exists('$release')) { if ([DateTime]::UtcNow -gt `$limit) { throw 'Own fixture release timeout' }; Start-Sleep -Milliseconds 100 }"
    $child=Spawn $name "fixture_$name" $command
    Await { Test-Path $ready } "Holder $name did not execute."
    return @{child=$child;release=$release}
}
function Release($holder) { [IO.File]::WriteAllText($holder.release,'release'); FinishChild $holder.child }
try {
    $holder=Hold holder
    $ranOne=Join-Path $proof 'one.ran';$ranTwo=Join-Path $proof 'two.ran'
    $commandOne="[IO.File]::AppendAllText('$ranOne','1')"
    $first=Spawn first ses_one $commandOne
    Await { (& $cli list -Id 1).Status -eq 'blocked' } 'First waiter did not release executor slot.'
    $second=Spawn second ses_two "[IO.File]::AppendAllText('$ranTwo','2')"
    Await { (& $cli list -Id 2).Status -eq 'blocked' } 'Second waiter not blocked.'
    Await { (& $cli check-block -Id 1).queuedCount -eq 2 } 'FIFO count did not refresh.'
    $blockOne=& $cli list -Id 1;$blockTwo=& $cli list -Id 2
    $before=& $cli check-block -Id 1
    Check ($before.state -eq 'Queued' -and $before.position -eq 1 -and $before.owner.state -eq 'Confirmed' -and $before.owner.sessionId -ceq 'fixture_holder') 'Live FIFO/owner not confirmed.'
    Check ((& $cli check-block -Id 2).position -eq 2) 'Second FIFO position wrong.'
    Check ($blockOne.LockOperations[0].command -ceq $commandOne -and $blockOne.LockOperations[0].requestId -ceq $blockOne.Block.id -and $blockOne.Session -ceq 'ses_one') 'Original command/request/session lost.'
    Check (@(& $cli list -Status active).Count -eq 0) 'Known lock wait consumed active slots.'
    & $cli cancel -Id 2 -Session ses_two -Reason 'Cancel own waiting command' | Out-Null
    FinishChild $second 1
    Check (!(Test-Path $ranTwo) -and (& $cli list -Id 2).Status -eq 'cancelled') 'Cancellation executed command or lost state.'
    $three=& $cli claim -Id 3 -Session ses_three -Agent pool-1
    $six=& $cli claim -Id 6 -Session ses_six -Agent pool-2
    $seven=& $cli claim -Id 7 -Session ses_seven -Agent pool-3
    Release $holder
    Await { (& $cli check-block -Id 1).state -eq 'Acquired' } 'Resource acquisition not observed.'
    Check (!(Test-Path $ranOne) -and (& $cli list -Id 1).Status -eq 'blocked') 'Command bypassed full executor admission.'
    # Original pool-1 stays occupied: only a different interchangeable slot frees.
    & $cli wait -Id 7 -Session ses_seven | Out-Null
    FinishChild $first
    $after=& $cli list -Id 1
    Check ($after.Status -eq 'active' -and $after.Block.id -ceq $blockOne.Block.id -and $after.LockOperations.Count -eq 1 -and $after.LockOperations[0].phase -eq 'Completed' -and [IO.File]::ReadAllText($ranOne) -ceq '1') 'Original command did not continue exactly once.'
    Check ($after.Agent -ceq 'pool-3' -and $after.Session -ceq $one.Session -and $after.Worktree -ceq $one.Worktree -and $after.History[-1].slotTransfer.from -ceq 'pool-1' -and $after.History[-1].slotTransfer.to -ceq 'pool-3') 'Resource admission lost atomic slot transfer/identity.'
    & $cli wait -Id 3 -Session ses_three | Out-Null
    & $cli wait -Id 6 -Session ses_six | Out-Null
    . (Join-Path $repo 'scripts/workspace-lock.ps1')
    . (Join-Path $repo 'scripts/wish-lock-lifecycle.ps1')
    Check ((Get-WorkspaceOperationObservation $after.Block.operationPath).state -eq 'Completed') 'Closed completed receipt became Unknown.'
    # Update keeps its original lease while the nested build queue waits.
    $buildHolder=Hold buildholder
    $nestedRan=Join-Path $proof 'nested.ran'
    $update=Spawn update ses_one "[IO.File]::AppendAllText('$nestedRan','u')" 'invoke-update.ps1'
    Await { (& $cli list -Id 1).Status -eq 'blocked' } 'Nested update/build wait not observed.'
    $nested=& $cli list -Id 1
    $parent=@($nested.LockOperations | Where-Object { $_.lockPath.EndsWith('todograph-update.lock') })
    $inner=@($nested.LockOperations | Where-Object { $_.phase -eq 'Queued' })
    Check ($parent.Count -eq 1 -and $inner.Count -eq 1 -and $inner[0].parentRequestId -ceq $parent[0].requestId) 'Nested update/build lost original parent request.'
    Check ((Get-WorkspaceConfirmedOwner (Join-Path $repo 'artifacts/todograph-update.lock')).state -eq 'Confirmed') 'Update lease not held through nested wait.'
    Release $buildHolder
    FinishChild $update
    $nestedAfter=& $cli list -Id 1
    Check ($nestedAfter.LockOperations.Count -eq 3 -and @($nestedAfter.LockOperations | Where-Object phase -NE 'Completed').Count -eq 0 -and [IO.File]::ReadAllText($nestedRan) -ceq 'u') 'Nested update duplicated command or lost terminal phases.'
    # Deferral cancels only this still-waiting invocation, not another holder.
    $deferHolder=Hold deferholder
    $four=& $cli claim -Id 4 -Session ses_four -Agent pool-2
    $deferredRan=Join-Path $proof 'deferred.ran'
    $deferred=Spawn deferred ses_four "[IO.File]::AppendAllText('$deferredRan','d')" 'invoke-verify.ps1' 'powershell.exe'
    Await { (& $cli list -Id 4).Status -eq 'blocked' } 'Deferral fixture did not wait.'
    & $cli defer -Id 4 -Session ses_four -Reason 'Defer own queued command' | Out-Null
    FinishChild $deferred 1
    Check (!(Test-Path $deferredRan) -and (& $cli list -Id 4).Status -eq 'deferred' -and !$deferHolder.child.process.HasExited) 'Defer executed command or stopped the foreign holder.'
    $terminal=& $cli list -Id 4
    & $cli resume -Id 4 -Session ses_four -ExpectedBlock $terminal.Block.id | Out-Null
    Check (!(Test-Path $deferredRan) -and (& $cli list -Id 4).Status -eq 'active') 'Explicit post-terminal resume retried old command.'
    & $cli wait -Id 4 -Session ses_four | Out-Null
    # A crashed own waiter leaves a durable block, never an auto-ready result.
    $five=& $cli claim -Id 5 -Session ses_five -Agent pool-2
    $crashedRan=Join-Path $proof 'crashed.ran'
    $crashed=Spawn crashed ses_five "[IO.File]::AppendAllText('$crashedRan','c')"
    Await { (& $cli list -Id 5).Status -eq 'blocked' } 'Crash fixture did not wait.'
    $original=& $cli list -Id 5
    $crashed.process.Kill($true);$crashed.process.WaitForExit()
    $unknown=& $cli check-block -Id 5
    Check ($unknown.state -eq 'Unknown' -and !(Test-Path $crashedRan)) 'Crashed waiter was declared unblocked.'
    $view=& $cli status -Json -Id 5 | ConvertFrom-Json
    Check ($view.tasks[0].block.observation.state -eq 'Unknown' -and $view.tasks[0].block.id -ceq $original.Block.id) 'Public projection hid crashed original request.'
    Release $deferHolder
    Check ((Get-WorkspaceConfirmedOwner (Join-Path $repo 'artifacts/build-test.lock')).state -eq 'Unconfirmed') 'Old owner metadata was mistaken for a held lock.'
    # Shared admission does not claim that its last entrant is every holder.
    $sharedAReady=Join-Path $proof 'shared-a.ready';$sharedARelease=Join-Path $proof 'shared-a.release'
    $sharedBReady=Join-Path $proof 'shared-b.ready';$sharedBRelease=Join-Path $proof 'shared-b.release'
    $sharedA=Spawn shared-a fixture_shared_a "[IO.File]::WriteAllText('$sharedAReady','ready'); while (![IO.File]::Exists('$sharedARelease')) { Start-Sleep -Milliseconds 100 }" 'invoke-plugin-update.ps1'
    Await { Test-Path $sharedAReady } 'Shared A not executing.'
    $sharedB=Spawn shared-b fixture_shared_b "[IO.File]::WriteAllText('$sharedBReady','ready'); while (![IO.File]::Exists('$sharedBRelease')) { Start-Sleep -Milliseconds 100 }" 'invoke-plugin-update.ps1'
    Await { Test-Path $sharedBReady } 'Shared B did not join concurrently.'
    $gate=Join-Path $repo 'artifacts/todograph-update.lock'
    $last=Get-WorkspaceConfirmedOwner $gate
    Check ($last.state -eq 'LastSharedEntrant' -and $last.sessionId -ceq 'fixture_shared_b') 'Shared last entrant mislabeled as exclusive owner.'
    [IO.File]::WriteAllText($sharedBRelease,'release');FinishChild $sharedB
    Check ((Get-WorkspaceLeaseState $gate) -eq 'Held' -and (Get-WorkspaceConfirmedOwner $gate).state -eq 'Unconfirmed' -and !$sharedA.process.HasExited) 'Departed shared entrant was reported as current owner.'
    [IO.File]::WriteAllText($sharedARelease,'release');FinishChild $sharedA
} finally {
    # Only explicitly spawned fixture processes; never production/foreign owners.
    foreach ($child in $children) {
        if (!$child.process.HasExited) { $child.process.Kill($true); $child.process.WaitForExit() }
        [IO.File]::WriteAllText((Join-Path $proof "$($child.name).out.txt"),$child.output.GetAwaiter().GetResult())
        [IO.File]::WriteAllText((Join-Path $proof "$($child.name).err.txt"),$child.error.GetAwaiter().GetResult())
        $child.process.Dispose()
    }
}
@{passed=$true;realWrappers=$true;fifoPosition=$true;confirmedOwner=$true;sharedLastEntrant=$true;originalRequestPreserved=$true;cancelBeforeExecution=$true;executorSlotRechecked=$true;nestedUpdate=$true;defer=$true;terminalResumeNoReplay=$true;ownWaiterCrashUnknown=$true;staleMetadataNotOwner=$true;productionQueueTouched=$false} |
    ConvertTo-Json | Set-Content (Join-Path $proof 'result.json') -Encoding utf8
Write-Host "PASS actual lock lifecycle: $proof"
