# Public read projection of the existing queue owner, not a second registry.
function Get-WishPoolStatus {
    param([string]$Root,[object[]]$Items,[int]$Limit=20,[int]$Offset=0,[string]$Status,[int]$Id)
    if ($Status -and $Status -notin @('new','active','waiting','blocked','deferred','cancelled','review','done')) { throw 'Неизвестный статус очереди.' }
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
        $block=$_.Block
        if ($block -and $block.kind -in @('build-test.lock','todograph-update.lock')) {
            $block=$block.PSObject.Copy()
            $block.observation=Get-WorkspaceOperationObservation $block.operationPath
            $operation=@($_.LockOperations | Where-Object requestId -CEQ $block.id | Select-Object -First 1)[0]
            if ($operation) {
                $block | Add-Member NoteProperty resource ([ordered]@{requestId=$operation.requestId;sessionId=$operation.sessionId;command=$operation.command;parentRequestId=$operation.parentRequestId;phase=$operation.phase;exitCode=$operation.exitCode})
            }
        }
        # Compact diagnostics are not an OS process inventory. Full evidence is
        # fetched only by the addressed inspect-operation owner API.
        $subject=$_
        $attention=@(foreach ($operation in @($subject.LockOperations | Where-Object { $_.phase -in @('Executing','Delegating') })) {
            $saved=@($subject.OperationReconciliations | Where-Object requestId -CEQ $operation.requestId | Select-Object -Last 1)[0]
            $resolution=@($subject.OperationResolutions | Where-Object { $_.coveredRequestIds -ccontains $operation.requestId } | Select-Object -Last 1)[0]
            [ordered]@{requestId=$operation.requestId;command=$operation.command;parentRequestId=$operation.parentRequestId;phase=$operation.phase;
                observation=(Get-WorkspaceOperationObservation (Join-Path "$($operation.lockPath).operations" "$($operation.requestId).json"));
                lastReconciliation=$(if ($saved) { $saved | Select-Object requestId,revision,checkedAt,executionState,outcome,transitionEligible,message,nextAction });
                lastResolution=$resolution;warning=$(if ($resolution) {$resolution.warning});
                nextAction='Выполнить inspect-operation по исходному requestId: Quiescent → reconcile-operation; только LegacyScopeIncomplete → явное resolve-interrupted с ExpectedRevision, Reason и AcceptUnknownScope. Историческое решение не является свежим допуском; команду не повторять.'}
        })
        [ordered]@{id=$_.Id;title=$_.Title;status=$_.Status;agent=$_.Agent;session=$_.Session;branch=$_.Branch;worktree=$_.Worktree;commit=$_.Commit;block=$block;resumeDelivery=$_.ResumeDelivery;stateReason=$_.StateReason;operationsRequiringInspection=$attention}
    })
    return [ordered]@{contract='wish-queue-status-v1';capabilities=@{executorAdmission='interchangeable-slots-v1';lockLifecycle='workspace-operation-v1';operationReconciliation='workspace-reconciliation-v1';operationResolution='workspace-interruption-resolution-v1'};observedAt=[DateTimeOffset]::UtcNow;processor=$processor;
        supervision=$task;supervisionError=$taskError;total=$filtered.Count;nextOffset=$(if ($Offset+$rows.Count -lt $filtered.Count) {$Offset+$rows.Count} else {$null});
        counts=@{new=@($Items|Where-Object Status -eq new).Count;active=@($Items|Where-Object Status -eq active).Count;waiting=@($Items|Where-Object Status -eq waiting).Count;blocked=@($Items|Where-Object Status -eq blocked).Count;deferred=@($Items|Where-Object Status -eq deferred).Count;cancelled=@($Items|Where-Object Status -eq cancelled).Count};
        slots=@(foreach($number in 1..3) { $owner=@($Items|Where-Object {$_.Status -eq 'active' -and $_.Agent -ceq "pool-$number"});@{agent="pool-$number";taskIds=@($owner|ForEach-Object Id)} });tasks=$rows}
}
