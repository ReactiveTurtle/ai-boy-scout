# Public read projection of the existing queue owner, not a second registry.
function Assert-WishStateHistory($Item,[string]$State,[string]$Owner) {
    if ($Item.History -isnot [array] -or !$Item.History.Count) { throw 'Неполная история; перечитайте list без перезаписи прежних событий.' }
    $previousState='';$previousAt=[DateTimeOffset]::MinValue
    foreach ($entry in $Item.History) {
        foreach ($field in @('at','from','to','session','reason','blockId','blockKind','dependsOn')) {
            if (!$entry -or !$entry.PSObject.Properties[$field]) { throw 'Неполная история; автоматическое ожидание не разрешено для legacy записи.' }
        }
        $at=[DateTimeOffset]::MinValue
        if ($entry.from -cne $previousState -or $entry.to -cnotin @('new','active','waiting','blocked','deferred','cancelled','review','done') -or ($previousState -eq '' -and $entry.to -cne 'new') -or $entry.at -isnot [string] -or ![DateTimeOffset]::TryParse($entry.at,[ref]$at) -or $at -lt $previousAt -or $at -gt [DateTimeOffset]::UtcNow.AddSeconds(5) -or $entry.session -isnot [string] -or $entry.reason -isnot [string]) { throw 'История переходов непоследовательна; восстановите её проверяемость без перезаписи прежних событий.' }
        $previousState=$entry.to;$previousAt=$at
    }
    $last=$Item.History[-1]
    if ($last.to -cne $State -or $last.session -cne $Owner -or $last.reason -cne $Item.StateReason -or $last.blockId -cne $Item.Block.id -or $last.blockKind -cne 'wish-dependency' -or ($last.dependsOn -join ',') -cne ($Item.Block.dependsOn -join ',')) { throw 'История не подтверждает текущее состояние и исходную блокировку.' }
}

