# Public read projection of the existing queue owner, not a second registry.
function Assert-WishIdleAction($Item,[string]$Operation) {
    if ($null -ne $Item.IdleContinuations) {
        if ($Item.IdleContinuations -isnot [array] -or $Item.IdleContinuations.Count -gt 64) { throw 'IdleDeliveryJournalInvalid' }
        $requests=[Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        $boundaries=[Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        foreach ($d in $Item.IdleContinuations) {
            $id=[guid]::Empty
            if ($d.contract -cne 'wish-idle-continuation-v1' -or $d.state -cnotin @('Sending','Unknown','Sent','NotSent') -or
                $d.requestId -isnot [string] -or ![guid]::TryParseExact($d.requestId,'D',[ref]$id) -or $id -eq [guid]::Empty -or
                !$requests.Add($d.requestId) -or $d.expectedIdleId -isnot [string] -or $d.expectedIdleId -cnotmatch '^msg_\S+$' -or !$boundaries.Add($d.expectedIdleId) -or
                $d.address.originalSession -cne $Item.Session -or $d.address.originalWorktree -cne $Item.Worktree -or $d.payloadFingerprint -cnotmatch '^[A-F0-9]{64}$') { throw 'IdleDeliveryJournalInvalid' }
            [string[]]$tuple=@('external-chat-conditional-continuation-v1','development-chat',$d.address.projectId,$d.address.externalLinkId,$d.address.originalSession,$d.directory,$d.requestId,$d.nativeMessageId,$d.expectedIdleId,$d.expectedAssistantId,$d.text)
            $json=[System.Text.Json.JsonSerializer]::Serialize[string[]]($tuple,[System.Text.Json.JsonSerializerOptions]::new())
            if ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($json))) -cne $d.payloadFingerprint) { throw 'IdleDeliveryJournalInvalid' }
            if ($d.state -cin @('Sent','NotSent') -and ($d.receipt.state -cne $d.state -or $d.receipt.requestId -cne $d.requestId -or $d.receipt.payloadFingerprint -cne $d.payloadFingerprint)) { throw 'IdleDeliveryJournalInvalid' }
        }
    }
    $pending=@($Item.IdleContinuations|Where-Object {$_.state -cin @('Sending','Unknown')})
    if ($pending.Count -and $Operation -cnotin @('continue-idle','continuation-status','check-block','inspect-operation')) {
        throw 'IdleContinuationUnknown: только continuation-status по original RequestId; не повторять POST и не освобождать слот.'
    }
}
function Get-WishHistoryPrefixFingerprint($Item,[int]$Count) {
    if ($Count -lt 1 -or $Count -gt 4096 -or $Count -gt $Item.History.Count) { throw 'HistoryCheckpointPrefixLimit' }
    $json=ConvertTo-Json -InputObject @($Item.History | Select-Object -First $Count) -Depth 32 -Compress -WarningAction Stop
    $bytes=[Text.Encoding]::UTF8.GetBytes($json)
    if ($bytes.Length -gt 1MB) { throw 'HistoryCheckpointPrefixLimit' }
    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)).ToLowerInvariant()
}
function Assert-WishHistorySequence($Item,[switch]$AllowMissingPrefix) {
    if ($Item.History -isnot [array] -or !$Item.History.Count) { throw 'Неполная история; перечитайте list без перезаписи прежних событий.' }
    $checkpoint=$Item.HistoryCheckpoint
    $missing=$Item.History[0].from -cne ''
    if ($missing -and !$AllowMissingPrefix -and $null -eq $checkpoint) { throw 'История не содержит начала; требуется адресный checkpoint-history, не выдуманные события.' }
    $previousState=if ($missing) { $Item.History[0].from } else { '' }
    if ($missing -and $previousState -cnotin @('new','active','waiting','blocked','deferred','cancelled','review','done')) { throw 'HistoryCheckpointStartInvalid' }
    $previousAt=[DateTimeOffset]::MinValue
    foreach ($entry in $Item.History) {
        foreach ($field in @('at','from','to','session','reason','blockId','blockKind','dependsOn')) {
            if (!$entry -or !$entry.PSObject.Properties[$field]) { throw 'Неполная история; автоматическое ожидание не разрешено для legacy записи.' }
        }
        $at=[DateTimeOffset]::MinValue
        if ($entry.from -isnot [string] -or $entry.to -isnot [string] -or $entry.from -cne $previousState -or $entry.to -cnotin @('new','active','waiting','blocked','deferred','cancelled','review','done') -or ($previousState -eq '' -and $entry.to -cne 'new') -or $entry.at -isnot [string] -or ![DateTimeOffset]::TryParse($entry.at,[ref]$at) -or $at -lt $previousAt -or $at -gt [DateTimeOffset]::UtcNow.AddSeconds(5) -or $entry.session -isnot [string] -or $entry.reason -isnot [string]) { throw 'История переходов непоследовательна; восстановите её проверяемость без перезаписи прежних событий.' }
        $previousState=$entry.to;$previousAt=$at
    }
    $events=@($Item.History | Where-Object { $null -ne $_.historyCheckpoint })
    if ($null -ne $checkpoint) {
        $c=$checkpoint;$at=[DateTimeOffset]::MinValue
        foreach ($field in 'contract','requestId','originalSession','originalWorktree','originalBranch','expectedBlock','originalRevision','prefixFingerprint','createdAt','approvalReference','reason') {
            if ($c.$field -isnot [string]) { throw 'HistoryCheckpointInvalid' }
        }
        if (!$missing -or $c -isnot [pscustomobject] -or $c.contract -cne 'wish-history-checkpoint-v1' -or $c.prefixComplete -isnot [bool] -or $c.prefixComplete -or ($c.taskId -isnot [int] -and $c.taskId -isnot [long]) -or $c.taskId -ne $Item.Id -or $c.originalSession -cne $Item.Session -or $c.originalWorktree -cne $Item.Worktree -or $c.originalBranch -cne $Item.Branch -or ($c.baseHistoryCount -isnot [int] -and $c.baseHistoryCount -isnot [long]) -or $c.baseHistoryCount -lt 1 -or $c.baseHistoryCount -ge $Item.History.Count -or $c.requestId -cnotmatch '\A[a-f0-9]{32}\z' -or $c.expectedBlock -cnotmatch '\A[a-f0-9]{32}\z' -or $c.originalRevision -cnotmatch '\A[a-f0-9]{64}\z' -or $c.prefixFingerprint -cnotmatch '\A[a-f0-9]{64}\z' -or $c.approvalReference -isnot [string] -or [string]::IsNullOrWhiteSpace($c.approvalReference) -or $c.approvalReference.Length -gt 512 -or $c.reason -isnot [string] -or [string]::IsNullOrWhiteSpace($c.reason) -or $c.reason.Length -gt 2000 -or $c.createdAt -isnot [string] -or ![DateTimeOffset]::TryParse($c.createdAt,[ref]$at) -or $events.Count -ne 1) { throw 'HistoryCheckpointInvalid' }
        $event=$Item.History[$c.baseHistoryCount]
        if ($c.prefixFingerprint -cne (Get-WishHistoryPrefixFingerprint $Item $c.baseHistoryCount) -or $at -lt [DateTimeOffset]::Parse($Item.History[$c.baseHistoryCount-1].at) -or $at -gt [DateTimeOffset]::Parse($event.at) -or $event.from -cne 'blocked' -or $event.to -cne 'blocked' -or $event.session -cne $c.originalSession -or $event.reason -cne $c.reason -or $event.blockId -cne $c.expectedBlock -or $event.blockKind -cne 'wish-dependency' -or (ConvertTo-Json -InputObject $event.historyCheckpoint -Depth 32 -Compress -WarningAction Stop) -cne (ConvertTo-Json -InputObject $c -Depth 32 -Compress -WarningAction Stop)) { throw 'HistoryCheckpointBindingChanged' }
    } elseif ($events.Count) { throw 'HistoryCheckpointMissing' }
    return $missing
}
function Assert-WishStateHistory($Item,[string]$State,[string]$Owner,[switch]$AllowMissingPrefix) {
    $null=Assert-WishHistorySequence $Item -AllowMissingPrefix:$AllowMissingPrefix
    $last=$Item.History[-1]
    if ($last.to -cne $State -or $last.session -cne $Owner -or $last.reason -cne $Item.StateReason -or $last.blockId -cne $Item.Block.id -or $last.blockKind -cne 'wish-dependency' -or ($last.dependsOn -join ',') -cne ($Item.Block.dependsOn -join ',')) { throw 'История не подтверждает текущее состояние и исходную блокировку.' }
}

