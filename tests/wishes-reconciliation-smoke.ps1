#requires -Version 7.5
$ErrorActionPreference='Stop'
if (!$env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
$source=Split-Path $PSScriptRoot
$proof=Join-Path $source ('artifacts/wishes-reconciliation-proof/'+[guid]::NewGuid().ToString('N'))
$repo=Join-Path $proof 'repo'
[void][IO.Directory]::CreateDirectory((Join-Path $repo 'scripts'))
foreach ($name in @('wishes.ps1','workspace-lock.ps1','wish-lock-lifecycle.ps1','wish-pool-status.ps1','wish-pool-task.ps1','invoke-verify.ps1')) {
    Copy-Item (Join-Path $source "scripts/$name") (Join-Path $repo "scripts/$name")
}
function Check($ok,$message) { if (!$ok) { throw $message } }
function Reject([scriptblock]$command,[string]$message) {
    $rejected=$false
    try { & $command | Out-Null } catch { $rejected=$true }
    Check $rejected $message
}
function GitFixture { & git -C $repo @args; if ($LASTEXITCODE) { throw "Git fixture: $args" } }
function Await([scriptblock]$condition,[string]$message) {
    $timer=[Diagnostics.Stopwatch]::StartNew()
    while (!(& $condition)) { if ($timer.Elapsed.TotalSeconds -gt 30) { throw $message }; Start-Sleep -Milliseconds 100 }
}
$children=[Collections.Generic.List[object]]::new()
function Spawn([string[]]$Arguments) {
    $info=[Diagnostics.ProcessStartInfo]::new('pwsh')
    $info.UseShellExecute=$false;$info.CreateNoWindow=$true
    $info.RedirectStandardOutput=$true;$info.RedirectStandardError=$true
    foreach ($key in @('BOY_SCOUT_VERIFY_SESSION','BOY_SCOUT_LOCK_PARENT')) { [void]$info.Environment.Remove($key) }
    foreach ($arg in @('-NoProfile')+$Arguments) { $info.ArgumentList.Add($arg) }
    $p=[Diagnostics.Process]::Start($info)
    $child=@{process=$p;out=$p.StandardOutput.ReadToEndAsync();err=$p.StandardError.ReadToEndAsync()};$children.Add($child)
    return $child
}
GitFixture init -q -b main
GitFixture config user.name fixture
GitFixture config user.email fixture@example.invalid
@('/.agent-work/','/artifacts/') | Set-Content (Join-Path $repo '.gitignore')
GitFixture add .
GitFixture commit -qm base
$cli=Join-Path $repo 'scripts/wishes.ps1'
& $cli add -Title 'Reconciliation own fixture' | Out-Null
$task=& $cli claim -Id 1 -Session ses_fixture -Agent pool-1
$opPath=$null;$orphan=$null
try {
    # Real crashed pre-execution wrapper: registry has the original request,
    # receipt survives, but its process and lease have gone away.
    $init=Join-Path $proof 'pre-effect.ps1'
    @"
. '$repo/scripts/workspace-lock.ps1'
. '$repo/scripts/wish-lock-lifecycle.ps1'
`$c=New-WorkspaceOperation '$repo' '$repo/artifacts/build-test.lock' 'ses_fixture' 'inert command never executed'
Update-WorkspaceOperation `$c Queued @{position=1;queuedCount=1} `$null
[IO.File]::WriteAllText('$proof/request.txt',`$c.data.requestId)
# Simulate abrupt exit without Close-WorkspaceOperation terminal publication.
[Environment]::Exit(17)
"@ | Set-Content $init
    $crashed=Spawn @('-File',$init)
    Check ($crashed.process.WaitForExit(30000) -and $crashed.process.ExitCode -eq 17) 'Pre-effect fixture did not crash.'
    $id=[IO.File]::ReadAllText((Join-Path $proof 'request.txt'))
    $before=& $cli list -Id 1
    $op=$before.LockOperations[0]
    $opPath=Join-Path "$($op.lockPath).operations" "$id.json"
    $originalBytes=[IO.File]::ReadAllBytes($opPath)
    Reject { & $cli resume -Id 1 -Session ses_fixture -ExpectedBlock $before.Block.id } 'Resume bypassed missing reconciliation.'
    $inspect=& $cli inspect-operation -Id 1 -Session ses_fixture -RequestId $id -Json | ConvertFrom-Json
    Check ($inspect.executionState -eq 'Quiescent' -and $inspect.outcome -eq 'InterruptedBeforeExecution' -and !$inspect.persisted) 'Crashed pre-effect not distinguished.'
    Reject { & $cli resolve-interrupted -Id 1 -Session ses_fixture -RequestId $id -ExpectedRevision $inspect.revision -Reason 'Own fixture must not resolve a nonlegacy proof' -AcceptUnknownScope } 'Nonlegacy reason code accepted owner exception.'
    Check (!(& $cli list -Id 1).OperationResolutions) 'Nonlegacy proof wrote an owner decision.'
    Check (!(& $cli list -Id 1).OperationReconciliations) 'Read-only inspect wrote history.'
    Reject { & $cli reconcile-operation -Id 1 -Session ses_foreign -RequestId $id -ExpectedRevision $inspect.revision } 'Foreign owner reconciled.'
    Reject { & $cli reconcile-operation -Id 1 -Session ses_fixture -RequestId $id -ExpectedRevision ('0'*64) } 'Stale revision accepted.'
    $saved=& $cli reconcile-operation -Id 1 -Session ses_fixture -RequestId $id -ExpectedRevision $inspect.revision -Json | ConvertFrom-Json
    Check ($saved.persisted -and $saved.sequence -eq 1) 'Addressed reconciliation not persisted.'
    # Own fixture models a pre-resolution-version saved event, without changing
    # the original wrapper receipt. Current classification is response-only.
    $ownRow=& $cli list -Id 1
    $ownMetadata=Get-Content -LiteralPath $ownRow.File -Raw | ConvertFrom-Json -DateKind String
    $ownMetadata.OperationReconciliations[0].PSObject.Properties.Remove('reasonCode')
    $ownMetadata | ConvertTo-Json -Depth 12 | Set-Content -LiteralPath $ownRow.File
    $again=& pwsh -NoProfile -File $cli reconcile-operation -Id 1 -Session ses_fixture -RequestId $id -ExpectedRevision $inspect.revision -Json | ConvertFrom-Json
    Check ($LASTEXITCODE -eq 0 -and $again.sequence -eq 1 -and $again.checkedAt -ceq $saved.checkedAt) 'Restart/duplicate created a new result.'
    Check ($again.reasonCode -eq 'LocalExecutionExcluded' -and !(& $cli list -Id 1).OperationReconciliations[0].PSObject.Properties['reasonCode']) 'Legacy reconciliation response lost current reason code or rewrote history.'
    # Two actual concurrent owner processes serialize on registry.lock and reuse
    # the same original proof, without creating another event or command.
    $a=Spawn @('-File',$cli,'reconcile-operation','-Id','1','-Session','ses_fixture','-RequestId',$id,'-ExpectedRevision',$inspect.revision,'-Json')
    $b=Spawn @('-File',$cli,'reconcile-operation','-Id','1','-Session','ses_fixture','-RequestId',$id,'-ExpectedRevision',$inspect.revision,'-Json')
    foreach ($c in @($a,$b)) { Check ($c.process.WaitForExit(30000) -and $c.process.ExitCode -eq 0) 'Concurrent reconciliation failed.' }
    Check (@((& $cli list -Id 1).OperationReconciliations).Count -eq 1) 'Concurrent reconciliation duplicated history.'
    $resumed=& $cli resume -Id 1 -Session ses_fixture -ExpectedBlock $before.Block.id
    Check ($resumed.Status -eq 'active' -and $resumed.Session -ceq $before.Session -and $resumed.Worktree -ceq $before.Worktree -and $resumed.Block.id -ceq $id) 'Reconciliation lost task identity.'
    Check ([Convert]::ToBase64String([IO.File]::ReadAllBytes($opPath)) -ceq [Convert]::ToBase64String($originalBytes)) 'Original receipt was rewritten.'

    # Actual wrapper crash after effect begins, with a surviving child. Kill
    # ONLY our wrapper, not its tree; never production or another task process.
    $childScript=Join-Path $proof 'child.ps1'
    "[IO.File]::WriteAllText('$proof/child.ready',[string]`$PID); Start-Sleep -Seconds 90" | Set-Content $childScript
    $command="`$p=Start-Process pwsh -ArgumentList @('-NoProfile','-File','$childScript') -PassThru -WindowStyle Hidden; [IO.File]::WriteAllText('$proof/wrapper.ready',[string]`$p.Id); Start-Sleep -Seconds 90"
    $wrapper=Spawn @('-File',(Join-Path $repo 'scripts/invoke-verify.ps1'),'-SessionId','ses_fixture','-Command',$command)
    Await { Test-Path (Join-Path $proof 'child.ready') } 'Own child did not start.'
    $orphan=[Diagnostics.Process]::GetProcessById([int][IO.File]::ReadAllText((Join-Path $proof 'child.ready')))
    $wrapper.process.Kill();$wrapper.process.WaitForExit()
    $active=& $cli list -Id 1
    $executing=@($active.LockOperations | Where-Object phase -EQ 'Executing')[0]
    $running=& $cli inspect-operation -Id 1 -Session ses_fixture -RequestId $executing.requestId
    Check ($running.executionState -eq 'Running' -and !$running.transitionEligible -and $running.outcome -eq 'Unknown') 'Surviving child released guard.'
    & $cli reconcile-operation -Id 1 -Session ses_fixture -RequestId $executing.requestId -ExpectedRevision $running.revision | Out-Null
    Reject { & $cli wait -Id 1 -Session ses_fixture } 'Live child allowed wait.'
    $orphan.Kill();$orphan.WaitForExit()
    $unknown=& $cli inspect-operation -Id 1 -Session ses_fixture -RequestId $executing.requestId
    Check ($unknown.executionState -eq 'Unknown' -and !$unknown.transitionEligible -and $unknown.outcome -eq 'Unknown') 'Missing wrapper/child falsely proved complete scope.'
    & $cli reconcile-operation -Id 1 -Session ses_fixture -RequestId $executing.requestId -ExpectedRevision $unknown.revision | Out-Null
    foreach ($action in @('wait','defer','block','finish')) {
        Reject { & $cli -Action $action -Id 1 -Session ses_fixture -Reason fixture -DependsOn 1 } "Unknown allowed $action."
    }
    $view=& $cli status -Id 1 -Json | ConvertFrom-Json
    Check ($view.capabilities.operationReconciliation -eq 'workspace-reconciliation-v1' -and $view.tasks[0].operationsRequiringInspection[0].requestId -ceq $executing.requestId) 'Status hid addressed Unknown.'

    # Deterministic owner helper cases use synthetic OS evidence ONLY here,
    # never CLI switches or caller-provided evidence in the production API.
    . (Join-Path $repo 'scripts/workspace-lock.ps1')
    . (Join-Path $repo 'scripts/wish-lock-lifecycle.ps1')
    $unit=Join-Path $proof 'unit'
    $lock=Join-Path $unit 'artifacts/build-test.lock'
    [void][IO.Directory]::CreateDirectory("$lock.operations")
    $record=[pscustomobject][ordered]@{contract='workspace-operation-v1';requestId=('a'*32);sessionId='ses_unit';processId=123;processStartedAt=[DateTimeOffset]::UtcNow.AddMinutes(-5).ToString('o');hostName=[Environment]::MachineName;lockPath=$lock;command='inert';parentRequestId=$null;phase='Executing';createdAt=[DateTimeOffset]::UtcNow.AddMinutes(-4).ToString('o');updatedAt=[DateTimeOffset]::UtcNow.AddMinutes(-3).ToString('o');exitCode=$null}
    $unitTask=[pscustomobject]@{Id=7;Session='ses_unit';Worktree=$unit;Branch='fixture';Status='active';LockOperations=@($record)}
    $path=Join-Path "$lock.operations" "$($record.requestId).json"
    function WriteUnit { $record | ConvertTo-Json -Depth 8 | Set-Content $path }
    $os=[pscustomobject]@{state='Known';bootAt=[DateTimeOffset]::UtcNow.AddDays(-1).ToString('o');processes=@();message=''}
    function UnitProof { Get-WorkspaceReconciliationProof $unitTask $record.requestId $unit $os }
    WriteUnit
    Check ((UnitProof).executionState -eq 'Unknown') 'Legacy empty tree proved quiescence.'
    $os.processes=@([pscustomobject]@{ProcessId=123;ParentProcessId=1;CreationDate=[DateTimeOffset]::UtcNow.AddSeconds(-1)})
    Check ((UnitProof).executionState -eq 'Unknown') 'Reused PID proved quiescence.'
    $os.processes=@();$os.bootAt=[DateTimeOffset]::UtcNow.AddMinutes(-1).ToString('o')
    $boot=UnitProof
    Check ($boot.executionState -eq 'Quiescent' -and $boot.outcome -eq 'Unknown') 'New boot confused unknown effect with success.'
    $os.bootAt=[DateTimeOffset]::UtcNow.AddDays(1).ToString('o')
    Check ((UnitProof).executionState -eq 'Unknown') 'Future boot time released guard.'
    $os.bootAt=[DateTimeOffset]::UtcNow.AddMinutes(-1).ToString('o')
    $record.phase='Completed';$record.exitCode=0;WriteUnit
    Check ((UnitProof).outcome -eq 'Completed' -and (UnitProof).executionState -eq 'Quiescent') 'Original terminal result not preserved.'
    $lease=[IO.File]::Open($path,'Open','ReadWrite','Read')
    try { Check ((UnitProof).executionState -eq 'Running') 'Live lease bypassed.' } finally { $lease.Dispose() }
    $os.state='Unknown';$os.message='fixture permission denied'
    Check ((UnitProof).executionState -eq 'Unknown' -and !(UnitProof).transitionEligible) 'Permission/read failure became empty inventory.'
    & {
        function Get-CimInstance { throw [UnauthorizedAccessException]::new('Own fixture OS inventory denied') }
        $denied=Get-WorkspaceReconciliationSystemSnapshot
        Check ($denied.state -eq 'Unknown' -and $denied.message -match 'inventory denied') 'OS adapter swallowed permission failure.'
    }
    $os.state='Known'
    # A registered live child blocks even after its parent has disappeared.
    $record.phase='Executing';$record.exitCode=$null;WriteUnit
    $childRecord=$record.PSObject.Copy()
    $childRecord.requestId=('b'*32);$childRecord.parentRequestId=$record.requestId;$childRecord.processId=456
    $childPath=Join-Path "$lock.operations" "$($childRecord.requestId).json"
    $childRecord | ConvertTo-Json -Depth 8 | Set-Content $childPath
    $unitTask.LockOperations=@($record,$childRecord)
    $os.processes=@([pscustomobject]@{ProcessId=456;ParentProcessId=123;CreationDate=[DateTimeOffset]::Parse($childRecord.processStartedAt)})
    Check ((UnitProof).executionState -eq 'Running' -and (UnitProof).scope.Count -eq 2) 'Registered child was omitted from parent scope.'
    $os.processes=@();$record.phase='Queued';$childRecord.phase='Queued';WriteUnit
    $childRecord | ConvertTo-Json -Depth 8 | Set-Content $childPath
    $componentProof=UnitProof
    Check ($componentProof.transitionEligible) 'Pre-effect component not quiescent.'
    $unitTask | Add-Member NoteProperty OperationReconciliations @($componentProof)
    & {
        # Test-local OS adapter only; production CLI has no injection option.
        function Get-WorkspaceReconciliationSystemSnapshot { return $os }
        Check (Test-WorkspaceReconciledTransition $unitTask $childRecord $unit) 'Original parent proof did not cover its child.'
        $childRecord.phase='Executing';$childRecord | ConvertTo-Json -Depth 8 | Set-Content $childPath
        Check (!(Test-WorkspaceReconciledTransition $unitTask $record $unit)) 'Changed child evidence reused stale parent admission.'
    }
    # A terminal original result is not proof that arbitrary descendants ended.
    $unitTask.LockOperations=@($record);$record.phase='Completed';$record.exitCode=0;WriteUnit
    $os.bootAt=[DateTimeOffset]::UtcNow.AddDays(-1).ToString('o');$os.processes=@()
    Check ((UnitProof).executionState -eq 'Unknown' -and (UnitProof).outcome -eq 'Completed') 'Terminal outcome falsely proved complete process scope.'
    $record.parentRequestId=$record.requestId;WriteUnit
    Check ((UnitProof).executionState -eq 'Unknown') 'Cyclic operation graph released guard.'
    $record.parentRequestId=('c'*32);WriteUnit
    Check ((UnitProof).executionState -eq 'Unknown') 'Missing parent released guard.'
    $record.parentRequestId=$null;WriteUnit
    $tampered=$record.PSObject.Copy();$tampered.command='different command'
    $tampered | ConvertTo-Json | Set-Content $path
    Check ((UnitProof).executionState -eq 'Unknown') 'Changed original command released guard.'
    '{corrupt' | Set-Content $path
    Check ((UnitProof).executionState -eq 'Unknown') 'Corrupt receipt released guard.'
    Remove-Item $path
    Check ((UnitProof).executionState -eq 'Unknown') 'Missing receipt released guard.'
    WriteUnit
    $deny=[IO.File]::Open($path,'Open','ReadWrite','None')
    try { Check ((UnitProof).executionState -eq 'Unknown') 'Receipt sharing/access failure released guard.' } finally { $deny.Dispose() }
    $record.phase='Queued';$record.exitCode=$null;WriteUnit
    $unitTask.LockOperations=@(($record | Select-Object * -ExcludeProperty phase),$null)
    $unitTask.LockOperations[0] | Add-Member NoteProperty phase Executing
    Check ((UnitProof).executionState -eq 'Unknown') 'Lifecycle regression accepted.'
    $instructions=[IO.File]::ReadAllText((Join-Path $source 'AGENTS.md'))
    Check ($instructions -match 'operationReconciliation=workspace-reconciliation-v1' -and $instructions -match 'inspect-operation' -and $instructions -match 'ExpectedRevision' -and $instructions -match 'lastReconciliation') 'Pre-use agent instructions omitted the addressed owner contract.'
    @{passed=$true;actualParentCrash=$true;actualSurvivingChild=$true;legacyUnknownPreserved=$true;preExecutionReconciled=$true;restartAndConcurrency=$true;originalReceiptUnchanged=$true;syntheticBootNotSuccess=$true;processReuseAndAccessFailure=$true;productionQueueTouched=$false} |
        ConvertTo-Json | Set-Content (Join-Path $proof 'result.json')
    Write-Host "PASS reconciliation owner: $proof"
} finally {
    if ($orphan) { if (!$orphan.HasExited) { $orphan.Kill();$orphan.WaitForExit() };$orphan.Dispose() }
    foreach ($child in $children) {
        if (!$child.process.HasExited) { $child.process.Kill($true);$child.process.WaitForExit() }
        $child.process.Dispose()
    }
}