# Registration only. These validators do not authenticate an operator or inspect native sessions.
function Get-WishCorrectionPhase($Item) {
    $intent=$Item.CorrectionIntent;$admission=$Item.CorrectionAdmission
    if ($null -eq $intent -and $null -eq $admission -and $null -eq $Item.CorrectionDelivery) { return 'None' }
    $invalid='Повреждён correction intent; сохраните original intent/history и восстановите owner-контракт. Допуск и повтор доставки запрещены.'
    if ($intent -isnot [pscustomobject] -or $admission -isnot [pscustomobject] -or $null -ne $Item.CorrectionDelivery -or $intent.contract -cne 'wish-obsolete-correction-intent-v1' -or ($intent.version -isnot [long] -and $intent.version -isnot [int]) -or $intent.version -ne 1) { throw $invalid }
    foreach ($pair in @(@('originalSession',200),@('originalWorktree',4096),@('originalBranch',256),@('approvalReference',512),@('reason',2000))) {
        $value=$intent.($pair[0]);if ($value -isnot [string] -or [string]::IsNullOrWhiteSpace($value) -or $value.Length -gt $pair[1]) { throw $invalid }
    }
    foreach ($field in 'correctionId','projectId','externalLinkId') {
        $id=[guid]::Empty
        if ($intent.$field -isnot [string] -or ![guid]::TryParseExact($intent.$field,'D',[ref]$id) -or $id -eq [guid]::Empty -or $id.ToString('D') -cne $intent.$field) { throw $invalid }
    }
    foreach ($field in 'taskId','obsoleteDependency','baseHistoryCount') {
        if (($intent.$field -isnot [int] -and $intent.$field -isnot [long]) -or $intent.$field -lt 1 -or $intent.$field -gt [int]::MaxValue) { throw $invalid }
    }
    $created=[DateTimeOffset]::MinValue
    $block=$intent.archiveOriginalBlock
    if ($intent.createdAt -isnot [string] -or ![DateTimeOffset]::TryParse($intent.createdAt,[ref]$created) -or $created -gt [DateTimeOffset]::UtcNow.AddSeconds(5) -or $intent.expectedBlock -isnot [string] -or $intent.expectedBlock -cnotmatch '^[a-f0-9]{32}$' -or $intent.taskId -ne $Item.Id -or $intent.obsoleteDependency -eq $Item.Id -or $intent.originalSession -cne $Item.Session -or $intent.originalWorktree -cne $Item.Worktree -or $intent.originalBranch -cne $Item.Branch -or $block -isnot [pscustomobject] -or $block.id -cne $intent.expectedBlock -or $block.kind -cne 'wish-dependency' -or $block.dependsOn -isnot [array] -or $block.dependsOn.Count -ne 1 -or ($block.dependsOn[0] -isnot [int] -and $block.dependsOn[0] -isnot [long]) -or $block.dependsOn[0] -ne $intent.obsoleteDependency) { throw $invalid }
    if ($Item.History -isnot [array] -or $Item.History.Count -le $intent.baseHistoryCount) { throw $invalid }
    $event=$Item.History[$intent.baseHistoryCount];$registration=$event.correctionRegistration
    if ($event.from -cne 'blocked' -or $event.to -cne 'blocked' -or $event.blockId -cne $intent.expectedBlock -or $event.session -cne $intent.originalSession -or $event.reason -cne $intent.reason -or $registration.correctionId -cne $intent.correctionId -or $registration.originalWorktree -cne $intent.originalWorktree -or $registration.originalBranch -cne $intent.originalBranch -or $registration.originalSession -cne $intent.originalSession -or $registration.expectedBlock -cne $intent.expectedBlock -or $registration.obsoleteDependency -ne $intent.obsoleteDependency -or $registration.baseHistoryCount -ne $intent.baseHistoryCount) { throw $invalid }
    if ($admission.contract -cne 'wish-obsolete-correction-registration-v1' -or $admission.state -isnot [string] -or $admission.state -cnotin @('Requested','Closed') -or $admission.admitted -isnot [bool] -or $admission.admitted -or $null -ne $admission.checkedAt) { throw $invalid }
    if ($admission.state -ceq 'Requested') {
        if ($admission.reason -cne 'RegistrationOnly' -or $Item.Status -cnotin @('blocked','waiting') -or ($Item.Status -ceq 'blocked' -and $Item.WaitReturnState) -or ($Item.Status -ceq 'waiting' -and $Item.WaitReturnState -cne 'blocked') -or $Item.Block.id -cne $intent.expectedBlock -or ($Item.Block.dependsOn -join ',') -cne [string]$intent.obsoleteDependency) { throw $invalid }
        Assert-WishStateHistory $Item $Item.Status $Item.Session
    } else {
        $closed=[DateTimeOffset]::MinValue
        if ($admission.closedAt -isnot [string] -or ![DateTimeOffset]::TryParse($admission.closedAt,[ref]$closed) -or $closed -lt $created -or $closed -gt [DateTimeOffset]::UtcNow.AddSeconds(5) -or $admission.closedBy -cne $intent.originalSession -or $admission.closeAction -cnotin @('cancel','defer') -or $admission.reason -isnot [string] -or [string]::IsNullOrWhiteSpace($admission.reason) -or $admission.reason.Length -gt 2000) { throw $invalid }
        $closures=@($Item.History | Where-Object { $_.correctionClosure.correctionId -ceq $intent.correctionId })
        if ($closures.Count -ne 1 -or $closures[0].session -cne $intent.originalSession -or $closures[0].to -cne $(if($admission.closeAction -ceq 'cancel'){'cancelled'}else{'deferred'}) -or $closures[0].correctionClosure.action -cne $admission.closeAction -or $closures[0].reason -cne $admission.reason -or $closures[0].correctionClosure.reason -cne $admission.reason) { throw $invalid }
    }
    return $admission.state
}
function Assert-WishCorrectionAction($Item,[string]$Action) {
    try { $phase=Get-WishCorrectionPhase $Item }
    catch {
        # A bad correction must not hide the original operation's inspection/reconciliation owner API.
        # Those paths retain their own ownership/evidence checks and never admit a correction.
        if ($Action -cin @('check-block','inspect-operation','reconcile-operation','resolve-interrupted')) { return }
        throw
    }
    if ($phase -ceq 'Requested') {
        $questionReturn=$Action -ceq 'resume' -and $Item.Status -ceq 'waiting' -and $Item.WaitReturnState -ceq 'blocked'
        if (!$questionReturn -and $Action -cnotin @('request-obsolete-correction','check-block','inspect-operation','reconcile-operation','resolve-interrupted','wait','cancel','defer')) { throw 'Correction Requested: задача остаётся blocked, допуск/доставка не реализованы в Q1. Сохраните original intent; дождитесь Q2 либо явно cancel/defer с причиной.' }
    }
}
function Get-WishCorrectionProjection($Item) {
    try { $state=Get-WishCorrectionPhase $Item }
    catch { return [ordered]@{state='Invalid';admitted=$false;checkedAt=$null;correctionId=$null;message=$_.Exception.Message;nextAction='Восстановить проверяемый original intent/history через владельца; не продолжать и не повторять отправку.'} }
    if ($state -ceq 'None') { return $null }
    return [ordered]@{state=$state;admitted=$false;checkedAt=$null;correctionId=$Item.CorrectionIntent.correctionId;expectedBlock=$Item.CorrectionIntent.expectedBlock;obsoleteDependency=$Item.CorrectionIntent.obsoleteDependency;message=$(if($state -ceq 'Requested'){'Решение зарегистрировано; машинного допуска нет.'}else{'Регистрация закрыта без допуска и доставки.'});nextAction=$(if($state -ceq 'Requested'){'Дождаться реализации/проверки Q2; для отсрочки или отмены использовать owner defer/cancel с причиной.'}else{'Использовать обычные owner guards; исторический intent не даёт разрешения на выполнение.'})}
}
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
        [ordered]@{id=$_.Id;title=$_.Title;status=$_.Status;agent=$_.Agent;session=$_.Session;branch=$_.Branch;worktree=$_.Worktree;commit=$_.Commit;block=$block;resumeDelivery=$_.ResumeDelivery;stateReason=$_.StateReason;operationsRequiringInspection=$attention;correctionIntent=$_.CorrectionIntent;correctionAdmission=$_.CorrectionAdmission;correctionDelivery=$null;correction=(Get-WishCorrectionProjection $_)}
    })
    return [ordered]@{contract='wish-queue-status-v1';capabilities=@{obsoleteCorrectionRegistration='wish-obsolete-correction-registration-v1';dependencyObservation='wish-dependencies-v1';executorAdmission='interchangeable-slots-v1';lockLifecycle='workspace-operation-v1';operationReconciliation='workspace-reconciliation-v1';operationResolution='workspace-interruption-resolution-v1'};observedAt=[DateTimeOffset]::UtcNow;processor=$processor;
        supervision=$task;supervisionError=$taskError;total=$filtered.Count;nextOffset=$(if ($Offset+$rows.Count -lt $filtered.Count) {$Offset+$rows.Count} else {$null});
        counts=@{new=@($Items|Where-Object Status -eq new).Count;active=@($Items|Where-Object Status -eq active).Count;waiting=@($Items|Where-Object Status -eq waiting).Count;blocked=@($Items|Where-Object Status -eq blocked).Count;deferred=@($Items|Where-Object Status -eq deferred).Count;cancelled=@($Items|Where-Object Status -eq cancelled).Count};
        slots=@(foreach($number in 1..3) { $owner=@($Items|Where-Object {$_.Status -eq 'active' -and $_.Agent -ceq "pool-$number"});@{agent="pool-$number";taskIds=@($owner|ForEach-Object Id)} });tasks=$rows}
}
