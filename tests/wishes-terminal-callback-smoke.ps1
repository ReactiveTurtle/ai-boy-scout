#requires -Version 7.5
$ErrorActionPreference='Stop'
if (!$env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
$source=Split-Path $PSScriptRoot
$proof=Join-Path $source ('artifacts/wishes-terminal-callback/'+[guid]::NewGuid().ToString('N'))
$repo=Join-Path $proof 'repo'
[void][IO.Directory]::CreateDirectory("$repo/scripts")
foreach($name in @('wishes.ps1','workspace-lock.ps1','wish-lock-lifecycle.ps1','wish-pool-status.ps1','wish-pool-task.ps1')) { Copy-Item "$source/scripts/$name" "$repo/scripts/$name" }
$script:checks=0
function Check($ok,$message) { $script:checks++; if (!$ok) { throw $message } }
function Reject([scriptblock]$action,$message) { $denied=$false; try { & $action|Out-Null } catch { $denied=$true }; Check $denied $message }
function G { & git -C $repo @args; if($LASTEXITCODE){throw "Own fixture Git: $args"} }
function RunChild([string[]]$Arguments) {
    $start=[Diagnostics.ProcessStartInfo]::new('pwsh');$start.UseShellExecute=$false;$start.CreateNoWindow=$true
    $start.RedirectStandardOutput=$true;$start.RedirectStandardError=$true
    foreach($arg in @('-NoProfile')+$Arguments){$start.ArgumentList.Add($arg)}
    $process=[Diagnostics.Process]::Start($start)
    $stdout=$process.StandardOutput.ReadToEndAsync();$stderr=$process.StandardError.ReadToEndAsync()
    # No timeout/kill/retry: this inert owned child must publish its original result.
    $process.WaitForExit()
    $out=$stdout.GetAwaiter().GetResult();$err=$stderr.GetAwaiter().GetResult();$exit=$process.ExitCode;$process.Dispose()
    if($exit){throw "Own child failed: $exit $err $out"}
    return $out
}
G init -q -b main;G config user.name fixture;G config user.email fixture@example.invalid
@('/.agent-work/','/artifacts/')|Set-Content "$repo/.gitignore"
G add .;G commit -qm base
$cli="$repo/scripts/wishes.ps1"
. "$repo/scripts/workspace-lock.ps1"
. "$repo/scripts/wish-lock-lifecycle.ps1"
foreach($n in 1..3){& $cli add -Title "Own callback $n"|Out-Null}
$child="$proof/terminal.ps1"
@'
param($Repo,$Id,$ExitCode,$Failures,$Output)
$ErrorActionPreference='Stop'
. "$Repo/scripts/workspace-lock.ps1"
. "$Repo/scripts/wish-lock-lifecycle.ps1"
$session="ses_callback$Id"
$context=New-WorkspaceOperation $Repo "$Repo/artifacts/build-test.lock" $session "owned inert body $Id"
Update-WorkspaceOperation $context Queued @{position=1;queuedCount=1} $null
Update-WorkspaceOperation $context Acquired $null $null
Update-WorkspaceOperation $context Executing $null $null
$script:originalCli=${function:Invoke-WorkspaceWishCli};$script:attempts=0;$script:heldAtCallback=$true
function Invoke-WorkspaceWishCli([string]$Cli,[hashtable]$Parameters) {
    $script:attempts++
    $script:heldAtCallback=$script:heldAtCallback -and ((Get-WorkspaceLeaseState $Parameters.OperationPath) -ceq 'Held')
    if($script:attempts -le $Failures){throw 'Owned fixture registry contention / lost terminal acknowledgment'}
    & $script:originalCli $Cli $Parameters
}
$failed=$false
try { Close-WorkspaceOperation $context $ExitCode } catch { $failed=$true }
@{requestId=$context.data.requestId;path=$context.path;attempts=$script:attempts;leaseHeldDuringCallback=$script:heldAtCallback;callbackFailed=$failed;commandExecutions=1}|ConvertTo-Json|Set-Content $Output
'@|Set-Content $child

foreach($n in 1..2){
    $session="ses_callback$n"
    $task=& $cli claim -Id $n -Session $session -Agent "pool-$n"
    $exitCode=if($n -eq 1){0}else{7}
    $null=RunChild @('-File',$child,'-Repo',$repo,'-Id',"$n",'-ExitCode',"$exitCode",'-Failures','3','-Output',"$proof/state$n.json")
    $state=Get-Content -Raw "$proof/state$n.json"|ConvertFrom-Json
    Check ($state.attempts -eq 3 -and $state.callbackFailed -and $state.commandExecutions -eq 1 -and $state.leaseHeldDuringCallback) 'Terminal retry lost bound, original lease or single body execution.'
    $before=& $cli list -Id $n
    $bytes=[IO.File]::ReadAllBytes($state.path)
    $known=$before.LockOperations|ConvertTo-Json -Depth 16 -Compress
    $history=$before.History|ConvertTo-Json -Depth 16 -Compress
    $inspect=& $cli inspect-operation -Id $n -Session $session -RequestId $state.requestId
    Check ($inspect.executionState -ceq 'Unknown' -and $inspect.reasonCode -ceq 'TerminalCallbackIncomplete' -and !$inspect.transitionAllowed -and !$inspect.transitionEligible -and $inspect.scope[0].phase -ceq $(if($n -eq 1){'Completed'}else{'Failed'})) 'Terminal callback falsely treated as quiescent or wrong reason.'
    Check ($inspect.outcome -ceq $(if($n -eq 1){'Completed'}else{'Failed'})) 'Original terminal outcome was lost.'
    Reject {& $cli wait -Id $n -Session $session} 'Stale terminal callback allowed unapproved transition.'
    $p=@{Id=$n;Session=$session;RequestId=$state.requestId;ExpectedRevision=$inspect.revision;Reason='Explicit own terminal callback decision accepting incomplete historical scope'}
    Reject {& $cli resolve-interrupted @p -AcceptUnknownScope} 'Legacy interruption action accepted terminal case.'
    Reject {& $cli recover-terminal-callback @p} 'Missing informed acknowledgment accepted.'
    $bad=$p.Clone();$bad.Session='ses_foreign'
    Reject {& $cli recover-terminal-callback @bad -AcceptUnknownScope} 'Foreign owner recovered callback.'
    $bad=$p.Clone();$bad.ExpectedRevision='0'*64
    Reject {& $cli recover-terminal-callback @bad -AcceptUnknownScope} 'Stale revision recovered callback.'
    $saved=& $cli recover-terminal-callback @p -AcceptUnknownScope
    Check ($saved.contract -ceq 'workspace-terminal-callback-recovery-v1' -and $saved.sequence -eq 1 -and !$saved.historicalScopeProven -and $saved.outcome -ceq $inspect.outcome) 'Callback decision fabricated historical proof or outcome.'
    $after=& $cli list -Id $n
    Check ($after.Status -ceq $before.Status -and ($after.LockOperations|ConvertTo-Json -Depth 16 -Compress) -ceq $known -and ($after.History|ConvertTo-Json -Depth 16 -Compress) -ceq $history -and [Convert]::ToBase64String([IO.File]::ReadAllBytes($state.path)) -ceq [Convert]::ToBase64String($bytes)) 'Recovery rewrote original receipt/registry phase/history/status.'
    $again=& $cli recover-terminal-callback @p -AcceptUnknownScope
    Check ($again.resolvedAt -ceq $saved.resolvedAt -and @((& $cli list -Id $n).OperationCallbackRecoveries).Count -eq 1) 'Same callback decision duplicated.'
    $bad=$p.Clone();$bad.Reason='Changed decision'
    Reject {& $cli recover-terminal-callback @bad -AcceptUnknownScope} 'Changed reason replaced immutable callback decision.'
    $restart=RunChild @('-File',$cli,'recover-terminal-callback','-Id',"$n",'-Session',$session,'-RequestId',$state.requestId,'-ExpectedRevision',$inspect.revision,'-Reason',$p.Reason,'-AcceptUnknownScope','-Json')
    Check (($restart|ConvertFrom-Json).resolvedAt -ceq $saved.resolvedAt) 'Restart changed original callback decision.'
    $fresh=& $cli inspect-operation -Id $n -Session $session -RequestId $state.requestId
    Check ($fresh.transitionAllowed -and !$fresh.transitionEligible -and $fresh.transitionBasis -ceq 'TerminalCallbackOwnerDecision' -and !$fresh.historicalScopeProven -and !$fresh.lastResolution -and $fresh.lastCallbackRecovery.requestId -ceq $state.requestId) 'Separate callback policy contaminated legacy RPC resolution/proof.'
    & git -C $task.Worktree -c branch.autoSetupMerge=false switch --no-track -q -c "own-wrong-callback$n"
    if($LASTEXITCODE){throw 'Own branch fixture setup failed'}
    try {Reject {& $cli wait -Id $n -Session $session} 'Changed actual branch bypassed callback identity guard.'}
    finally {& git -C $task.Worktree switch -q $task.Branch;if($LASTEXITCODE){throw 'Own branch fixture restoration failed'}}
    $held=[IO.File]::Open($state.path,'Open','ReadWrite','Read')
    try {Reject {& $cli wait -Id $n -Session $session} 'Held receipt bypassed fresh callback proof.'}finally{$held.Dispose()}
    '{corrupt'|Set-Content $state.path
    try {Reject {& $cli wait -Id $n -Session $session} 'Corrupt receipt bypassed fresh callback proof.'}finally{[IO.File]::WriteAllBytes($state.path,$bytes)}
    $unit=& $cli list -Id $n
    $os=[pscustomobject]@{state='Known';bootAt=[DateTimeOffset]::UtcNow.AddDays(-1).ToString('o');processes=@();message=''}
    $original=$unit.LockOperations[0]
    $os.processes=@([pscustomobject]@{ProcessId=$original.processId;ParentProcessId=1;CreationDate=[DateTimeOffset]::UtcNow})
    Check ((Get-WorkspaceReconciliationProof $unit $state.requestId $repo $os).reasonCode -ceq 'UnknownEvidenceUnavailable') 'Reused process became recoverable.'
    $os.processes=@([pscustomobject]@{ProcessId=2000000000;ParentProcessId=$original.processId;CreationDate=[DateTimeOffset]::UtcNow})
    Check ((Get-WorkspaceReconciliationProof $unit $state.requestId $repo $os).reasonCode -ceq 'LiveScope') 'Live descendant became recoverable.'
    $os.processes=@();$os.state='Unknown'
    Check ((Get-WorkspaceReconciliationProof $unit $state.requestId $repo $os).reasonCode -ceq 'UnknownEvidenceUnavailable') 'Unavailable process inventory became recoverable.'
    & $cli wait -Id $n -Session $session|Out-Null
    & $cli resume -Id $n -Session $session|Out-Null
    $replay=New-WorkspaceOperation $repo "$repo/artifacts/build-test.lock" $session "owned inert body $n"
    try {Reject {Update-WorkspaceOperation $replay Queued @{position=1;queuedCount=1} $null} 'New UUID replay admitted after callback policy.'}finally{$replay.stream.Dispose()}
    $view=& $cli status -Id $n -Json|ConvertFrom-Json
    Check ($view.capabilities.terminalCallbackRecovery -ceq 'workspace-terminal-callback-recovery-v1' -and $view.tasks[0].operationsRequiringInspection[0].lastCallbackRecovery.requestId -ceq $state.requestId -and $view.tasks[0].operationsRequiringInspection[0].warning) 'Public projection hid callback warning/capability.'
}
# Transient contention is recovered by the original live wrapper, with no policy event.
& $cli claim -Id 3 -Session ses_callback3 -Agent pool-3|Out-Null
$null=RunChild @('-File',$child,'-Repo',$repo,'-Id','3','-ExitCode','0','-Failures','2','-Output',"$proof/state3.json")
$state=Get-Content -Raw "$proof/state3.json"|ConvertFrom-Json
$row=& $cli list -Id 3
Check ($state.attempts -eq 3 -and !$state.callbackFailed -and $state.leaseHeldDuringCallback -and $row.LockOperations[0].phase -ceq 'Completed' -and !$row.OperationCallbackRecoveries) 'Original terminal callback failed to recover transient contention.'
@{passed=$true;assertions=$script:checks;completedAndFailed=$true;originalReceiptsPreserved=$true;boundedTerminalCallbackRetry=$true;productionQueueTouched=$false;nativeCalls=0}|ConvertTo-Json|Set-Content "$proof/result.json"
Write-Host "PASS terminal callback: $script:checks assertions; $proof"