# Registration only. These validators do not authenticate an operator or inspect native sessions.
function Get-WishCorrectionPhase($Item) {
    $intent=$Item.CorrectionIntent;$admission=$Item.CorrectionAdmission
    if ($null -eq $intent -and $null -eq $admission -and $null -eq $Item.CorrectionDelivery) { return 'None' }
    $invalid='Повреждён correction intent; сохраните original intent/history и восстановите owner-контракт. Допуск и повтор доставки запрещены.'
    if ($intent -isnot [pscustomobject] -or $admission -isnot [pscustomobject] -or $intent.contract -cne 'wish-obsolete-correction-intent-v1' -or ($intent.version -isnot [long] -and $intent.version -isnot [int]) -or $intent.version -ne 1) { throw $invalid }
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
    $replacement=$registration.replacesCorrectionId
    if ($replacement) {
        $previous=@($Item.CorrectionAttempts|Where-Object {$_.intent.correctionId -ceq $replacement})
        if ($previous.Count -ne 1 -or $previous[0].delivery.state -cnotin @('NotSent','ClosedLocalNotStarted') -or $previous[0].intent.expectedBlock -cne $intent.expectedBlock -or $previous[0].intent.originalSession -cne $intent.originalSession -or $previous[0].intent.projectId -cne $intent.projectId -or $previous[0].intent.externalLinkId -cne $intent.externalLinkId -or $previous[0].intent.originalWorktree -cne $intent.originalWorktree -or $previous[0].intent.originalBranch -cne $intent.originalBranch) { throw $invalid }
    }
    if ($event.from -cne 'blocked' -or $event.to -cne 'blocked' -or (!$replacement -and $event.blockId -cne $intent.expectedBlock) -or ($replacement -and $null -ne $event.blockId) -or $event.session -cne $intent.originalSession -or $event.reason -cne $intent.reason -or $registration.correctionId -cne $intent.correctionId -or $registration.originalWorktree -cne $intent.originalWorktree -or $registration.originalBranch -cne $intent.originalBranch -or $registration.originalSession -cne $intent.originalSession -or $registration.expectedBlock -cne $intent.expectedBlock -or $registration.obsoleteDependency -ne $intent.obsoleteDependency -or $registration.baseHistoryCount -ne $intent.baseHistoryCount) { throw $invalid }
    if ($null -ne $Item.CorrectionDelivery) { return Get-WishCorrectionDeliveryPhase $Item }
    if ($admission.contract -cne 'wish-obsolete-correction-registration-v1' -or $admission.state -isnot [string] -or $admission.state -cnotin @('Requested','Closed') -or $admission.admitted -isnot [bool] -or $admission.admitted -or $null -ne $admission.checkedAt) { throw $invalid }
    if ($admission.state -ceq 'Requested') {
        if ($admission.reason -cne 'RegistrationOnly' -or $Item.Status -cnotin @('blocked','waiting') -or ($Item.Status -ceq 'blocked' -and $Item.WaitReturnState) -or ($Item.Status -ceq 'waiting' -and $Item.WaitReturnState -cne 'blocked') -or (!$replacement -and ($Item.Block.id -cne $intent.expectedBlock -or ($Item.Block.dependsOn -join ',') -cne [string]$intent.obsoleteDependency)) -or ($replacement -and $null -ne $Item.Block)) { throw $invalid }
        if ($replacement) { Assert-WishCorrectionHistory $Item $Item.Status } else { Assert-WishStateHistory $Item $Item.Status $Item.Session }
    } else {
        $closed=[DateTimeOffset]::MinValue
        if ($admission.closedAt -isnot [string] -or ![DateTimeOffset]::TryParse($admission.closedAt,[ref]$closed) -or $closed -lt $created -or $closed -gt [DateTimeOffset]::UtcNow.AddSeconds(5) -or $admission.closedBy -cne $intent.originalSession -or $admission.closeAction -cnotin @('cancel','defer') -or $admission.reason -isnot [string] -or [string]::IsNullOrWhiteSpace($admission.reason) -or $admission.reason.Length -gt 2000) { throw $invalid }
        $closures=@($Item.History | Where-Object { $_.correctionClosure.correctionId -ceq $intent.correctionId })
        if ($closures.Count -ne 1 -or $closures[0].session -cne $intent.originalSession -or $closures[0].to -cne $(if($admission.closeAction -ceq 'cancel'){'cancelled'}else{'deferred'}) -or $closures[0].correctionClosure.action -cne $admission.closeAction -or $closures[0].reason -cne $admission.reason -or $closures[0].correctionClosure.reason -cne $admission.reason) { throw $invalid }
    }
    return $admission.state
}
function Get-WishCorrectionRevision($Item) {
    return [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($Item.Status+"`n"+[IO.File]::ReadAllText($Item.File)))).ToLowerInvariant()
}
function Assert-WishCorrectionHistory($Item,[string]$Target) {
    $null=Assert-WishHistorySequence $Item
    if ($Item.History[-1].to -cne $Target -or $Item.History[-1].session -cne $Item.Session -or $Item.StateReason -cne $Item.History[-1].reason) { throw 'CorrectionHistoryInvalid' }
}
function Get-WishHistoryContinuity($Item) {
    $revision=if ($Item.File -is [string] -and [IO.File]::Exists($Item.File)) { Get-WishCorrectionRevision $Item } else { $null }
    try {
        $missing=Assert-WishHistorySequence $Item -AllowMissingPrefix
        if ($Item.History[-1].to -cne $Item.Status -or $Item.History[-1].session -cne $Item.Session -or $Item.History[-1].reason -cne $Item.StateReason) { throw 'HistoryTailChanged' }
        $state=if (!$missing) {'Complete'} elseif ($null -ne $Item.HistoryCheckpoint) {'AcknowledgedIncomplete'} else {'MissingPrefix'}
        return [pscustomobject]@{state=$state;prefixComplete=(!$missing);revision=$revision;checkpoint=$Item.HistoryCheckpoint;nextAction=$(if($state -ceq 'MissingPrefix'){'Требуется новое адресное решение для checkpoint-history; не переписывать события и не продолжать в обход guard.'}else{'Прежние operation/delivery/ownership/CAS guards сохраняются; checkpoint не является допуском исполнения.'})}
    } catch { return [pscustomobject]@{state='Invalid';prefixComplete=$false;revision=$revision;checkpoint=$Item.HistoryCheckpoint;nextAction='Сохранить original history и восстановить проверяемость через владельца; не обходить guard.'} }
}
function Get-WishCorrectionDeliveryPhase($Item) {
    $d=$Item.CorrectionDelivery;$a=$Item.CorrectionAdmission;$i=$Item.CorrectionIntent
    if ($d -isnot [pscustomobject] -or $a.contract -cne 'wish-obsolete-correction-lifecycle-v1' -or $a.state -cnotin @('Prepared','Closed') -or $a.admitted -isnot [bool] -or $a.actualSlot -isnot [string] -or !$a.actualSlot -or $a.initialProposedSlot -isnot [string] -or $a.sourceRevision -cnotmatch '\A[a-f0-9]{64}\z' -or $d.contract -cne 'wish-obsolete-correction-delivery-v1' -or $d.correctionId -cne $i.correctionId -or $d.state -cnotin @('Prepared','Sending','Unknown','Sent','HandedOff','NotSent','ClosedLocalNotStarted')) { throw 'CorrectionDeliveryInvalid' }
    foreach ($field in 'requestId','publicationEventId') {
        $id=[guid]::Empty
        if ($d.$field -isnot [string] -or ![guid]::TryParseExact($d.$field,'D',[ref]$id) -or $id -eq [guid]::Empty -or $id.ToString('D') -cne $d.$field) { throw 'CorrectionDeliveryInvalid' }
    }
    foreach ($field in 'directory','text','expectedIdleId','expectedAssistantId','payloadFingerprint','preparedAt') {
        if ($d.$field -isnot [string] -or [string]::IsNullOrWhiteSpace($d.$field)) { throw 'CorrectionDeliveryInvalid' }
    }
    if ($d.text.Length -gt 8000 -or $d.directory.Length -gt 4096 -or $d.nativeMessageId -cne ('msg_tg_cont_'+([guid]$d.requestId).ToString('N')) -or $d.expectedIdleId -cnotmatch '\Amsg_[^\p{Cc}]{1,196}\z' -or $d.expectedAssistantId -cnotmatch '\Amsg_[^\p{Cc}]{1,196}\z' -or $d.expectedIdleId -ceq $d.expectedAssistantId) { throw 'CorrectionDeliveryInvalid' }
    [string[]]$tuple=@('external-chat-conditional-continuation-v1','development-chat',$i.projectId,$i.externalLinkId,$i.originalSession,$d.directory,$d.requestId,$d.nativeMessageId,$d.expectedIdleId,$d.expectedAssistantId,$d.text)
    $hash=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes([System.Text.Json.JsonSerializer]::Serialize[string[]]($tuple,[System.Text.Json.JsonSerializerOptions]::new()))))
    if ($hash -cne $d.payloadFingerprint) { throw 'CorrectionDeliveryInvalid' }
    $at=[DateTimeOffset]::MinValue
    if (![DateTimeOffset]::TryParse($d.preparedAt,[ref]$at) -or $at -gt [DateTimeOffset]::UtcNow -or $at -lt [DateTimeOffset]::UnixEpoch) { throw 'CorrectionDeliveryInvalid' }
    if ($d.state -cin @('Sending','Unknown','Sent','HandedOff','NotSent')) {
        $sending=[DateTimeOffset]::MinValue
        if ($d.sendingAt -isnot [string] -or ![DateTimeOffset]::TryParse($d.sendingAt,[ref]$sending) -or $sending -lt $at -or $sending -gt [DateTimeOffset]::UtcNow) { throw 'CorrectionSendingInvalid' }
    }
    if ($d.state -cin @('Sent','HandedOff','NotSent')) {
        $receiptAt=[DateTimeOffset]::MinValue
        if ($d.receipt.contract -cne 'external-chat-conditional-continuation-v1' -or $d.receipt.mayExecute -isnot [bool] -or $d.receipt.requestId -cne $d.requestId -or $d.receipt.payloadFingerprint -cne $d.payloadFingerprint -or $d.receipt.observedAt -isnot [string] -or ![DateTimeOffset]::TryParse($d.receipt.observedAt,[ref]$receiptAt) -or $receiptAt -lt $at -or $receiptAt -gt [DateTimeOffset]::UtcNow) { throw 'CorrectionReceiptInvalid' }
        if ($d.state -ceq 'NotSent') {
            if ($d.receipt.state -cne 'NotSent' -or $d.receipt.mayExecute -or $d.receipt.proofSource -cne 'Journal' -or $d.receipt.code -cnotin @('BoundaryAlreadyReserved','ReadQueueFull','NativeIdentityUnknown','NativeProjectUnknown','NativeProjectChanged','NativeDirectoryChanged','ExpectedBoundaryNotClear','ObservationExpired','NativeIdentityChanged','ContinuationNotSupported','PreSubmitUnconfirmed')) { throw 'CorrectionReceiptInvalid' }
        } elseif ($d.receipt.state -cne 'Sent' -or !$d.receipt.mayExecute -or $d.receipt.code -cne 'ExactOriginalAccepted' -or $d.receipt.proofSource -cnotin @('PromptAck','MessageGet','InboxGet')) { throw 'CorrectionReceiptInvalid' }
    }
    if ($d.state -ceq 'ClosedLocalNotStarted' -and ($d.localClosure -cne 'BoundaryChangedBeforePossibleSubmit' -or $d.sendingAt)) { throw 'CorrectionLocalClosureInvalid' }
    $publication=@($Item.History|Where-Object {$_.correctionPublication.correctionId -ceq $i.correctionId})
    if ($publication.Count -ne 1 -or $publication[0].from -cne 'blocked' -or $publication[0].to -cne 'active' -or $publication[0].session -cne $i.originalSession -or $publication[0].correctionPublication.eventId -cne $d.publicationEventId -or $publication[0].correctionPublication.requestId -cne $d.requestId -or $publication[0].correctionPublication.archiveOriginalBlock.id -cne $i.expectedBlock) { throw 'CorrectionPublicationInvalid' }
    $tail=$Item.History[-1].to
    Assert-WishCorrectionHistory $Item $tail
    if ($d.state -cin @('NotSent','ClosedLocalNotStarted')) {
        if ($d.state -ceq 'NotSent' -and ($d.receipt.state -cne 'NotSent' -or $d.receipt.requestId -cne $d.requestId -or $d.receipt.payloadFingerprint -cne $d.payloadFingerprint)) { throw 'CorrectionReceiptInvalid' }
        if (($Item.Status -ceq 'active' -and $tail -cin @('active','blocked')) -or ($Item.Status -ceq 'blocked' -and $tail -ceq 'active' -and $d.state -ceq 'ClosedLocalNotStarted')) { return 'RollbackInterrupted' }
        if ($Item.Status -cne 'blocked' -or $tail -cne 'blocked' -or $null -ne $Item.Block) { throw 'CorrectionRollbackInvalid' }
        $rollback=@($Item.History|Where-Object {$_.correctionRollback.correctionId -ceq $i.correctionId})
        if ($rollback.Count -ne 1 -or $rollback[0].from -cne 'active' -or $rollback[0].to -cne 'blocked' -or $rollback[0].correctionRollback.requestId -cne $d.requestId) { throw 'CorrectionRollbackInvalid' }
        return $(if ($d.state -ceq 'NotSent') {'ClosedNotSent'} else {'ClosedLocalNotStarted'})
    }
    if ($d.state -ceq 'Prepared' -and $Item.Status -ceq 'blocked' -and $tail -ceq 'active') { return 'PublicationInterrupted' }
    if ($d.state -ceq 'HandedOff') {
        $handoff=@($Item.History|Where-Object {$_.correctionHandoff.correctionId -ceq $i.correctionId})
        if ($handoff.Count -ne 1 -or $handoff[0].correctionHandoff.requestId -cne $d.requestId -or $handoff[0].session -cne $i.originalSession -or $handoff[0].correctionHandoff.at -cne $d.handoff.at -or [DateTimeOffset]::Parse($handoff[0].at) -lt $receiptAt -or $handoff[0].correctionHandoff.operation -cnotin @('lock-state','wait','block','finish','defer','cancel')) { throw 'CorrectionHandoffInvalid' }
        return 'HandedOff'
    }
    if ($Item.Status -cne 'active' -or $tail -cne 'active' -or $null -ne $Item.Block -or $Item.Agent -cne $a.actualSlot) { throw 'CorrectionPublicationInvalid' }
    if ($d.state -ceq 'Sent' -and ($d.receipt.state -cne 'Sent' -or $d.receipt.requestId -cne $d.requestId -or $d.receipt.payloadFingerprint -cne $d.payloadFingerprint)) { throw 'CorrectionReceiptInvalid' }
    return $d.state
}
function Test-WishCorrectionOriginalTerminalEvidence($Item,[string]$Path,[string]$Owner) {
    if (!$Item.CorrectionDelivery -or $Owner -cne $Item.Session) { return $false }
    try {
        $known=@($Item.LockOperations|Where-Object {$_.requestId -cmatch '\A[a-f0-9]{32}\z' -and [IO.Path]::GetFullPath($Path) -ceq [IO.Path]::GetFullPath((Join-Path "$($_.lockPath).operations" "$($_.requestId).json"))})
        if ($known.Count -ne 1) { return $false }
        $operation=Read-WorkspaceOperation $Path
        if ($operation.phase -cnotin @('Completed','Failed') -or $operation.sessionId -cne $Owner) { return $false }
        foreach ($field in 'contract','requestId','sessionId','processId','processStartedAt','hostName','lockPath','command') { if ($known[0].$field -cne $operation.$field) { return $false } }
        return $true # All original lock-state identity/lease/path/result guards still execute.
    } catch { return $false }
}
function Assert-WishCorrectionAction($Item,[string]$Action,[switch]$OriginalTerminalEvidence) {
    try { $phase=Get-WishCorrectionPhase $Item }
    catch {
        # A bad correction must not hide the original operation's inspection/reconciliation owner API.
        # Those paths retain their own ownership/evidence checks and never admit a correction.
        if ($Action -cin @('check-block','inspect-operation','reconcile-operation','resolve-interrupted','recover-terminal-callback')) { return }
        throw
    }
    if ($phase -ceq 'Requested') {
        $questionReturn=$Action -ceq 'resume' -and $Item.Status -ceq 'waiting' -and $Item.WaitReturnState -ceq 'blocked'
        if (!$questionReturn -and $Action -cnotin @('prepare-correction','request-obsolete-correction','check-block','inspect-operation','reconcile-operation','resolve-interrupted','recover-terminal-callback','wait','cancel','defer')) { throw 'Correction Requested: задача остаётся blocked. Используйте адресный prepare-correction Q2 либо явно cancel/defer с причиной.' }
    } elseif ($phase -cin @('PublicationInterrupted','Prepared','Sending','Unknown','RollbackInterrupted','ClosedNotSent','ClosedLocalNotStarted')) {
        if ($Action -ceq 'lock-state' -and $OriginalTerminalEvidence) { return }
        if ($Action -cnotin @('prepare-correction','correction-delivery','request-obsolete-correction','check-block','inspect-operation','reconcile-operation','resolve-interrupted','recover-terminal-callback')) { throw 'Correction lifecycle pending/closed: сверьте original request через prepare-correction/correction-delivery; обычный mutator и повтор отправки запрещены.' }
    } elseif ($phase -ceq 'Sent' -and $Action -cin @('claim','bind','resume','prepare-resume','delivery','observe-block')) {
        throw 'SentAwaitingOwnerProgress: acceptance не разрешает legacy delivery/nudge; нужен настоящий owner transition.'
    }
}
function Get-WishCorrectionProjection($Item) {
    try { $state=Get-WishCorrectionPhase $Item }
    catch { return [ordered]@{state='Invalid';admitted=$false;checkedAt=$null;correctionId=$null;message=$_.Exception.Message;nextAction='Восстановить проверяемый original intent/history через владельца; не продолжать и не повторять отправку.'} }
    if ($state -ceq 'None') { return $null }
    if ($Item.CorrectionDelivery) {
        return [ordered]@{state=$state;admitted=($Item.Status -ceq 'active');checkedAt=$Item.CorrectionAdmission.checkedAt;correctionId=$Item.CorrectionIntent.correctionId;requestId=$Item.CorrectionDelivery.requestId;revision=(Get-WishCorrectionRevision $Item);filenameStatus=$Item.Status;message=$(if($state -ceq 'Sent'){'SentAwaitingOwnerProgress — принято, не доказано выполнение.'}else{$state});nextAction=$(switch($state){PublicationInterrupted {'prepare-correction с original ExpectedCorrection и свежим CAS; не отправлять.'} RollbackInterrupted {'correction-delivery: завершить original rollback под прежними guards.'} Prepared {'correction-delivery с original ExpectedCorrection и свежим CAS.'} {$_ -in @('ClosedNotSent','ClosedLocalNotStarted')} {'Новая попытка только по новому адресному решению и ExpectedCorrection прежнего intent; нет автоматического retry.'} default {'correction-delivery только original receipt GET; не повторять POST.'}})}
    }
    return [ordered]@{state=$state;admitted=$false;checkedAt=$null;revision=(Get-WishCorrectionRevision $Item);correctionId=$Item.CorrectionIntent.correctionId;expectedBlock=$Item.CorrectionIntent.expectedBlock;obsoleteDependency=$Item.CorrectionIntent.obsoleteDependency;message=$(if($state -ceq 'Requested'){'Решение зарегистрировано; машинного допуска нет.'}else{'Регистрация закрыта без допуска и доставки.'});nextAction=$(if($state -ceq 'Requested'){'Адресный prepare-correction Q2 после проверки доступности; для отсрочки или отмены owner defer/cancel с причиной.'}else{'Использовать обычные owner guards; исторический intent не даёт разрешения на выполнение.'})}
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
    $processor=[ordered]@{state='Stopped';pid=$null;updatedAt=$null;issues=@();error=$null;paused=[IO.File]::Exists((Join-Path $directory 'pool.paused'));correctionPhase=$null;correctionCursor=$null;correctionSchedulingSource=$null}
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
            if ($heartbeat.correctionSchedulingSource -ceq 'wish-correction-dispatcher-source-v1') {
                $processor.correctionSchedulingSource=$heartbeat.correctionSchedulingSource
                $processor.correctionCursor=$heartbeat.correctionCursor
                $processor.correctionPhase=$heartbeat.correctionPhase
            }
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
            $callback=@($subject.OperationCallbackRecoveries | Where-Object { $_.coveredRequestIds -ccontains $operation.requestId } | Select-Object -Last 1)[0]
            [ordered]@{requestId=$operation.requestId;command=$operation.command;parentRequestId=$operation.parentRequestId;phase=$operation.phase;
                observation=(Get-WorkspaceOperationObservation (Join-Path "$($operation.lockPath).operations" "$($operation.requestId).json"));
                lastReconciliation=$(if ($saved) { $saved | Select-Object requestId,revision,checkedAt,executionState,outcome,transitionEligible,message,nextAction });
                lastResolution=$resolution;lastCallbackRecovery=$callback;warning=$(if ($callback) {$callback.warning} elseif ($resolution) {$resolution.warning});
                nextAction='Выполнить inspect-operation по исходному requestId: Quiescent → reconcile-operation; только LegacyScopeIncomplete → явное resolve-interrupted; только TerminalCallbackIncomplete → адресное recover-terminal-callback с ExpectedRevision, Reason и AcceptUnknownScope. Историческое решение не является свежим допуском; команду не повторять.'}
        })
        [ordered]@{id=$_.Id;title=$_.Title;status=$_.Status;agent=$_.Agent;session=$_.Session;branch=$_.Branch;worktree=$_.Worktree;commit=$_.Commit;block=$block;resumeDelivery=$_.ResumeDelivery;stateReason=$_.StateReason;operationsRequiringInspection=$attention;historyContinuity=(Get-WishHistoryContinuity $_);correctionIntent=$_.CorrectionIntent;correctionAdmission=$_.CorrectionAdmission;correctionDelivery=$_.CorrectionDelivery;correctionAttempts=$_.CorrectionAttempts;correction=(Get-WishCorrectionProjection $_)}
    })
    return [ordered]@{contract='wish-queue-status-v1';capabilities=@{idleContinuation='wish-idle-continuation-v1';historyCheckpoint='wish-history-checkpoint-v1';obsoleteCorrectionLifecycleSource='wish-obsolete-correction-lifecycle-v1';obsoleteCorrectionRegistration='wish-obsolete-correction-registration-v1';dependencyObservation='wish-dependencies-v1';executorAdmission='interchangeable-slots-v1';lockLifecycle='workspace-operation-v1';operationReconciliation='workspace-reconciliation-v1';operationResolution='workspace-interruption-resolution-v1';terminalCallbackRecovery='workspace-terminal-callback-recovery-v1'};observedAt=[DateTimeOffset]::UtcNow;processor=$processor;
        supervision=$task;supervisionError=$taskError;total=$filtered.Count;nextOffset=$(if ($Offset+$rows.Count -lt $filtered.Count) {$Offset+$rows.Count} else {$null});
        counts=@{new=@($Items|Where-Object Status -eq new).Count;active=@($Items|Where-Object Status -eq active).Count;waiting=@($Items|Where-Object Status -eq waiting).Count;blocked=@($Items|Where-Object Status -eq blocked).Count;deferred=@($Items|Where-Object Status -eq deferred).Count;cancelled=@($Items|Where-Object Status -eq cancelled).Count};
        slots=@(foreach($number in 1..3) { $owner=@($Items|Where-Object {$_.Status -eq 'active' -and $_.Agent -ceq "pool-$number"});@{agent="pool-$number";taskIds=@($owner|ForEach-Object Id)} });tasks=$rows}
}
