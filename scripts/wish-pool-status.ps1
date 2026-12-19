# Public read projection of the existing queue owner, not a second registry.
function Get-WishDependencyObservation {
    param([string]$Root,[object[]]$Items,$Subject,[int[]]$Dependencies)
    $observed=[DateTimeOffset]::UtcNow.ToString('o')
    try {
        if (!$Dependencies.Count -or $Dependencies.Count -gt 32) { throw 'Укажите от 1 до 32 зависимостей.' }
        # The same owner checker serves admission and the read projection.
        $visiting=[Collections.Generic.HashSet[int]]::new()
        $visited=[Collections.Generic.HashSet[int]]::new()
        function Visit([int]$node, [int]$depth) {
            if ($depth -gt 64) { throw 'Граф зависимостей слишком глубокий; уточните зависимости.' }
            if ($visiting.Contains($node)) { throw "Циклическая зависимость с №$node." }
            if ($visited.Contains($node)) { return }
            [void]$visiting.Add($node)
            $row=$Items | Where-Object Id -eq $node
            if (!$row) { throw "Зависимость №$node не найдена." }
            if ($node -ne $Subject.Id -and $row.Status -in @('cancelled','review')) { throw "Зависимость №$node не может подтвердить интеграцию ($($row.Status))." }
            if ($node -ne $Subject.Id -and $row.Status -eq 'done') {
                if ($row.Commit -cnotmatch '^[a-f0-9]{40,64}$') { throw "У №$node нет проверяемого коммита интеграции." }
                & git -C $Root merge-base --is-ancestor $row.Commit refs/heads/main 2>$null
                if ($LASTEXITCODE -ne 0) { throw "Коммит №$node не подтверждён в main." }
            }
            $edges=if ($node -eq $Subject.Id) { $Dependencies } elseif ($row.Status -in @('blocked','deferred') -or ($row.Status -eq 'waiting' -and $row.WaitReturnState -eq 'blocked')) { @($row.Block.dependsOn) } else { @() }
            foreach ($edge in $edges) { Visit ([int]$edge) ($depth+1) }
            [void]$visiting.Remove($node);[void]$visited.Add($node)
        }
        Visit ([int]$Subject.Id) 0
        $pending=@(foreach ($dependency in $Dependencies) { if (($Items | Where-Object Id -eq $dependency).Status -ne 'done') { $dependency } })
        $integrated=@($Dependencies | Where-Object { $_ -notin $pending })
        if ($pending.Count) { return [pscustomobject]@{state='Pending';checkedAt=$observed;pendingIds=$pending;integratedIds=$integrated;message="Ожидается интеграция: $($pending -join ', ').";nextAction='Дождаться интеграции зависимостей в main.'} }
        return [pscustomobject]@{state='Ready';checkedAt=$observed;pendingIds=@();integratedIds=$integrated;message='Интеграция зависимостей подтверждена.';nextAction='Проверить сессию, worktree и свободный слот перед продолжением.'}
    } catch { return [pscustomobject]@{state='Unknown';checkedAt=$observed;pendingIds=$null;integratedIds=$null;message=$_.Exception.Message;nextAction='Исправить зависимости или восстановить проверку; затем повторить.'} }
}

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
        if ($block -and $block.kind -eq 'wish-dependency') {
            $block=$block.PSObject.Copy()
            # Full owner snapshot, not the filtered/paginated set; never persist a read.
            $block.observation=Get-WishDependencyObservation -Root $Root -Items $Items -Subject $_ -Dependencies @($block.dependsOn)
        }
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
    return [ordered]@{contract='wish-queue-status-v1';capabilities=@{dependencyObservation='wish-dependencies-v1';executorAdmission='interchangeable-slots-v1';lockLifecycle='workspace-operation-v1';operationReconciliation='workspace-reconciliation-v1';operationResolution='workspace-interruption-resolution-v1'};observedAt=[DateTimeOffset]::UtcNow;processor=$processor;
        supervision=$task;supervisionError=$taskError;total=$filtered.Count;nextOffset=$(if ($Offset+$rows.Count -lt $filtered.Count) {$Offset+$rows.Count} else {$null});
        counts=@{new=@($Items|Where-Object Status -eq new).Count;active=@($Items|Where-Object Status -eq active).Count;waiting=@($Items|Where-Object Status -eq waiting).Count;blocked=@($Items|Where-Object Status -eq blocked).Count;deferred=@($Items|Where-Object Status -eq deferred).Count;cancelled=@($Items|Where-Object Status -eq cancelled).Count};
        slots=@(foreach($number in 1..3) { $owner=@($Items|Where-Object {$_.Status -eq 'active' -and $_.Agent -ceq "pool-$number"});@{agent="pool-$number";taskIds=@($owner|ForEach-Object Id)} });tasks=$rows}
}
