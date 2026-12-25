#requires -Version 7.5
param(
    [ValidateSet('list','status','add','claim','bind','wait','resume','finish','review','block','check-block','observe-block','defer','cancel','prepare-resume','delivery','lock-state','inspect-operation','reconcile-operation','resolve-interrupted','recover-terminal-callback','checkpoint-history','request-obsolete-correction','prepare-correction','correction-delivery','continue-idle','continuation-status')][string]$Action='list',
    [string]$Reservation,
    [int]$Id, [string]$Title, [string]$Description, [string]$Status,
    [string]$Agent, [string]$Session=$env:OPENCODE_SESSION_ID,
    [string]$Reason, [int[]]$DependsOn=@(), [string]$ExpectedBlock,
    [switch]$EnrollDeferredForAutoResume, [int]$ExpectedHistoryCount=-1,
    [string]$IdleMessage, [ValidateSet('Sending','Sent','Unknown','NotSent')][string]$DeliveryState,
    [string]$OperationPath,
    [string]$RequestId, [string]$ExpectedRevision, [switch]$AcceptUnknownScope,
    [int]$ExpectedObsoleteDependency, [guid]$CorrectionId, [guid]$ProjectId, [guid]$ExternalLinkId, [string]$ApprovalReference,
    [guid]$ExpectedCorrection, [switch]$AcceptIncompleteHistory,
    [switch]$Json, [ValidateRange(1,100)][int]$Limit=20, [ValidateRange(0,100000)][int]$Offset=0
)
$ErrorActionPreference='Stop'
if (($EnrollDeferredForAutoResume -and $Action -ne 'block') -or ($PSBoundParameters.ContainsKey('ExpectedHistoryCount') -and !$EnrollDeferredForAutoResume -and $Action -notin @('checkpoint-history','request-obsolete-correction','prepare-correction','correction-delivery','continue-idle'))) { throw 'ExpectedHistoryCount допустим для owner history/correction/idle CAS или вместе с EnrollDeferredForAutoResume для block из deferred.' }
if ($Action -cin @('continue-idle','continuation-status')) {
    $allowed=@('Action','Id','Session','Json')+$(if($Action -ceq 'continue-idle'){@('ExpectedHistoryCount','ExpectedRevision')}else{@('RequestId')})
    if (@($PSBoundParameters.Keys|Where-Object {$_ -cnotin $allowed}).Count) { throw 'Idle continuation не принимает caller URL, Ready, text, binding, state или разрешение.' }
}
if ($PSBoundParameters.ContainsKey('AcceptIncompleteHistory') -and $Action -cne 'checkpoint-history') { throw 'AcceptIncompleteHistory допустим только для checkpoint-history.' }
if ($Action -ceq 'checkpoint-history' -and @('Title','Description','Status','Agent','Reservation','DependsOn','EnrollDeferredForAutoResume','IdleMessage','DeliveryState','OperationPath','AcceptUnknownScope','ExpectedObsoleteDependency','CorrectionId','ProjectId','ExternalLinkId','ExpectedCorrection'|Where-Object {$PSBoundParameters.ContainsKey($_)}).Count) { throw 'Checkpoint не принимает новое состояние/identity/delivery или correction intent.' }
if ($PSBoundParameters.ContainsKey('ExpectedCorrection') -and $Action -notin @('request-obsolete-correction','prepare-correction','correction-delivery')) { throw 'ExpectedCorrection допустим только для correction owner operations.' }
if ($Action -in @('prepare-correction','correction-delivery') -and @('DeliveryState','IdleMessage','Reason','ExpectedBlock','DependsOn','Agent','Reservation','EnrollDeferredForAutoResume','OperationPath','RequestId','AcceptUnknownScope'|Where-Object {$PSBoundParameters.ContainsKey($_)}).Count) { throw 'Correction lifecycle не принимает клиентские Ready/facts/delivery state, origin или legacy параметры.' }
if (($Action -ne 'request-obsolete-correction' -and @('ExpectedObsoleteDependency','CorrectionId','ProjectId','ExternalLinkId' | Where-Object { $PSBoundParameters.ContainsKey($_) }).Count) -or ($PSBoundParameters.ContainsKey('ApprovalReference') -and $Action -notin @('checkpoint-history','request-obsolete-correction'))) { throw 'Параметры correction intent допустимы только для request-obsolete-correction; ApprovalReference также для checkpoint-history.' }
. "$PSScriptRoot/workspace-lock.ps1"
. "$PSScriptRoot/wish-lock-lifecycle.ps1"
. "$PSScriptRoot/wish-pool-status.ps1"
function GitAt($dir) {
    $result = & git -C $dir @args
    if ($LASTEXITCODE) { throw "Git failed: $args" }
    $result
}
$root = [IO.Path]::GetFullPath((Split-Path (GitAt $PSScriptRoot rev-parse --path-format=absolute --git-common-dir)))
$queue = Join-Path $root '.agent-work/wishes'
[void][IO.Directory]::CreateDirectory($queue)
if ($Json -and $Action -notin @('list','status','check-block','lock-state','inspect-operation','reconcile-operation','resolve-interrupted','recover-terminal-callback','checkpoint-history','request-obsolete-correction','prepare-correction','correction-delivery','continue-idle','continuation-status')) { throw 'JSON supports owner reads and typed operation responses.' }
if ($Json) { [Console]::OutputEncoding=[Text.UTF8Encoding]::new($false) } # Stable CLI transport, independent of the inherited Windows console code page.
if ($Action -eq 'status') {
    # Release the existing registry lock before process/Task Scheduler reads.
    $snapshot=@(& $PSCommandPath list)
    $view=Get-WishPoolStatus -Root $root -Items $snapshot -Limit $Limit -Offset $Offset -Status $Status -Id $Id
    if ($Json) { ConvertTo-Json -InputObject $view -Depth 32 -Compress -WarningAction Stop } else { $view }
    return
}
function SaveWish($item, $state, [switch]$RecordEvent, [string]$PreviousAgent, $DeferredEnrollment, $CorrectionRegistration, $CorrectionClosure, [switch]$PreserveCorrectionHistory, [switch]$CorrectionOwnerProgress, $HistoryCheckpoint) {
    $handoff=$null
    if (!$PreserveCorrectionHistory -and $item.CorrectionDelivery.state -ceq 'Sent' -and ($item.Status -cne $state -or $CorrectionOwnerProgress)) {
        $handoff=[pscustomobject]@{correctionId=$item.CorrectionIntent.correctionId;requestId=$item.CorrectionDelivery.requestId;at=[DateTimeOffset]::UtcNow.ToString('o');operation=$Action}
        $item.CorrectionDelivery.state='HandedOff'
        $item.CorrectionDelivery | Add-Member -Force NoteProperty handoff $handoff
        $RecordEvent=$true
    }
    if (!$PreserveCorrectionHistory -and ($item.Status -cne $state -or $RecordEvent)) {
        $eventReason=if ($Reason) { $Reason } elseif ($state -eq 'blocked') { $item.Block.reason } else { '' }
        $event=[pscustomobject]@{at=[DateTimeOffset]::UtcNow.ToString('o');from=$item.Status;to=$state;session=$item.Session;reason=$eventReason;blockId=$item.Block.id;blockKind=$item.Block.kind;dependsOn=@($item.Block.dependsOn)}
        if ($DeferredEnrollment) { $event | Add-Member NoteProperty deferredEnrollment $DeferredEnrollment }
        if ($CorrectionRegistration) { $event | Add-Member NoteProperty correctionRegistration $CorrectionRegistration }
        if ($CorrectionClosure) { $event | Add-Member NoteProperty correctionClosure $CorrectionClosure }
        if ($HistoryCheckpoint) { $event | Add-Member NoteProperty historyCheckpoint $HistoryCheckpoint }
        if ($handoff) { $event | Add-Member NoteProperty correctionHandoff $handoff }
        if ($PreviousAgent -and $PreviousAgent -cne $item.Agent) {
            $event | Add-Member NoteProperty slotTransfer ([pscustomobject]@{from=$PreviousAgent;to=$item.Agent;reason='Свободный слот существующего dispatcher';operation=$Action})
        }
        $previous=if ($item.History) { @($item.History) } else { @() }
        $item | Add-Member -Force NoteProperty History (@($previous)+$event)
        $item | Add-Member -Force NoteProperty StateReason $eventReason
    }
    $slug = ($item.Title -replace '[^\p{L}\p{Nd}]+','-').Trim('-')
    $name = '{0:D6}-{1}-{2}.json' -f $item.Id,$state,$slug.Substring(0,[Math]::Min(48,$slug.Length))
    $target = Join-Path $queue $name
    $temp = Join-Path $queue ([guid]::NewGuid().ToString()+'.tmp')
    # The filename alone owns state. Publish metadata before the atomic transition.
    [IO.File]::WriteAllText($temp,($item | Select-Object * -ExcludeProperty Status,File | ConvertTo-Json -Depth 32 -WarningAction Stop))
    if ($item.File) {
        [IO.File]::Move($temp,$item.File,$true)
        if ($target -cne $item.File) { [IO.File]::Move($item.File,$target) }
    } else { [IO.File]::Move($temp,$target) }
    $item.File=$target
    $item.Status=$state
    $item
}
function ReadWishItems {
    $rows=@(foreach ($f in Get-ChildItem -LiteralPath $queue -Filter '*.json' -File | Sort-Object Name -Descending) {
        if ($f.Name -cnotmatch '^(\d{6})-(new|active|waiting|blocked|deferred|cancelled|review|done)-') { throw "Invalid name: $f" }
        $row=[IO.File]::ReadAllText($f.FullName)|ConvertFrom-Json -DateKind String
        if ($row.Id -ne [int]$Matches[1]) { throw "Invalid ID: $f" }
        $row | Add-Member Status $Matches[2] -PassThru | Add-Member File $f.FullName -PassThru
    })
    if ($rows|Group-Object Id|Where-Object Count -gt 1) { throw 'Duplicate wish ID' }
    return $rows
}
function RequireMain {
    if ((GitAt $root branch --show-current) -cne 'main' -or (GitAt $root status --porcelain)) {
        throw 'Нужна чистая основная копия на main. Сохраните изменения перед продолжением.'
    }
}
$timer=[Diagnostics.Stopwatch]::StartNew()
do {
    $guard=Open-WorkspaceLockFile (Join-Path $queue 'registry.lock') None
    if (!$guard) {
        if ($timer.Elapsed.TotalSeconds -gt 30) { throw 'Реестр занят, повторите команду' }
        Start-Sleep -Milliseconds 80
    }
} until ($guard)
try {
    $items=@(ReadWishItems)
    function TestWishDependencies($subject, [int[]]$dependencies) {
        # Admission/durable observations retain their original shape. New IDs are read-only.
        Get-WishDependencyObservation -Root $root -Items $items -Subject $subject -Dependencies $dependencies |
            Select-Object state,checkedAt,message,nextAction
    }
    if ($Action -eq 'list') {
        $rows=@($items | Where-Object { (!$Status -or $_.Status -eq $Status) -and (!$Agent -or $_.Agent -eq $Agent) -and (!$Id -or $_.Id -eq $Id) } |
            Select-Object Id,Status,Agent,Title,Session,Description,Branch,Worktree,Commit,Block,ResumeDelivery,LockOperations,OperationReconciliations,OperationResolutions,OperationCallbackRecoveries,StateReason,History,HistoryCheckpoint,@{n='HistoryContinuity';e={Get-WishHistoryContinuity $_}},WaitReturnState,CorrectionIntent,CorrectionAdmission,CorrectionDelivery,CorrectionAttempts,@{n='Correction';e={Get-WishCorrectionProjection $_}},IdleContinuations,File)
        if ($Json) { ConvertTo-Json -InputObject $rows -Depth 32 -Compress -WarningAction Stop } else { $rows }
        return
    }
    if ($Action -eq 'add') {
        if ($Title -notmatch '[\p{L}\p{Nd}]') { throw 'Укажите -Title' }
        $duplicate=$items | Where-Object { $_.Title -eq $Title -and $_.Description -eq $Description -and $_.Status -in 'new','active','waiting','blocked','deferred' } | Select-Object -First 1
        if ($duplicate) { return $duplicate }
        $next=1+[int]$items[0].Id
        if ($next -gt 999999) { throw 'ID limit' }
        SaveWish ([pscustomobject]@{Id=$next;Title=$Title;Description=$Description;Agent='';Session='';Branch='';Worktree='';Commit='';File='';Status=''}) new
        return
    }
    $task=$items | Where-Object Id -eq $Id
    if (!$task) { throw 'Укажите существующий -Id' }
    Assert-WishIdleAction $task $Action
    # Before lock-state/observe-block/delivery/question-return and every other early mutator.
    $originalTerminalEvidence=$Action -ceq 'lock-state' -and (Test-WishCorrectionOriginalTerminalEvidence $task $OperationPath $Session)
    Assert-WishCorrectionAction $task $Action -OriginalTerminalEvidence:$originalTerminalEvidence
    if ($Action -eq 'check-block') {
        if (!$task.Block -or $task.Status -notin @('blocked','deferred')) { throw 'У задачи нет действующей блокировки.' }
        $check=if ($task.Block.kind -eq 'wish-dependency') { TestWishDependencies $task @($task.Block.dependsOn) } else { Get-WorkspaceOperationObservation $task.Block.operationPath }
        if ($Json) { ConvertTo-Json -InputObject $check -Depth 6 -Compress } else { $check }
        return
    }
    if (!$Session) { throw 'Укажите -Session' }
    $key='wish-{0:D6}' -f $Id
    $tree=Join-Path (Split-Path $root) "$(Split-Path $root -Leaf)-$key"
    $branch="wishes/$key"
    $active=@($items | Where-Object Status -eq active)
    function GetWishAdmissionSlot {
        # registry.lock is held: selection and the following SaveWish are one
        # owner transaction. Agent is a slot, never the native session owner.
        if ($active.Count -ge 3 -or $active.Session -ccontains $Session) { return }
        if ($active.Agent -notcontains $task.Agent) { return $task.Agent }
        if ($task.Agent -cmatch '^pool-[123]$') {
            return @('pool-1','pool-2','pool-3' | Where-Object { $active.Agent -notcontains $_ } | Select-Object -First 1)[0]
        }
        # Historical non-pool assignments are not implicitly transferred.
    }
    function AssertWishTransition {
        # Called under registry.lock, including the early question-return path.
        # A historical task status cannot waive possible execution or delivery.
        Assert-WishCorrectionAction $task $Action
        Assert-WishIdleAction $task $Action
        if ($task.ResumeDelivery.state -in @('Prepared','Sending','Unknown')) { throw 'Сначала сверьте исходную доставку: выполнение ещё возможно, слот нельзя освободить вслепую.' }
        if (($task.OperationResolutions -or $task.OperationCallbackRecoveries) -and ($task.Worktree -ne $tree -or $task.Branch -cne $branch -or (GitAt $tree branch --show-current) -cne $branch)) { throw 'Не совпадает исходный worktree или ветка решения владельца.' }
        foreach ($operation in @($task.LockOperations | Where-Object { $_.phase -in @('Executing','Delegating') })) {
            if (!(Test-WorkspaceReconciledTransition $task $operation $root)) { throw "Исходная команда выполняется либо её исход неизвестен. Выполните inspect-operation -Id $Id -Session $Session -RequestId $($operation.requestId). Для Quiescent — reconcile-operation; только для LegacyScopeIncomplete — resolve-interrupted; только для TerminalCallbackIncomplete — recover-terminal-callback. Решения требуют адресного согласия, ExpectedRevision, Reason и AcceptUnknownScope. Переход не останавливает процесс и не повторяет команду." }
        }
    }
    if ($Action -cin @('continue-idle','continuation-status')) {
        . (Join-Path $PSScriptRoot 'wish-idle-continuation.ps1')
        . (Join-Path $PSScriptRoot 'wish-correction-remote.ps1')
        . (Join-Path $PSScriptRoot 'wish-correction-lifecycle.ps1')
        $response=Invoke-WishIdleContinuation
        if ($Json) { ConvertTo-Json -InputObject $response -Depth 32 -Compress -WarningAction Stop } else { $response }
        return
    }
    if ($Action -ceq 'checkpoint-history') {
        foreach ($required in 'Id','Session','RequestId','ExpectedBlock','ExpectedHistoryCount','ExpectedRevision','AcceptIncompleteHistory','ApprovalReference','Reason') {
            if (!$PSBoundParameters.ContainsKey($required)) { throw "Укажите обязательный -$required для адресной отметки неполной истории." }
        }
        if (!$AcceptIncompleteHistory -or $RequestId -cnotmatch '\A[a-f0-9]{32}\z' -or $ExpectedBlock -cnotmatch '\A[a-f0-9]{32}\z' -or $ExpectedRevision -cnotmatch '\A[a-f0-9]{64}\z' -or $ExpectedHistoryCount -lt 1 -or $ExpectedHistoryCount -gt 4096 -or [string]::IsNullOrWhiteSpace($ApprovalReference) -or $ApprovalReference.Length -gt 512 -or [string]::IsNullOrWhiteSpace($Reason) -or $Reason.Length -gt 2000) { throw 'Нужны original request/Block/revision/count, явный AcceptIncompleteHistory и адресные audit/Reason.' }
        if ($task.Session -cne $Session -or $task.Worktree -ne $tree -or $task.Branch -cne $branch -or (GitAt $tree branch --show-current) -cne $branch -or @($items|Where-Object {$_.Id -ne $Id -and $_.Session -ceq $Session}).Count) { throw 'HistoryCheckpointOriginalIdentityChanged' }
        AssertWishTransition
        if ($null -ne $task.HistoryCheckpoint) {
            $null=Assert-WishHistorySequence $task
            $c=$task.HistoryCheckpoint
            if ($c.requestId -cne $RequestId -or $c.expectedBlock -cne $ExpectedBlock -or $c.baseHistoryCount -ne $ExpectedHistoryCount -or $c.originalRevision -cne $ExpectedRevision -or $c.approvalReference -cne $ApprovalReference -or $c.reason -cne $Reason) { throw 'HistoryCheckpointAlreadyExists; inspect original checkpoint, no replacement.' }
        } else {
            if ($task.Status -cne 'blocked' -or $task.WaitReturnState -or (Get-WishCorrectionPhase $task) -cne 'None' -or $task.Block.kind -cne 'wish-dependency' -or $task.Block.id -cne $ExpectedBlock -or $task.History.Count -ne $ExpectedHistoryCount -or (Get-WishCorrectionRevision $task) -cne $ExpectedRevision -or $task.Block.dependsOn -isnot [array] -or $task.Block.dependsOn.Count -ne 1 -or ($task.Block.dependsOn[0] -isnot [int] -and $task.Block.dependsOn[0] -isnot [long])) { throw 'HistoryCheckpointCASChangedOrUnavailable' }
            Assert-WishStateHistory $task blocked $Session -AllowMissingPrefix
            if (!(Assert-WishHistorySequence $task -AllowMissingPrefix)) { throw 'HistoryAlreadyComplete; checkpoint is not a generic history override.' }
            if ($null -ne $task.ResumeDelivery -and ($task.ResumeDelivery.state -cnotin @('Sent','NotSent') -or $task.ResumeDelivery.id -isnot [string] -or $task.ResumeDelivery.id -cnotmatch '\Amsg_\S+\z' -or $task.ResumeDelivery.blockId -cnotmatch '\A[a-f0-9]{32}\z')) { throw 'HistoryCheckpointOriginalDeliveryUnknown' }
            foreach ($operation in @($task.LockOperations|Where-Object {$_})) {
                $kind=Split-Path $operation.lockPath -Leaf
                $allowed=@(foreach($base in @($root,$task.Worktree)){[IO.Path]::GetFullPath((Join-Path $base "artifacts/$kind"))})
                if ($operation.requestId -cnotmatch '\A[a-f0-9]{32}\z' -or $operation.sessionId -cne $Session -or $kind -cnotin @('build-test.lock','todograph-update.lock') -or [IO.Path]::GetFullPath($operation.lockPath) -notin $allowed -or $operation.phase -cnotin @('Created','Queued','Acquired','Delegating','Executing','Completed','Failed')) { throw 'HistoryCheckpointOriginalOperationInvalid' }
                $path=Join-Path "$($operation.lockPath).operations" "$($operation.requestId).json"
                if ((Get-WorkspaceLeaseState $path) -cne 'Free' -or ($operation.phase -cin @('Created','Queued','Acquired','Delegating','Executing') -and !(Test-WorkspaceReconciledTransition $task $operation $root))) { throw 'HistoryCheckpointOriginalOperationUnknown' }
            }
            if ((TestWishDependencies $task @($task.Block.dependsOn)).state -ceq 'Unknown') { throw 'HistoryCheckpointDependencyInvalid' }
            $c=[pscustomobject][ordered]@{contract='wish-history-checkpoint-v1';requestId=$RequestId;taskId=$Id;originalSession=$Session;originalWorktree=$task.Worktree;originalBranch=$task.Branch;baseHistoryCount=$ExpectedHistoryCount;expectedBlock=$ExpectedBlock;originalRevision=$ExpectedRevision;prefixFingerprint=(Get-WishHistoryPrefixFingerprint $task $ExpectedHistoryCount);prefixComplete=$false;createdAt=[DateTimeOffset]::UtcNow.ToString('o');approvalReference=$ApprovalReference;reason=$Reason}
            $task|Add-Member -Force NoteProperty HistoryCheckpoint $c
            SaveWish $task blocked -RecordEvent -HistoryCheckpoint $c|Out-Null
        }
        $response=[pscustomobject]@{contract='wish-history-checkpoint-v1';checkpoint=$c;status=$task.Status;historyContinuity=(Get-WishHistoryContinuity $task);admitted=$false}
        if ($Json) { ConvertTo-Json -InputObject $response -Depth 32 -Compress -WarningAction Stop } else { $response }
        return
    }
    if ($Action -in @('prepare-correction','correction-delivery')) {
        foreach ($required in 'Id','Session','ExpectedCorrection','ExpectedHistoryCount','ExpectedRevision') {
            if (!$PSBoundParameters.ContainsKey($required)) { throw "Укажите обязательный -$required для correction CAS." }
        }
        . (Join-Path $PSScriptRoot 'wish-correction-remote.ps1')
        . (Join-Path $PSScriptRoot 'wish-correction-lifecycle.ps1')
        $response=Invoke-WishCorrectionLifecycle
        if ($Json) { ConvertTo-Json -InputObject $response -Depth 32 -Compress -WarningAction Stop } else { $response }
        return
    }
    if ($Action -eq 'request-obsolete-correction') {
        foreach ($required in 'Id','Session','ExpectedBlock','ExpectedHistoryCount','ExpectedObsoleteDependency','CorrectionId','ProjectId','ExternalLinkId','ApprovalReference','Reason') {
            if (!$PSBoundParameters.ContainsKey($required)) { throw "Укажите обязательный -$required для адресной регистрации." }
        }
        if ($task.Session -cne $Session -or $task.Worktree -ne $tree -or $task.Branch -cne $branch -or (GitAt $tree branch --show-current) -cne $branch) { throw 'Не совпадает исходный владелец, worktree или ветка correction intent.' }
        if ($CorrectionId -eq [guid]::Empty -or $ProjectId -eq [guid]::Empty -or $ExternalLinkId -eq [guid]::Empty -or $ExpectedBlock -cnotmatch '^[a-f0-9]{32}$' -or $ExpectedHistoryCount -lt 1 -or $ExpectedObsoleteDependency -le 0 -or $ExpectedObsoleteDependency -eq $Id -or [string]::IsNullOrWhiteSpace($ApprovalReference) -or $ApprovalReference.Length -gt 512 -or [string]::IsNullOrWhiteSpace($Reason) -or $Reason.Length -gt 2000) { throw 'Нужны исходный Block/CAS, одна obsolete dependency, непустые GUID, ApprovalReference (до 512) и Reason (до 2000). Это audit, не authentication/Ready.' }
        AssertWishTransition
        if ($null -ne $task.ResumeDelivery) {
            $delivery=$task.ResumeDelivery
            if ($delivery.state -isnot [string] -or $delivery.state -cnotin @('Sent','NotSent') -or $delivery.id -isnot [string] -or $delivery.id -cnotmatch '\Amsg_\S+\z' -or $delivery.blockId -isnot [string] -or $delivery.blockId -cnotmatch '\A[a-f0-9]{32}\z') { throw 'Не подтверждена исходная доставка; сверьте original message ID без перезаписи или повторной отправки.' }
        }
        foreach ($operation in @($task.LockOperations | Where-Object { $_ })) {
            if ($operation.phase -cnotin @('Created','Queued','Acquired','Delegating','Executing','Completed','Failed') -or $operation.sessionId -cne $Session) { throw 'Не подтверждена исходная operation identity; выполните inspect-operation по original RequestId.' }
            if ($operation.phase -in @('Created','Queued','Acquired') -and !(Test-WorkspaceReconciledTransition $task $operation $root)) { throw 'Исходная ресурсная операция ещё не завершена; выполните inspect-operation/reconcile-operation по original RequestId.' }
        }
        $payload=[ordered]@{correctionId=$CorrectionId.ToString('D');taskId=$Id;expectedBlock=$ExpectedBlock;obsoleteDependency=$ExpectedObsoleteDependency;originalSession=$Session;originalWorktree=$task.Worktree;originalBranch=$task.Branch;projectId=$ProjectId.ToString('D');externalLinkId=$ExternalLinkId.ToString('D');approvalReference=$ApprovalReference;reason=$Reason;baseHistoryCount=$ExpectedHistoryCount}
        $replacement=$null
        if ($PSBoundParameters.ContainsKey('ExpectedCorrection')) {
            if ($ExpectedCorrection -eq [guid]::Empty -or $task.CorrectionIntent.correctionId -cne $ExpectedCorrection.ToString('D') -or (Get-WishCorrectionPhase $task) -cnotin @('ClosedNotSent','ClosedLocalNotStarted') -or $task.Status -cne 'blocked' -or $null -ne $task.Block -or $task.History.Count -ne $ExpectedHistoryCount -or $task.WaitReturnState -or $CorrectionId.ToString('D') -ceq $task.CorrectionIntent.correctionId) { throw 'Replacement требует proven NotSent/local-no-submit, original ExpectedCorrection и свежую blocked историю без current obsolete edge.' }
            foreach ($field in 'taskId','expectedBlock','obsoleteDependency','originalSession','originalWorktree','originalBranch','projectId','externalLinkId') {
                if ($task.CorrectionIntent.$field -cne $payload[$field]) { throw 'Replacement не меняет исходную identity или archived sole edge.' }
            }
            if (@($task.CorrectionAttempts).Count -ge 32 -or @($task.CorrectionAttempts|Where-Object {$_.intent.correctionId -ceq $CorrectionId.ToString('D')}).Count) { throw 'Correction attempt history limit/GUID conflict; сохраните original evidence.' }
            . (Join-Path $PSScriptRoot 'wish-correction-lifecycle.ps1')
            Assert-WishCorrectionOriginalGuards
            Assert-WishCorrectionHistory $task blocked
            $replacement=[pscustomobject]@{intent=$task.CorrectionIntent;admission=$task.CorrectionAdmission;delivery=$task.CorrectionDelivery}
            $replacement=$replacement|ConvertTo-Json -Depth 32 -Compress -WarningAction Stop|ConvertFrom-Json -DateKind String
            $task|Add-Member -Force NoteProperty CorrectionAttempts (@($task.CorrectionAttempts|Where-Object {$_})+$replacement)
            $task.CorrectionIntent=$null;$task.CorrectionDelivery=$null
        }
        if ($null -ne $task.CorrectionIntent) {
            foreach ($field in $payload.Keys) { if ($task.CorrectionIntent.$field -cne $payload[$field]) { throw 'Correction intent уже неизменяемо зарегистрирован: другой GUID/payload/CAS конфликтует. Перечитайте original intent; новая регистрация не создана.' } }
            # Exact replay is read-only, before the stale History check caused by our own event.
        } else {
            if (!$replacement -and ($task.Status -cne 'blocked' -or $task.Block.kind -cne 'wish-dependency' -or $task.Block.id -cne $ExpectedBlock -or $task.WaitReturnState -or $task.Block.dependsOn -isnot [array] -or $task.Block.dependsOn.Count -ne 1 -or ($task.Block.dependsOn[0] -isnot [int] -and $task.Block.dependsOn[0] -isnot [long]) -or $task.Block.dependsOn[0] -ne $ExpectedObsoleteDependency -or $task.History.Count -ne $ExpectedHistoryCount)) { throw 'Нужна актуальная blocked wish-dependency с ровно одним исходным edge и свежим ExpectedBlock/ExpectedHistoryCount, без возврата вопроса.' }
            if (!$replacement) { Assert-WishStateHistory $task 'blocked' $Session }
            $check=TestWishDependencies $task @($ExpectedObsoleteDependency)
            if ($check.state -ceq 'Unknown') { throw $check.message } # Structural fail-closed; Pending is allowed, Ready is NOT required.
            $archive=$(if ($replacement) {$replacement.intent.archiveOriginalBlock} else {$task.Block}) | ConvertTo-Json -Depth 32 -Compress -WarningAction Stop | ConvertFrom-Json -DateKind String
            $intent=[pscustomobject]$payload
            $intent | Add-Member NoteProperty contract 'wish-obsolete-correction-intent-v1'
            $intent | Add-Member NoteProperty version 1
            $intent | Add-Member NoteProperty archiveOriginalBlock $archive
            $intent | Add-Member NoteProperty createdAt ([DateTimeOffset]::UtcNow.ToString('o'))
            $task | Add-Member -Force NoteProperty CorrectionIntent $intent
            $task | Add-Member -Force NoteProperty CorrectionAdmission ([pscustomobject]@{contract='wish-obsolete-correction-registration-v1';state='Requested';admitted=$false;checkedAt=$null;reason='RegistrationOnly'})
            $audit=[pscustomobject]@{correctionId=$intent.correctionId;expectedBlock=$ExpectedBlock;obsoleteDependency=$ExpectedObsoleteDependency;originalSession=$Session;originalWorktree=$task.Worktree;originalBranch=$task.Branch;baseHistoryCount=$ExpectedHistoryCount}
            if ($replacement) { $audit|Add-Member NoteProperty replacesCorrectionId $replacement.intent.correctionId }
            SaveWish $task blocked -RecordEvent -CorrectionRegistration $audit | Out-Null
        }
        $response=[ordered]@{contract='wish-obsolete-correction-registration-v1';intent=$task.CorrectionIntent;admission=$task.CorrectionAdmission;status=$task.Status;correction=(Get-WishCorrectionProjection $task)}
        if ($Json) { ConvertTo-Json -InputObject $response -Depth 32 -Compress -WarningAction Stop } else { [pscustomobject]$response }
        return
    }
    if ($Action -eq 'resume' -and $task.Status -eq 'waiting' -and $task.WaitReturnState -in @('blocked','deferred')) {
        if ($task.Session -cne $Session) { throw 'Не совпадает владелец' }
        AssertWishTransition
        $returnState=$task.WaitReturnState
        $task | Add-Member -Force NoteProperty WaitReturnState ''
        SaveWish $task $returnState
        return
    }
    if ($Action -eq 'review' -and $task.Status -eq 'new') {
        $task.Agent=$Agent; $task.Session=$Session
        SaveWish $task review
        return
    }
    if ($Action -in 'claim','resume','prepare-resume') {
        if ($active.Count -ge 3 -or $active.Session -ccontains $Session) { throw 'Нет свободного места или сессия занята' }
        # Releasing an executor slot must not turn a single contended resource
        # into unbounded native-session/process fan-out. A resource waiter keeps
        # an issued reservation; dependency-only idle sessions do not.
        $resourceWaits=@($items | Where-Object { $_.Status -eq 'blocked' -and $_.Block.kind -in @('build-test.lock','todograph-update.lock') })
        $alreadyIssued=$task.Status -eq 'blocked' -and $task.Block.kind -in @('build-test.lock','todograph-update.lock')
        if (!$alreadyIssued -and $active.Count+$resourceWaits.Count -ge 9) { throw 'Лимит выданных исполнений (9): дождитесь завершения исходной команды или явно отложите ещё ожидающую. Новая сессия/заявка не создавалась.' }
    }
    if ($Action -eq 'claim') {
        if ($task.Status -ne 'new' -or !$Agent -or $active.Agent -contains $Agent -or $items.Session -ccontains $Session) { throw 'Задача, агент или сессия недоступны' }
        # A linked checkout reads the committed tree, never the main working files.
        if ((GitAt $root branch --show-current) -cne 'main') { throw 'Основная копия должна быть на main' }
        GitAt $root -c branch.autoSetupMerge=false worktree add -q --no-track -b $branch $tree main | Out-Host
        if (GitAt $tree for-each-ref '--format=%(upstream)' "refs/heads/$branch") { throw 'Unexpected upstream' }
        $task.Agent=$Agent; $task.Session=$Session; $task.Branch=$branch; $task.Worktree=$tree
        SaveWish $task active
        return
    }
    if ($Action -eq 'bind' -and $task.Status -eq 'active' -and $Reservation -cmatch '^pool-[a-f0-9]{32}$' -and $task.Session -ceq $Reservation -and $Session -cmatch '^ses_[a-zA-Z0-9]+$' -and $items.Session -cnotcontains $Session) {
        $task.Session=$Session
        SaveWish $task active
        return
    }
    if ($task.Session -cne $Session) { throw 'Не совпадает владелец' }
    if ($Action -in @('inspect-operation','reconcile-operation','resolve-interrupted','recover-terminal-callback')) {
        if ($RequestId -cnotmatch '^[a-f0-9]{32}$') { throw 'Укажите исходный -RequestId из истории задачи.' }
        if ($task.Worktree -ne $tree -or $task.Branch -cne $branch -or (GitAt $tree branch --show-current) -cne $branch) { throw 'Не совпадает исходный worktree или ветка; восстановите identity перед сверкой.' }
        if (@($task.LockOperations | Where-Object requestId -CEQ $RequestId).Count -ne 1) { throw 'Исходная операция не найдена или неоднозначна.' }
        $snapshot=Get-WorkspaceReconciliationSystemSnapshot
        $proof=Get-WorkspaceReconciliationProof $task $RequestId $root $snapshot
        if ($Action -eq 'recover-terminal-callback') {
            if (!$AcceptUnknownScope -or [string]::IsNullOrWhiteSpace($Reason) -or $Reason.Length -gt 2000) { throw 'Нужны адресное решение -Reason (до 2000) и -AcceptUnknownScope; это policy exception, не доказательство завершения всего scope.' }
            $recoveries=@($task.OperationCallbackRecoveries | Where-Object { $_ })
            $existing=@($recoveries | Where-Object { $_.coveredRequestIds -ccontains $RequestId } | Select-Object -Last 1)
            if ($existing.Count) {
                if ($existing[0].requestId -cne $RequestId -or $existing[0].originalRevision -cne $ExpectedRevision -or $existing[0].reason -cne $Reason -or !(Get-WorkspaceCallbackRecovery $task $proof)) { throw 'Решение или исходные свидетельства изменились; перечитайте original inspect/list. Новый callback/retry не создавался.' }
                $recovery=$existing[0]
            } else {
                if ($ExpectedRevision -cnotmatch '^[a-f0-9]{64}$' -or $ExpectedRevision -cne $proof.revision) { throw 'Наблюдение изменилось; повторите inspect-operation по исходному ID, не команду.' }
                if ($proof.reasonCode -cne 'TerminalCallbackIncomplete') { throw 'Допустим только TerminalCallbackIncomplete: terminal receipt, stale registry callback, подтверждённые Absent/Free, без живых потомков.' }
                if ($recoveries.Count -ge 1024) { throw 'Лимит истории восстановления callback.' }
                $recovery=[pscustomobject][ordered]@{contract='workspace-terminal-callback-recovery-v1';requestId=$RequestId;coveredRequestIds=@($proof.scope.requestId);ownerSession=$Session;sequence=($recoveries.Count+1);resolvedAt=[DateTimeOffset]::UtcNow.ToString('o');originalRevision=$ExpectedRevision;sourceProofFingerprint=$proof.proofFingerprint;reasonCode=$proof.reasonCode;reason=$Reason;acceptUnknownScope=$true;decision='AcceptTerminalCallback';outcome=$proof.outcome;historicalScopeProven=$false;warning='Завершающая запись принята владельцем; terminal outcome сохранён. Историческая полнота scope не доказана; повтор команды не разрешён.'}
                $task | Add-Member -Force NoteProperty OperationCallbackRecoveries (@($recoveries)+$recovery)
                SaveWish $task $task.Status | Out-Null
            }
            if ($Json) { ConvertTo-Json -InputObject $recovery -Depth 12 -Compress } else { $recovery }
            return
        }
        if ($Action -eq 'resolve-interrupted') {
            if (!$AcceptUnknownScope -or [string]::IsNullOrWhiteSpace($Reason) -or $Reason.Length -gt 2000) { throw 'Нужны явные -AcceptUnknownScope и -Reason (до 2000 символов): историческая полнота scope не доказана; исход Unknown.' }
            $resolutions=@($task.OperationResolutions | Where-Object { $_ })
            $existing=@($resolutions | Where-Object { $_.coveredRequestIds -ccontains $RequestId } | Select-Object -Last 1)
            if ($existing.Count) {
                if ($existing[0].requestId -cne $RequestId -or $existing[0].originalRevision -cne $ExpectedRevision -or $existing[0].reason -cne $Reason -or !(Get-WorkspaceOwnerResolution $task $proof)) { throw 'Решение уже существует либо свидетельства изменились; сверьте original inspect/list. Новое решение и повтор команды не создавались.' }
                $resolution=$existing[0]
            } else {
                if ($ExpectedRevision -cnotmatch '^[a-f0-9]{64}$' -or $ExpectedRevision -cne $proof.revision) { throw 'Наблюдение изменилось. Повторите inspect-operation по исходному ID; команда не повторялась.' }
                if ($proof.reasonCode -cne 'LegacyScopeIncomplete') { throw 'Разрешён только LegacyScopeIncomplete при подтверждённых Absent/Free; остальные guards не отменяются.' }
                if ($resolutions.Count -ge 1024) { throw 'Лимит истории решений; сохраните историю и согласуйте продолжение.' }
                $resolution=[pscustomobject][ordered]@{contract='workspace-interruption-resolution-v1';requestId=$RequestId;coveredRequestIds=@($proof.scope.requestId);ownerSession=$Session;sequence=($resolutions.Count+1);resolvedAt=[DateTimeOffset]::UtcNow.ToString('o');originalRevision=$ExpectedRevision;sourceProofFingerprint=$proof.proofFingerprint;reasonCode=$proof.reasonCode;reason=$Reason;acceptUnknownScope=$true;decision='InterruptedUnknown';outcome='Unknown';historicalScopeProven=$false;warning='Прервано; исход неизвестен; закрыто владельцем. Историческая полнота scope не доказана.'}
                $task | Add-Member -Force NoteProperty OperationResolutions (@($resolutions)+$resolution)
                SaveWish $task $task.Status | Out-Null
            }
            if ($Json) { ConvertTo-Json -InputObject $resolution -Depth 12 -Compress } else { $resolution }
            return
        }
        $history=@($task.OperationReconciliations | Where-Object { $_ })
        $previous=@($history | Where-Object { $_.requestId -ceq $RequestId -and $_.revision -ceq $proof.revision } | Select-Object -Last 1)
        $currentReasonCode=$proof.reasonCode
        if ($Action -eq 'reconcile-operation') {
            if ($ExpectedRevision -cnotmatch '^[a-f0-9]{64}$' -or $ExpectedRevision -cne $proof.revision) { throw 'Наблюдение изменилось. Повторите inspect-operation по исходному ID; команда не повторялась.' }
            if (!$previous.Count) {
                if ($history.Count -ge 1024) { throw 'Лимит истории сверок; сохраните историю и согласуйте продолжение.' }
                $proof | Add-Member NoteProperty sequence ($history.Count+1)
                $task | Add-Member -Force NoteProperty OperationReconciliations (@($history)+$proof)
                SaveWish $task $task.Status | Out-Null
            } else { $proof=$previous[0] }
        }
        $proof | Add-Member -Force NoteProperty persisted ($Action -eq 'reconcile-operation' -or $previous.Count -gt 0)
        $proof | Add-Member -Force NoteProperty reasonCode $currentReasonCode
        $resolution=Get-WorkspaceOwnerResolution $task $proof
        $lastResolution=@($task.OperationResolutions | Where-Object { $_.coveredRequestIds -ccontains $RequestId } | Select-Object -Last 1)[0]
        if (!$resolution -and $lastResolution -and $lastResolution.requestId -cne $RequestId) {
            $rootProof=Get-WorkspaceReconciliationProof $task $lastResolution.requestId $root $snapshot
            $resolution=Get-WorkspaceOwnerResolution $task $rootProof
        }
        $proof | Add-Member -Force NoteProperty lastResolution $lastResolution
        $callback=Get-WorkspaceCallbackRecovery $task $proof
        $lastCallback=@($task.OperationCallbackRecoveries | Where-Object { $_.coveredRequestIds -ccontains $RequestId } | Select-Object -Last 1)[0]
        if (!$callback -and $lastCallback -and $lastCallback.requestId -cne $RequestId) {
            $rootProof=Get-WorkspaceReconciliationProof $task $lastCallback.requestId $root $snapshot
            $callback=Get-WorkspaceCallbackRecovery $task $rootProof
        }
        $proof | Add-Member -Force NoteProperty lastCallbackRecovery $lastCallback
        $proof | Add-Member -Force NoteProperty transitionAllowed ([bool]($proof.transitionEligible -or $resolution -or $callback))
        $proof | Add-Member -Force NoteProperty transitionBasis $(if ($callback) {'TerminalCallbackOwnerDecision'} elseif ($resolution) {'OwnerResolution'} elseif ($proof.transitionEligible) {'QuiescenceProof'} else {'None'})
        $proof | Add-Member -Force NoteProperty historicalScopeProven $(if ($resolution -or $callback) {$false} else {$null})
        if ($Json) { ConvertTo-Json -InputObject $proof -Depth 12 -Compress } else { $proof }
        return
    }
    if ($Action -eq 'lock-state') {
        $op=Read-WorkspaceOperation $OperationPath
        if ($op.contract -cne 'workspace-operation-v1' -or $op.requestId -cnotmatch '^[a-f0-9]{32}$' -or $op.sessionId -cne $Session -or !(Test-WorkspaceProcessIdentity $op) -or (Get-WorkspaceLeaseState $OperationPath) -ne 'Held') { throw 'Не подтверждён исходный lifecycle команды.' }
        $kind=Split-Path $op.lockPath -Leaf
        if ($kind -notin @('build-test.lock','todograph-update.lock')) { throw 'Неизвестный ресурс блокировки.' }
        $allowed=@(foreach ($base in @($root,$task.Worktree)) { if ($base) { [IO.Path]::GetFullPath((Join-Path $base "artifacts/$kind")) } })
        if ([IO.Path]::GetFullPath($op.lockPath) -notin $allowed -or [IO.Path]::GetFullPath($OperationPath) -ne [IO.Path]::GetFullPath((Join-Path "$($op.lockPath).operations" "$($op.requestId).json"))) { throw 'Lifecycle находится вне ресурса задачи.' }
        if ($op.command.Length -gt 32768 -or $op.phase -notin @('Queued','Acquired','Delegating','Executing','Completed','Failed')) { throw 'Недопустимый lifecycle команды.' }
        $known=@($task.LockOperations | Where-Object requestId -CEQ $op.requestId | Select-Object -First 1)[0]
        foreach ($resolution in @($task.OperationResolutions | Where-Object { $_.decision -ceq 'InterruptedUnknown' -and $_.outcome -ceq 'Unknown' })) {
            $originals=@($task.LockOperations | Where-Object { $resolution.coveredRequestIds -ccontains $_.requestId })
            if ($resolution.coveredRequestIds -cnotcontains $op.requestId -and @($originals | Where-Object command -CEQ $op.command).Count) { throw 'Точный повтор исходной Unknown-команды под новым UUID запрещён. Решение владельца разрешает управление задачей, не retry; отдельный human retry contract не реализован.' }
        }
        foreach ($callback in @($task.OperationCallbackRecoveries | Where-Object { $_.contract -ceq 'workspace-terminal-callback-recovery-v1' })) {
            $originals=@($task.LockOperations | Where-Object { $callback.coveredRequestIds -ccontains $_.requestId })
            if ($callback.coveredRequestIds -cnotcontains $op.requestId -and @($originals | Where-Object command -CEQ $op.command).Count) { throw 'Повтор исходной команды после восстановления callback под новым UUID запрещён.' }
        }
        if ($known -and ($known.command -cne $op.command -or $known.processId -ne $op.processId -or $known.processStartedAt -cne $op.processStartedAt -or $known.lockPath -cne $op.lockPath)) { throw 'Изменилась identity исходной команды.' }
        if (!$known -and @($task.LockOperations).Count -ge 256) { throw 'Лимит истории команд задачи; сохраните результат и согласуйте продолжение.' }
        $rest=@($task.LockOperations | Where-Object { $_ -and $_.requestId -cne $op.requestId })
        $task | Add-Member -Force NoteProperty LockOperations (@($rest)+$op)
        $observation=Get-WorkspaceOperationObservation $OperationPath
        $target=$task.Status;$decision='Continue';$previousAgent=''
        if ($op.phase -in @('Queued','Acquired','Delegating','Executing') -and $task.Status -in @('deferred','cancelled','waiting')) {
            if ($op.phase -in @('Delegating','Executing')) { throw 'Нельзя начать команду после ожидания/отмены.' }
            $decision='Stop'
        } elseif ($op.phase -eq 'Queued') {
            if ($task.Status -notin @('active','blocked') -or ($task.Status -eq 'blocked' -and $task.Block.id -cne $op.requestId)) { throw 'Новая команда не может обойти действующую блокировку.' }
            $task | Add-Member -Force NoteProperty Block ([pscustomobject]@{id=$op.requestId;kind=$kind;reason=$(if ($kind -eq 'build-test.lock') {'Ожидание очереди сборок и тестов.'} else {'Ожидание очереди обновления приложения.'});dependsOn=@();createdAt=$op.createdAt;operationPath=$OperationPath;observation=$observation})
            $otherExecuting=@(foreach ($other in @($rest | Where-Object phase -EQ 'Executing')) {
                if (!(Test-WorkspaceReconciledTransition $task $other $root)) { $other }
            })
            $target=if ($otherExecuting.Count) { 'active' } else { 'blocked' }
        } elseif ($op.phase -eq 'Acquired') {
            if ($task.Status -notin @('active','blocked') -or ($task.Status -eq 'blocked' -and $task.Block.id -cne $op.requestId)) { throw 'Действующая блокировка или назначение изменились.' }
            if ($task.Status -eq 'blocked') {
                if ($task.ResumeDelivery.state -in @('Prepared','Sending','Unknown')) { throw 'Сначала сверьте исходную доставку; смена слота не разрешает повторное исполнение.' }
                $slot=GetWishAdmissionSlot
                if (!$slot) {
                    $decision='Wait';$observation.nextAction='Ресурс получен; ожидать свободный слот исполнителя, не повторять команду.'
                } else {
                    if ($task.Worktree -ne $tree -or $task.Branch -cne $branch -or (GitAt $tree branch --show-current) -cne $branch) { throw 'Не совпадает worktree перед допуском команды.' }
                    $previousAgent=$task.Agent;$task.Agent=$slot
                    $target='active'
                }
            }
        } elseif ($op.phase -in @('Delegating','Executing') -and $task.Status -ne 'active') { throw 'Перед исполнением команды не получен слот.' }
        if ($task.Block.id -ceq $op.requestId) { $task.Block.observation=$observation }
        $ownedProgress=(!$known -and $task.CorrectionDelivery.state -ceq 'Sent' -and [DateTimeOffset]::Parse($op.createdAt) -ge [DateTimeOffset]::Parse($task.CorrectionDelivery.receipt.observedAt))
        SaveWish $task $target -PreviousAgent $previousAgent -CorrectionOwnerProgress:$ownedProgress | Out-Null
        $response=[pscustomobject]@{decision=$decision;requestId=$op.requestId;status=$target}
        if ($Json) { ConvertTo-Json -InputObject $response -Compress } else { $response }
        return
    }
    if ($Action -eq 'observe-block') {
        if ($task.Status -ne 'blocked' -or !$ExpectedBlock -or $task.Block.id -cne $ExpectedBlock -or $task.Block.kind -ne 'wish-dependency') { throw 'Блокировка изменилась.' }
        $task.Block.observation=TestWishDependencies $task @($task.Block.dependsOn)
        SaveWish $task blocked
        return
    }
    if ($Action -eq 'delivery') {
        if (!$ExpectedBlock -or $task.Block.id -cne $ExpectedBlock -or $task.ResumeDelivery.blockId -cne $ExpectedBlock -or !$DeliveryState) { throw 'Не совпадает исходная доставка.' }
        if ($task.Status -notin @('active','blocked') -or $task.ResumeDelivery.state -notin @('Prepared','Sending','Unknown','Sent')) { throw 'Доставка больше не ожидается.' }
        if ($DeliveryState -in @('Sending','NotSent') -and $task.ResumeDelivery.state -ne 'Prepared') { throw 'Повторная передача или отказ после возможной отправки запрещены.' }
        if ($task.ResumeDelivery.state -eq 'Sent' -and $DeliveryState -ne 'Sent') { throw 'Подтверждённую доставку нельзя сделать неопределённой.' }
        $task.ResumeDelivery.state=$DeliveryState
        $task.ResumeDelivery.updatedAt=[DateTimeOffset]::UtcNow.ToString('o')
        $target=$task.Status
        if ($DeliveryState -eq 'NotSent') {
            $Reason='Продолжение не отправлено: состояние сессии изменилось до передачи. Откройте исходную сессию для проверки.'
            $target='waiting'
        }
        if ($DeliveryState -eq 'Unknown') {
            $task.Block.observation=[pscustomobject]@{state='Unknown';checkedAt=$task.ResumeDelivery.updatedAt;message='Исходная доставка продолжения не подтверждена.';nextAction='Сверить исходный message ID в сессии; не повторять отправку и не освобождать слот до сверки.'}
            # Execution may already have been admitted by native. Keep the slot
            # reserved until read-only reconciliation; uncertainty is not idle.
        }
        SaveWish $task $target
        return
    }
    if ($task.Status -eq 'active' -or $Action -in @('wait','block','defer','cancel','resume','prepare-resume','finish')) {
        AssertWishTransition
    }
    if ($Action -eq 'wait' -and $task.Status -in @('blocked','deferred')) {
        if ($task.Block.kind -in @('build-test.lock','todograph-update.lock') -and (Get-WorkspaceOperationObservation $task.Block.operationPath).live) { throw 'Исходная команда ожидает ресурс; для отдельного решения сначала явно отложите её через defer и дождитесь завершения wrapper.' }
        $task | Add-Member -Force NoteProperty WaitReturnState $task.Status
        SaveWish $task waiting
        return
    }
    if ($Action -eq 'block') {
        $enrollment=$null
        if ($EnrollDeferredForAutoResume) {
            # Explicit opt-in is a caller acknowledgement, not evidence of human
            # consent. CAS and all evidence reads stay inside registry.lock.
            if ($task.Status -cne 'deferred' -or $task.Block.kind -cne 'wish-dependency' -or $task.Block.id -cnotmatch '^[a-f0-9]{32}$') { throw 'Автоожидание разрешено только из deferred с исходной wish-dependency блокировкой.' }
            if (!$ExpectedBlock -or $task.Block.id -cne $ExpectedBlock -or $ExpectedHistoryCount -lt 0 -or $task.History -isnot [array] -or !$task.History.Count -or $task.History.Count -ne $ExpectedHistoryCount) { throw 'Ожидание или история изменились; перечитайте list и заново подтвердите адресное решение человека. Нужны актуальные ExpectedBlock и ExpectedHistoryCount.' }
            if ($task.Worktree -ne $tree -or $task.Branch -cne $branch -or (GitAt $tree branch --show-current) -cne $branch) { throw 'Не совпадает исходный worktree или ветка deferred задачи.' }
            if ($task.WaitReturnState) { throw 'Не подтверждено состояние управления задачей; сверьте исходную доставку/возврат вопроса без повторной отправки.' }
            if ($null -ne $task.ResumeDelivery) {
                # Historical message IDs remain opaque msg_ IDs, not necessarily
                # the current msg_wish_<UUID> writer format or the new block ID.
                $delivery=$task.ResumeDelivery
                if ($delivery.state -isnot [string] -or $delivery.state -cnotin @('Sent','NotSent') -or $delivery.id -isnot [string] -or $delivery.id -cnotmatch '\Amsg_\S+\z' -or $delivery.blockId -isnot [string] -or $delivery.blockId -cnotmatch '\A[a-f0-9]{32}\z') { throw 'Не подтверждена identity исходной доставки; сверьте её original message ID и Block ID без перезаписи или повторной отправки.' }
            }
            Assert-WishStateHistory $task 'deferred' $Session
            # An old resource wrapper may still be leaving defer. Do not enroll
            # it as a dependency waiter while its lease/control is uncertain.
            foreach ($operation in @($task.LockOperations | Where-Object { $_ })) {
                $kind=Split-Path $operation.lockPath -Leaf
                $allowed=@(foreach ($base in @($root,$task.Worktree)) { [IO.Path]::GetFullPath((Join-Path $base "artifacts/$kind")) })
                if ($operation.requestId -cnotmatch '^[a-f0-9]{32}$' -or $operation.sessionId -cne $Session -or $kind -cnotin @('build-test.lock','todograph-update.lock') -or [IO.Path]::GetFullPath($operation.lockPath) -notin $allowed -or $operation.phase -cnotin @('Created','Queued','Acquired','Delegating','Executing','Completed','Failed')) { throw 'Не подтверждена исходная ресурсная операция deferred задачи.' }
                $path=Join-Path "$($operation.lockPath).operations" "$($operation.requestId).json"
                if ((Get-WorkspaceLeaseState $path) -cne 'Free') { throw 'Исходный ресурсный lease ещё удерживается или недоступен; дождитесь wrapper и сверьте исходную операцию.' }
                if ($operation.phase -in @('Created','Queued','Acquired') -and !(Test-WorkspaceReconciledTransition $task $operation $root)) { throw 'Исходная ресурсная операция не завершена; нужна сохранённая свежая сверка inspect-operation/reconcile-operation.' }
                if ($operation.phase -in @('Completed','Failed')) {
                    # Terminal result/identity proof, not historical process-scope
                    # quiescence. Validate BOTH original metadata and the receipt;
                    # missing values on both sides are not identity evidence.
                    $receipt=Read-WorkspaceOperation $path
                    $identityFields=@('contract','requestId','sessionId','processId','processStartedAt','hostName','lockPath','command','parentRequestId','createdAt')
                    foreach ($record in @($operation,$receipt)) {
                        foreach ($field in ($identityFields+@('updatedAt','phase','exitCode'))) {
                            if (!$record.PSObject.Properties[$field]) { throw "Неполная terminal identity/result исходной операции ($field)." }
                        }
                        foreach ($field in @('contract','requestId','sessionId','processStartedAt','hostName','lockPath','command','createdAt','updatedAt','phase')) {
                            if ($record.$field -isnot [string] -or ($field -ne 'command' -and [string]::IsNullOrWhiteSpace($record.$field))) { throw "Недопустимый тип/значение terminal identity ($field)." }
                        }
                        if ($record.contract -cne 'workspace-operation-v1' -or $record.hostName -cne [Environment]::MachineName -or ($null -ne $record.parentRequestId -and $record.parentRequestId -isnot [string]) -or ($record.processId -isnot [int] -and $record.processId -isnot [long]) -or $record.processId -le 0 -or $record.processId -gt [int]::MaxValue) { throw 'Не подтверждена исходная terminal identity операции.' }
                        $started=[DateTimeOffset]::MinValue;$created=[DateTimeOffset]::MinValue;$updated=[DateTimeOffset]::MinValue
                        if (![DateTimeOffset]::TryParse($record.processStartedAt,[ref]$started) -or ![DateTimeOffset]::TryParse($record.createdAt,[ref]$created) -or ![DateTimeOffset]::TryParse($record.updatedAt,[ref]$updated) -or $started -gt $created -or $created -gt $updated -or $updated -gt [DateTimeOffset]::UtcNow.AddSeconds(5)) { throw 'Не подтверждены времена исходной terminal операции.' }
                        if ($record.phase -cnotin @('Completed','Failed') -or ($record.exitCode -isnot [int] -and $record.exitCode -isnot [long]) -or $record.exitCode -lt [int]::MinValue -or $record.exitCode -gt [int]::MaxValue -or ($record.phase -ceq 'Completed' -and $record.exitCode -ne 0) -or ($record.phase -ceq 'Failed' -and $record.exitCode -eq 0)) { throw 'Terminal receipt/metadata не подтверждают phase/exitCode.' }
                    }
                    foreach ($field in $identityFields) {
                        if ($receipt.$field -cne $operation.$field) { throw "Изменилась identity исходной terminal операции ($field)." }
                    }
                    if ($receipt.phase -cne $operation.phase -or $receipt.exitCode -ne $operation.exitCode -or (Get-WorkspaceLeaseState $path) -cne 'Free') { throw 'Terminal lifecycle исходной ресурсной операции изменился или lease не свободен.' }
                }
            }
            $oldCheck=TestWishDependencies $task @($task.Block.dependsOn)
            if ($oldCheck.state -cne 'Ready') { throw 'Прежняя зависимость ещё не Ready либо недоступна; автоматическое ожидание не переназначено.' }
            $enrollment=[pscustomobject]@{expectedHistoryCount=$ExpectedHistoryCount;previousStateReason=$task.StateReason;previousBlock=$task.Block;previousDependencyCheck=$oldCheck}
        } elseif ($task.Status -notin @('active','waiting','blocked')) { throw 'Заблокировать можно назначенную задачу.' }
        if ([string]::IsNullOrWhiteSpace($Reason) -or $Reason.Length -gt 2000) { throw 'Укажите причину -Reason (до 2000 символов).' }
        $DependsOn=@($DependsOn | Sort-Object -Unique)
        $check=TestWishDependencies $task $DependsOn
        if ($check.state -eq 'Unknown') { throw $check.message }
        if ($enrollment -and $check.state -cne 'Pending') { throw 'Новое автоожидание требует Pending зависимости; Ready/Unknown не дают права на этот переход.' }
        if ($task.Status -eq 'blocked' -and $task.Block.reason -ceq $Reason -and (@($task.Block.dependsOn) -join ',') -ceq ($DependsOn -join ',')) { return $task }
        $task | Add-Member -Force NoteProperty Block ([pscustomobject]@{id=[guid]::NewGuid().ToString('N');kind='wish-dependency';reason=$Reason;dependsOn=$DependsOn;createdAt=[DateTimeOffset]::UtcNow.ToString('o');observation=$check})
        SaveWish $task blocked -RecordEvent -DeferredEnrollment $enrollment
        return
    }
    if ($Action -in @('defer','cancel')) {
        if ($task.Status -notin @('active','waiting','blocked','deferred')) { throw 'Недопустимый переход.' }
        if ([string]::IsNullOrWhiteSpace($Reason)) { throw 'Укажите причину -Reason.' }
        $closure=$null
        if ((Get-WishCorrectionPhase $task) -ceq 'Requested') {
            if ($Reason.Length -gt 2000) { throw 'Причина закрытия correction intent — до 2000 символов.' }
            $task.CorrectionAdmission.state='Closed';$task.CorrectionAdmission.reason=$Reason
            $task.CorrectionAdmission | Add-Member NoteProperty closedAt ([DateTimeOffset]::UtcNow.ToString('o'))
            $task.CorrectionAdmission | Add-Member NoteProperty closedBy $Session
            $task.CorrectionAdmission | Add-Member NoteProperty closeAction $Action
            $closure=[pscustomobject]@{correctionId=$task.CorrectionIntent.correctionId;action=$Action;reason=$Reason}
        }
        SaveWish $task $(if ($Action -eq 'defer') {'deferred'} else {'cancelled'}) -RecordEvent:($task.StateReason -cne $Reason) -CorrectionClosure $closure
        return
    }
    if ($Action -in @('resume','prepare-resume') -and $task.Status -in @('waiting','blocked','deferred')) {
        if ($Action -eq 'prepare-resume' -and ($task.Status -ne 'blocked' -or $task.Block.kind -ne 'wish-dependency' -or $IdleMessage -cnotmatch '^msg_' -or ($task.ResumeDelivery -and $task.ResumeDelivery.blockId -ceq $ExpectedBlock))) { throw 'Автоматическое продолжение не разрешено или доставка уже существует.' }
        if ($task.Block -and $task.Status -ne 'waiting') {
            if (!$ExpectedBlock -or $task.Block.id -cne $ExpectedBlock) { throw 'Укажите актуальный -ExpectedBlock из list.' }
            if ($task.Block.kind -eq 'wish-dependency') {
                $check=TestWishDependencies $task @($task.Block.dependsOn)
                if ($check.state -ne 'Ready') { throw $check.message }
            } else {
                $check=Get-WorkspaceOperationObservation $task.Block.operationPath
                $original=@($task.LockOperations | Where-Object requestId -CEQ $task.Block.id | Select-Object -First 1)[0]
                if (($check.state -notin @('Completed','Failed') -or $check.live) -and (!$original -or !(Test-WorkspaceReconciledTransition $task $original $root))) { throw 'Живую команду продолжает только исходный wrapper. Для ручного продолжения нужен terminal lifecycle либо сохранённая и заново подтверждённая адресная сверка quiescence.' }
            }
        }
        if ($task.Worktree -ne $tree -or $task.Branch -cne $branch -or (GitAt $tree branch --show-current) -cne $branch) { throw 'Не совпадает worktree или ветка.' }
        $slot=GetWishAdmissionSlot
        if (!$slot) { throw 'Нет свободного слота исполнителя; исходная сессия и операции сохранены.' }
        $previousAgent=$task.Agent;$task.Agent=$slot
        if ($Action -eq 'prepare-resume') {
            $now=[DateTimeOffset]::UtcNow.ToString('o')
            $task | Add-Member -Force NoteProperty ResumeDelivery ([pscustomobject]@{blockId=$ExpectedBlock;id='msg_wish_'+[guid]::NewGuid().ToString('N');idleMessage=$IdleMessage;state='Prepared';createdAt=$now;updatedAt=$now})
        }
        SaveWish $task active -PreviousAgent $previousAgent; return
    }
    if ($task.Status -ne 'active') { throw 'Задача не в работе' }
    if ($Action -eq 'wait') { SaveWish $task waiting; return }
    if ($Action -ne 'finish') { throw 'Недопустимый переход' }
    if ($task.Worktree -ne $tree -or $task.Branch -ne $branch) { throw 'Не совпадает worktree' }
    RequireMain
    if ((GitAt $tree branch --show-current) -cne $branch -or (GitAt $tree status --porcelain)) { throw 'Проверьте ветку и закоммитьте изменения задачи' }
    $task.Commit=GitAt $tree rev-parse HEAD
    GitAt $tree merge-base --is-ancestor main HEAD
    GitAt $root merge --ff-only --no-overwrite-ignore $task.Commit | Out-Host
    if ((GitAt $root rev-parse HEAD) -ne $task.Commit) { throw 'Проверьте результат слияния' }
    SaveWish $task done
    GitAt $root worktree remove $tree
    GitAt $root branch --delete $branch | Out-Host
} finally { $guard.Dispose() }
