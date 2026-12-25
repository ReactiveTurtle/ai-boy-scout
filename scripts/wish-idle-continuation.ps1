# Canonical queue owner only. Plugin events are hints, never admission or approval.
function Assert-WishIdleIdentity {
    if (!$task -or $task.Session -cne $Session -or $task.Worktree -ne $tree -or $task.Branch -cne $branch -or
        (GitAt $tree branch --show-current) -cne $branch -or @($items|Where-Object {$_.Id -ne $Id -and $_.Session -ceq $Session}).Count) { throw 'IdleOriginalIdentityChanged' }
}
function Assert-WishIdleAdmission {
    Assert-WishIdleIdentity
    if ($task.Status -cne 'active' -or $task.Block -or $task.WaitReturnState -or (Get-WishCorrectionPhase $task) -cnotin @('None','Closed','HandedOff')) { throw 'IdleTaskNotAdmitted' }
    if ((Get-WishHistoryContinuity $task).state -cnotin @('Complete','AcknowledgedIncomplete')) { throw 'IdleHistoryUnknown' }
    AssertWishTransition
    if ($task.ResumeDelivery -and $task.ResumeDelivery.state -cnotin @('Sent','NotSent')) { throw 'IdleOriginalDeliveryUnknown' }
    # Even owner-resolved Unknown is not authorization for this automated path.
    if (@($task.LockOperations|Where-Object {$_ -and $_.phase -cnotin @('Completed','Failed')}).Count) { throw 'IdleOriginalCommandNotTerminal' }
    Assert-WishOriginalOperations
    $active=@($items|Where-Object Status -ceq active)
    if ($active.Count -gt 3 -or @($active|Where-Object Agent -ceq $task.Agent).Count -ne 1 -or $task.Agent -cnotmatch '^pool-[123]$') { throw 'IdleSlotUnavailable' }
    # This operation never admits blocked/waiting work or removes a dependency.
}
function Get-WishIdleResult($Delivery,[string]$Code) {
    [pscustomobject]@{contract='wish-idle-continuation-v1';taskId=$Id;session=$Session;state=$(if($Delivery){$Delivery.state}else{'NotStarted'});requestId=$Delivery.requestId;expectedIdleId=$Delivery.expectedIdleId;code=$Code;receipt=$Delivery.receipt}
}
function Get-WishIdleAddress($Phase) {
    $bytes=(Invoke-WishCorrectionHttp $Phase $null Projects).bytes
    $options=[System.Text.Json.JsonDocumentOptions]::new();$options.MaxDepth=16
    $document=[System.Text.Json.JsonDocument]::Parse([ReadOnlyMemory[byte]]$bytes,$options)
    try {
        Assert-WishCorrectionJsonNode $document.RootElement
        if ($document.RootElement.ValueKind -ne 'Array' -or $document.RootElement.GetArrayLength() -gt 256) { throw 'IdleProjectCatalogueInvalid' }
        $matches=@(foreach($row in $document.RootElement.EnumerateArray()) {
            if (Test-WishCorrectionDirectory (Get-WishCorrectionString $row 'fullPath') $root) { Get-WishCorrectionString $row 'id' 36 }
        })
        if ($matches.Count -ne 1) { throw 'IdleProjectNotFound; подключите проект TodoGraph, не другой repositoryRoot.' }
        $address=[pscustomobject]@{projectId=$matches[0];externalLinkId=$null;originalSession=$Session;originalWorktree=$task.Worktree}
    } finally { $document.Dispose() }
    $bytes=(Invoke-WishCorrectionHttp $Phase $address Lookup).bytes
    $document=Read-WishCorrectionJson $bytes
    try {
        $node=$document.RootElement
        Assert-WishCorrectionValue $node 'contract' 'external-chat-existing-link-v1'
        Assert-WishCorrectionValue $node 'projectId' $address.projectId
        Assert-WishCorrectionValue $node 'sessionId' $Session
        if (!(Test-WishCorrectionDirectory (Get-WishCorrectionString $node 'directory') $task.Worktree)) { throw 'IdleLookupIdentityChanged' }
        $null=Get-WishCorrectionTime $node 'observedAt' ([DateTimeOffset]::UtcNow) -Fresh
        $value=[System.Text.Json.JsonElement]::new()
        if ($node.TryGetProperty('linkId',[ref]$value) -and $value.ValueKind -ceq [System.Text.Json.JsonValueKind]::Null) { throw 'IdleExistingLinkMissing; подключите существующий чат через Чат разработки, без создания нового.' }
        $address.externalLinkId=Get-WishCorrectionString $node 'linkId' 36
        $id=[guid]::Empty
        if (![guid]::TryParseExact($address.externalLinkId,'D',[ref]$id) -or $id -eq [guid]::Empty) { throw 'IdleExistingLinkMissing; подключите существующий чат через Чат разработки, без создания нового.' }
        return $address
    } finally { $document.Dispose() }
}
function Invoke-WishIdleContinuation {
    $lease=$guard;$phase=$null
    try {
        if ($task.Session -cne $Session) { throw 'IdleOriginalOwnerChanged' }
        $entries=@($task.IdleContinuations|Where-Object {$_})
        $pending=@($entries|Where-Object {$_.state -cin @('Sending','Unknown')})
        if ($pending.Count -gt 1) { throw 'IdleDeliveryJournalInvalid' }
        $original=$null
        if ($Action -ceq 'continuation-status') {
            if ($RequestId -cnotmatch '\A[a-f0-9-]{36}\z') { throw 'Укажите original RequestId.' }
            $found=@($entries|Where-Object requestId -ceq $RequestId)
            if ($found.Count -ne 1) { throw 'IdleOriginalReceiptMissing; новый UUID/POST запрещены.' }
            $original=$found[0]
        } elseif ($pending.Count) { $original=$pending[0] }
        if ($original -and $original.state -cnotin @('Sending','Unknown')) { return Get-WishIdleResult $original 'OriginalTerminal' }
        $winner=$false
        if (!$original) {
            if ($ExpectedHistoryCount -lt 1 -or $task.History.Count -ne $ExpectedHistoryCount -or $ExpectedRevision -cnotmatch '\A[a-f0-9]{64}\z' -or (Get-WishCorrectionRevision $task) -cne $ExpectedRevision) { throw 'IdleCASChanged' }
            Assert-WishIdleAdmission
            $revision=Get-WishCorrectionRevision $task
            $lease.Dispose();$lease=$null
            $phase=New-WishCorrectionHttpPhase
            $address=Get-WishIdleAddress $phase
            $phase.client.Dispose();$phase=New-WishCorrectionHttpPhase
            $link=Read-WishCorrectionLink (Invoke-WishCorrectionHttp $phase $address Link).bytes $address ([DateTimeOffset]::UtcNow)
            $facts=Read-WishCorrectionFacts (Invoke-WishCorrectionHttp $phase $address Facts).bytes $address ([DateTimeOffset]::UtcNow)
            $lease=Enter-WishCorrectionRegistry
            $items=@(ReadWishItems);$task=$items|Where-Object Id -eq $Id
            if (!$task -or (Get-WishCorrectionRevision $task) -cne $revision) { throw 'IdleCASChangedDuringObservation' }
            Assert-WishIdleAdmission
            Assert-WishCorrectionObservationWindow $phase $facts $link
            $entries=@($task.IdleContinuations|Where-Object {$_})
            if ($entries.Count -and $entries[-1].state -ceq 'NotSent') { return Get-WishIdleResult $entries[-1] 'AddressedDecisionRequired' }
            $seen=@($entries|Where-Object expectedIdleId -ceq $facts.expectedIdleId)
            if ($seen.Count) { return Get-WishIdleResult $seen[0] 'BoundaryAlreadyHandled' }
            if ($entries.Count -ge 64) { throw 'IdleContinuationLimit; требуется решение владельца, история не очищается.' }
            # One reminder until actual queue-owner progress. A reminder's own final
            # answer must not cause an endless self-nudge loop on new native IDs.
            if ($entries.Count -and $entries[-1].sourceHistoryCount -eq $task.History.Count) { return Get-WishIdleResult $entries[-1] 'AwaitingOwnerProgress' }
            $request=[guid]::NewGuid().ToString('D')
            $text="Служебное автоматическое продолжение исходной задачи №$Id. Это НЕ сообщение человека, ответ, согласие, новое поручение или разрешение повторить команду. Сверьте прежнюю просьбу и фактическое состояние: если следующий шаг уже разрешён — выполните его; если нужно новое решение — штатно wait и задайте конкретный question. Не продолжайте отказ, отмену, отсрочку, настоящее ожидание человека, живую команду или Unknown; сверяйте только original receipt. Не делайте push/restart/reload/Recover без адресного разрешения. До установочных действий прочитайте прежнее QUEUE-UPDATE-01 из канонического '$root/AGENTS.md' и ограничения конкретной задачи. Сохраните исходные session/worktree и историю."
            $original=[pscustomobject]@{contract='wish-idle-continuation-v1';requestId=$request;nativeMessageId=('msg_tg_cont_'+([guid]$request).ToString('N'));text=$text;address=$address;directory=$link.directory;expectedIdleId=$facts.expectedIdleId;expectedAssistantId=$facts.expectedAssistantId;payloadFingerprint='';state='Sending';preparedAt=[DateTimeOffset]::UtcNow.ToString('o');sourceHistoryCount=$task.History.Count;sourceRevision=$revision;boundary=$facts;receipt=$null}
            $original.payloadFingerprint=Get-WishCorrectionFingerprint $address $original
            $task|Add-Member -Force NoteProperty IdleContinuations (@($entries)+$original)
            SaveWish $task active|Out-Null
            $winner=$true
        }
        $address=$original.address
        if ($address.originalSession -cne $Session -or $address.originalWorktree -cne $task.Worktree -or (Get-WishCorrectionFingerprint $address $original) -cne $original.payloadFingerprint) { throw 'IdleOriginalDeliveryChanged' }
        if ($lease) { $lease.Dispose();$lease=$null }
        if ($phase) { $phase.client.Dispose() };$phase=New-WishCorrectionHttpPhase
        $observation=$null
        try {
            $operation=if($winner){'Submit'}else{'Receipt'}
            $observation=Read-WishCorrectionReceipt (Invoke-WishCorrectionHttp $phase $address $operation $original).bytes $address $original ([DateTimeOffset]::UtcNow)
        } catch { } # Missing/invalid/lost response is Unknown, never NotSent or a POST retry.
        $lease=Enter-WishCorrectionRegistry
        $items=@(ReadWishItems);$task=$items|Where-Object Id -eq $Id
        if (!$task -or $task.Session -cne $Session) { throw 'IdleOriginalOwnerChanged' }
        $stored=@($task.IdleContinuations|Where-Object requestId -ceq $original.requestId)
        if ($stored.Count -ne 1 -or $stored[0].payloadFingerprint -cne $original.payloadFingerprint) { throw 'IdleOriginalDeliveryChanged' }
        $stored=$stored[0]
        if ($stored.state -cin @('Sent','NotSent')) { return Get-WishIdleResult $stored 'OriginalTerminal' }
        $stored.state=if($observation){$observation.state}else{'Unknown'}
        if ($observation) { $stored.receipt=$observation }
        SaveWish $task $task.Status|Out-Null
        return Get-WishIdleResult $stored 'OriginalReceipt'
    } finally { if ($lease) {$lease.Dispose()};if ($phase) {$phase.client.Dispose()} }
}
