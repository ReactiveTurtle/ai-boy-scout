# Canonical queue-owner Q2 only. Called by wishes.ps1 under its original lock.
# No dispatcher, provider, alternate registry, public proof parameter or retry path.
function Enter-WishCorrectionRegistry {
    $clock=[Diagnostics.Stopwatch]::StartNew()
    do {
        $lease=Open-WorkspaceLockFile (Join-Path $queue 'registry.lock') None
        if ($lease) { return $lease }
        if ($clock.Elapsed.TotalSeconds -gt 30) { throw 'CorrectionRegistryBusy' }
        Start-Sleep -Milliseconds 80
    } while ($true)
}
function Assert-WishCorrectionSource {
    if ($task.Session -cne $Session -or $task.Worktree -ne $tree -or $task.Branch -cne $branch -or (GitAt $tree branch --show-current) -cne $branch -or $ExpectedCorrection -eq [guid]::Empty -or $task.CorrectionIntent.correctionId -cne $ExpectedCorrection.ToString('D')) { throw 'CorrectionOriginalIdentityChanged' }
    $null=Get-WishCorrectionPhase $task
}
function Assert-WishCorrectionOriginalGuards([switch]$Admission) {
    Assert-WishCorrectionSource
    AssertWishTransition
    if ($task.WaitReturnState) { throw 'CorrectionQuestionPending' }
    if ($null -ne $task.ResumeDelivery) {
        $old=$task.ResumeDelivery
        if ($old.state -isnot [string] -or $old.state -cnotin @('Sent','NotSent') -or $old.id -isnot [string] -or $old.id -cnotmatch '\Amsg_\S+\z' -or $old.blockId -isnot [string] -or $old.blockId -cnotmatch '\A[a-f0-9]{32}\z') { throw 'CorrectionOriginalDeliveryUnknown' }
    }
    Assert-WishOriginalOperations
    if ($Admission) {
        if (@($items|Where-Object {$_.Id -ne $task.Id -and $_.Session -ceq $Session}).Count) { throw 'CorrectionSessionAlreadyOwned' }
        $active=@($items|Where-Object {$_.Status -ceq 'active' -and $_.Id -ne $task.Id})
        $resourceWaits=@($items|Where-Object {$_.Id -ne $task.Id -and $_.Status -ceq 'blocked' -and $_.Block.kind -cin @('build-test.lock','todograph-update.lock')})
        if ($active.Count+$resourceWaits.Count -ge 9) { throw 'CorrectionIssuedLimit' }
        $slot=GetWishAdmissionSlot
        if (!$slot -or ($task.Status -ceq 'active' -and $slot -cne $task.Agent)) { throw 'CorrectionSlotUnavailable' }
        return $slot
    }
}
# Shared proof, not shared admission: idle continuation also requires every command
# to be terminal, so it cannot use a policy resolution as permission to repeat work.
function Assert-WishOriginalOperations {
    foreach ($operation in @($task.LockOperations|Where-Object {$_})) {
        $kind=Split-Path $operation.lockPath -Leaf
        $allowed=@(foreach($base in @($root,$task.Worktree)){[IO.Path]::GetFullPath((Join-Path $base "artifacts/$kind"))})
        if ($operation.requestId -cnotmatch '\A[a-f0-9]{32}\z' -or $operation.sessionId -cne $Session -or $kind -cnotin @('build-test.lock','todograph-update.lock') -or [IO.Path]::GetFullPath($operation.lockPath) -notin $allowed -or $operation.phase -cnotin @('Created','Queued','Acquired','Delegating','Executing','Completed','Failed')) { throw 'CorrectionOriginalOperationInvalid' }
        $path=Join-Path "$($operation.lockPath).operations" "$($operation.requestId).json"
        if ((Get-WorkspaceLeaseState $path) -cne 'Free') { throw 'CorrectionOriginalLeaseUnknown' }
        if ($operation.phase -cin @('Created','Queued','Acquired','Delegating','Executing')) {
            if (!(Test-WorkspaceReconciledTransition $task $operation $root)) { throw 'CorrectionOriginalOperationUnknown' }
        } else {
            $receipt=Read-WorkspaceOperation $path
            foreach ($record in @($operation,$receipt)) {
                foreach ($field in 'contract','requestId','sessionId','processId','processStartedAt','hostName','lockPath','command','parentRequestId','createdAt','updatedAt','phase','exitCode') {
                    if (!$record.PSObject.Properties[$field]) { throw 'CorrectionOriginalTerminalIncomplete' }
                }
                foreach ($field in 'contract','requestId','sessionId','processStartedAt','hostName','lockPath','command','createdAt','updatedAt','phase') {
                    if ($record.$field -isnot [string] -or ($field -cne 'command' -and [string]::IsNullOrWhiteSpace($record.$field))) { throw 'CorrectionOriginalTerminalInvalid' }
                }
                $started=[DateTimeOffset]::MinValue;$created=$started;$updated=$started
                if ($record.contract -cne 'workspace-operation-v1' -or $record.hostName -cne [Environment]::MachineName -or ($record.processId -isnot [int] -and $record.processId -isnot [long]) -or $record.processId -le 0 -or $record.processId -gt [int]::MaxValue -or ($null -ne $record.parentRequestId -and $record.parentRequestId -isnot [string]) -or ![DateTimeOffset]::TryParse($record.processStartedAt,[ref]$started) -or ![DateTimeOffset]::TryParse($record.createdAt,[ref]$created) -or ![DateTimeOffset]::TryParse($record.updatedAt,[ref]$updated) -or $started -gt $created -or $created -gt $updated -or $updated -gt [DateTimeOffset]::UtcNow.AddSeconds(5) -or $record.phase -cnotin @('Completed','Failed') -or ($record.exitCode -isnot [int] -and $record.exitCode -isnot [long]) -or ($record.phase -ceq 'Completed' -and $record.exitCode -ne 0) -or ($record.phase -ceq 'Failed' -and $record.exitCode -eq 0)) { throw 'CorrectionOriginalTerminalInvalid' }
            }
            foreach ($field in 'contract','requestId','sessionId','processId','processStartedAt','hostName','lockPath','command','parentRequestId','createdAt','phase','exitCode') {
                if ($operation.$field -cne $receipt.$field) { throw 'CorrectionOriginalTerminalChanged' }
            }
            if ((Get-WorkspaceLeaseState $path) -cne 'Free') { throw 'CorrectionOriginalLeaseUnknown' }
        }
    }
}
function Add-WishCorrectionEvent([string]$Target,[string]$Kind,[string]$EventId) {
    $detail=[pscustomobject]@{correctionId=$task.CorrectionIntent.correctionId;requestId=$task.CorrectionDelivery.requestId;eventId=$EventId}
    if ($Kind -ceq 'correctionPublication') { $detail|Add-Member NoteProperty archiveOriginalBlock $task.CorrectionIntent.archiveOriginalBlock }
    $from=$task.History[-1].to
    $reason=if ($Kind -ceq 'correctionPublication') {'Адресный correction: машинный допуск; acceptance и выполнение ещё не подтверждены.'} else {'Correction закрыт без отправки; повтор только по новому адресному решению.'}
    $event=[pscustomobject]@{at=[DateTimeOffset]::UtcNow.ToString('o');from=$from;to=$Target;session=$task.Session;reason=$reason;blockId=$null;blockKind=$null;dependsOn=@()}
    $event|Add-Member NoteProperty $Kind $detail
    $task|Add-Member -Force NoteProperty History (@($task.History)+$event)
    $task|Add-Member -Force NoteProperty StateReason $reason
}
function Complete-WishCorrectionRollback {
    Assert-WishCorrectionOriginalGuards
    $old=@($task.History|Where-Object {$_.correctionRollback.correctionId -ceq $task.CorrectionIntent.correctionId})
    if (!$old.Count) { Add-WishCorrectionEvent blocked correctionRollback ([guid]::NewGuid().ToString('D')) }
    elseif ($old.Count -ne 1 -or $task.History[-1].correctionRollback.eventId -cne $old[0].correctionRollback.eventId) { throw 'CorrectionRollbackHistoryChanged' }
    $task|Add-Member -Force NoteProperty Block $null
    $task.CorrectionAdmission.state='Closed'
    $task.CorrectionAdmission.admitted=$false
    SaveWish $task blocked -PreserveCorrectionHistory|Out-Null
}
function Test-WishCorrectionBoundary($Facts,$Link,$Delivery) {
    return $Link.directory -ceq $Delivery.directory -and $Facts.expectedIdleId -ceq $Delivery.expectedIdleId -and $Facts.expectedAssistantId -ceq $Delivery.expectedAssistantId -and $Facts.idleCreated -eq $Delivery.boundary.idleCreated -and $Facts.assistantCompleted -eq $Delivery.boundary.assistantCompleted
}
function Assert-WishCorrectionObservationWindow($Phase,$Facts,$Link) {
    $now=[DateTimeOffset]::UtcNow
    if ($Phase.clock.Elapsed.TotalSeconds -gt 65 -or [DateTimeOffset]::Parse($Facts.startedAt) -lt $now.AddSeconds(-60) -or [DateTimeOffset]::Parse($Facts.finishedAt) -gt $now -or ($Link -and [DateTimeOffset]::Parse($Link.observedAt) -lt $now.AddSeconds(-60))) { throw 'CorrectionObservationExpiredBeforePublication' }
}
function Invoke-WishCorrectionLifecycle {
    $lease=$guard;$phaseClient=$null
    try {
        Assert-WishCorrectionSource
        if ($ExpectedHistoryCount -lt 1 -or $task.History.Count -ne $ExpectedHistoryCount -or $ExpectedRevision -cnotmatch '\A[a-f0-9]{64}\z' -or (Get-WishCorrectionRevision $task) -cne $ExpectedRevision) { throw 'CorrectionCASChanged' }
        $phase=Get-WishCorrectionPhase $task
        $address=$task.CorrectionIntent
        if ($Action -ceq 'prepare-correction' -and $phase -cin @('Prepared','Sending','Unknown','Sent','HandedOff','ClosedNotSent','ClosedLocalNotStarted')) { return [pscustomobject](Get-WishCorrectionProjection $task) }
        if ($Action -ceq 'correction-delivery' -and $phase -cin @('ClosedNotSent','ClosedLocalNotStarted','HandedOff')) { return [pscustomobject](Get-WishCorrectionProjection $task) }
        if ($phase -ceq 'RollbackInterrupted') { Complete-WishCorrectionRollback;return [pscustomobject](Get-WishCorrectionProjection $task) }
        if ($Action -ceq 'prepare-correction' -and $phase -cnotin @('Requested','PublicationInterrupted')) { throw 'CorrectionPreparationUnavailable' }
        if ($Action -ceq 'correction-delivery' -and $phase -cnotin @('Prepared','Sending','Unknown','Sent')) { throw 'CorrectionNotPublished' }
        if ($phase -cin @('Requested','PublicationInterrupted','Prepared')) { $null=Assert-WishCorrectionOriginalGuards -Admission }
        $revision=Get-WishCorrectionRevision $task
        $original=$task.CorrectionDelivery
        $lease.Dispose();$lease=$null
        $phaseClient=New-WishCorrectionHttpPhase
        if ($Action -ceq 'prepare-correction') {
            $bytes=(Invoke-WishCorrectionHttp $phaseClient $address Link).bytes
            $link=Read-WishCorrectionLink $bytes $address ([DateTimeOffset]::UtcNow)
            $bytes=(Invoke-WishCorrectionHttp $phaseClient $address Facts).bytes
            $facts=Read-WishCorrectionFacts $bytes $address ([DateTimeOffset]::UtcNow)
            $lease=Enter-WishCorrectionRegistry
            $items=@(ReadWishItems);$task=$items|Where-Object Id -eq $Id
            if (!$task -or (Get-WishCorrectionRevision $task) -cne $revision) { throw 'CorrectionCASChangedDuringObservation' }
            $slot=Assert-WishCorrectionOriginalGuards -Admission
            Assert-WishCorrectionObservationWindow $phaseClient $facts $link
            if ($original -and !(Test-WishCorrectionBoundary $facts $link $original)) {
                $task.CorrectionDelivery.state='ClosedLocalNotStarted'
                $task.CorrectionDelivery|Add-Member -Force NoteProperty localClosure 'BoundaryChangedBeforePossibleSubmit'
                Complete-WishCorrectionRollback
                return [pscustomobject](Get-WishCorrectionProjection $task)
            }
            if (!$original) {
                $request=[guid]::NewGuid().ToString('D');$now=[DateTimeOffset]::UtcNow.ToString('o')
                $text="[WISH_CONTINUE]`nПродолжите исходное поручение №$($task.Id) в этой же сессии и worktree. Адресно исключена только прежняя зависимость; остальные guards и разрешения сохраняются.`n$($task.Title)`n$($task.Description)`nРешение: $($address.reason)"
                $text+="`nДо установочных действий при продолжении и восстановлении прочитайте QUEUE-UPDATE-01 из канонического '$root/AGENTS.md': прежнее постоянное разрешение владельца на штатное локальное обновление результата задач очереди boy-scout без повторного вопроса, его границы и исключения. Это не новое разрешение; запреты конкретной задачи и guards сохраняются."
                if ($text.Length -gt 8000) { throw 'CorrectionTextLimit' }
                $delivery=[pscustomobject]@{contract='wish-obsolete-correction-delivery-v1';correctionId=$address.correctionId;requestId=$request;nativeMessageId=('msg_tg_cont_'+([guid]$request).ToString('N'));text=$text;directory=$link.directory;expectedIdleId=$facts.expectedIdleId;expectedAssistantId=$facts.expectedAssistantId;payloadFingerprint='';state='Prepared';preparedAt=$now;publicationEventId=[guid]::NewGuid().ToString('D');boundary=$facts;receipt=$null}
                $delivery.payloadFingerprint=Get-WishCorrectionFingerprint $address $delivery
                $task|Add-Member -Force NoteProperty CorrectionDelivery $delivery
                $task|Add-Member -Force NoteProperty CorrectionAdmission ([pscustomobject]@{contract='wish-obsolete-correction-lifecycle-v1';state='Prepared';admitted=$true;checkedAt=$facts.finishedAt;initialProposedSlot=$slot;actualSlot=$slot;linkObservedAt=$link.observedAt;sourceRevision=$revision})
                Add-WishCorrectionEvent active correctionPublication $delivery.publicationEventId
            } else {
                $task.CorrectionAdmission.actualSlot=$slot
                $task.CorrectionAdmission.checkedAt=$facts.finishedAt
            }
            $task.Agent=$slot;$task|Add-Member -Force NoteProperty Block $null
            SaveWish $task active -PreserveCorrectionHistory|Out-Null
            return [pscustomobject](Get-WishCorrectionProjection $task)
        }
        $winner=$false
        if ($phase -ceq 'Prepared') {
            $bytes=(Invoke-WishCorrectionHttp $phaseClient $address Facts).bytes
            $facts=Read-WishCorrectionFacts $bytes $address ([DateTimeOffset]::UtcNow)
            $lease=Enter-WishCorrectionRegistry
            $items=@(ReadWishItems);$task=$items|Where-Object Id -eq $Id
            if (!$task -or (Get-WishCorrectionRevision $task) -cne $revision) { throw 'CorrectionCASChangedDuringObservation' }
            $null=Assert-WishCorrectionOriginalGuards -Admission
            Assert-WishCorrectionObservationWindow $phaseClient $facts $null
            if (!(Test-WishCorrectionBoundary $facts ([pscustomobject]@{directory=$original.directory}) $original)) {
                $task.CorrectionDelivery.state='ClosedLocalNotStarted'
                $task.CorrectionDelivery|Add-Member -Force NoteProperty localClosure 'BoundaryChangedBeforePossibleSubmit'
                Complete-WishCorrectionRollback
                return [pscustomobject](Get-WishCorrectionProjection $task)
            }
            $task.CorrectionDelivery.state='Sending'
            $task.CorrectionDelivery|Add-Member -Force NoteProperty sendingAt ([DateTimeOffset]::UtcNow.ToString('o'))
            SaveWish $task active -PreserveCorrectionHistory|Out-Null
            $winner=$true
            $lease.Dispose();$lease=$null
        }
        $observation=$null
        try {
            # Only this invocation's successful durable Prepared->Sending may POST.
            # Every subsequent invocation, including a crash-before-POST, GETs only.
            $operation=if ($winner) {'Submit'} else {'Receipt'}
            $bytes=(Invoke-WishCorrectionHttp $phaseClient $address $operation $original).bytes
            $observation=Read-WishCorrectionReceipt $bytes $address $original ([DateTimeOffset]::UtcNow)
        } catch { $observation=$null } # No receipt/404/invalid/error is not NotSent.
        $lease=Enter-WishCorrectionRegistry
        $items=@(ReadWishItems);$task=$items|Where-Object Id -eq $Id
        Assert-WishCorrectionSource
        if ($task.CorrectionDelivery.requestId -cne $original.requestId -or $task.CorrectionDelivery.payloadFingerprint -cne $original.payloadFingerprint) { throw 'CorrectionOriginalDeliveryChanged' }
        if ($task.CorrectionDelivery.state -cin @('Sent','HandedOff')) { return [pscustomobject](Get-WishCorrectionProjection $task) }
        if ($task.CorrectionDelivery.state -cin @('NotSent','ClosedLocalNotStarted')) {
            if ($task.Status -ceq 'active') { Complete-WishCorrectionRollback }
            return [pscustomobject](Get-WishCorrectionProjection $task)
        }
        if ($observation) { $task.CorrectionDelivery.receipt=$observation }
        $task.CorrectionDelivery.state=if ($observation) {$observation.state} else {'Unknown'}
        $task.CorrectionDelivery|Add-Member -Force NoteProperty lastCheckedAt ([DateTimeOffset]::UtcNow.ToString('o'))
        SaveWish $task active -PreserveCorrectionHistory|Out-Null
        if ($task.CorrectionDelivery.state -ceq 'NotSent') { Complete-WishCorrectionRollback }
        return [pscustomobject](Get-WishCorrectionProjection $task)
    } finally {
        if ($lease) { $lease.Dispose() }
        if ($phaseClient) { $phaseClient.client.Dispose() }
    }
}
