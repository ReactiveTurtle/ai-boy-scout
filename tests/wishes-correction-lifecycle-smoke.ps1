#requires -Version 7.5
param([Parameter(Mandatory=$true)][string]$Output,[switch]$LegacyHistoryCheckpoint)
$ErrorActionPreference='Stop'
if (!$env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
if (Test-Path $Output) { throw 'Fresh output required' }
New-Item -ItemType Directory $Output|Out-Null
$source=Split-Path $PSScriptRoot;$script:checks=0;$script:denials=0
function Check($Ok,[string]$Name) {
    $script:checks++
    [IO.File]::AppendAllText("$Output/assertions.jsonl",((@{number=$script:checks;passed=[bool]$Ok;name=$Name}|ConvertTo-Json -Compress)+"`n"))
    if (!$Ok) { throw "Q2 assertion: $Name; $Output" }
}
function G { & git -C $script:repo @args;if($LASTEXITCODE){throw "Own fixture Git: $args"} }
function ReadOwn { & $script:cli list -Id 1 }
function SaveConfig { $script:config|ConvertTo-Json -Depth 16|Set-Content "$script:repo/.agent-work/remote.json" -Encoding utf8 }
function Calls { if(Test-Path "$script:repo/.agent-work/calls.jsonl"){Get-Content "$script:repo/.agent-work/calls.jsonl"|ForEach-Object {$_|ConvertFrom-Json}} }
function InvokeCorrection([string]$Action) {
    $row=ReadOwn
    & $script:cli $Action -Id 1 -Session ses_q2owner -ExpectedCorrection $row.CorrectionIntent.correctionId -ExpectedHistoryCount $row.History.Count -ExpectedRevision $row.Correction.revision
}
function Deny([scriptblock]$Action,[string]$Name) {
    $before=ReadOwn;$bytes=[Convert]::ToBase64String([IO.File]::ReadAllBytes($before.File));$failed=$false
    try { & $Action|Out-Null } catch { $failed=$true }
    Check $failed $Name
    $after=ReadOwn
    Check ($after.File -ceq $before.File -and [Convert]::ToBase64String([IO.File]::ReadAllBytes($after.File)) -ceq $bytes) "$Name preserves target bytes"
    $script:denials++
}
function OwnMutation([scriptblock]$Change,[scriptblock]$Attempt) {
    $row=ReadOwn;$bytes=[IO.File]::ReadAllBytes($row.File);$data=[IO.File]::ReadAllText($row.File)|ConvertFrom-Json -DateKind String
    & $Change $data
    [IO.File]::WriteAllText($row.File,($data|ConvertTo-Json -Depth 32))
    try { & $Attempt } finally { [IO.File]::WriteAllBytes($row.File,$bytes) }
}
function NewScenario([string]$Name) {
    $script:repo=Join-Path $Output $Name;$script:cli=Join-Path $script:repo 'scripts/wishes.ps1'
    New-Item -ItemType Directory "$script:repo/scripts"|Out-Null
    foreach($file in 'wishes.ps1','workspace-lock.ps1','wish-lock-lifecycle.ps1','wish-pool-status.ps1','wish-pool-task.ps1','wish-correction-remote.ps1','wish-correction-lifecycle.ps1') { Copy-Item "$source/scripts/$file" "$script:repo/scripts/$file" }
    Copy-Item "$source/AGENTS.md" "$script:repo/AGENTS.md"
    # Private inert transport seam in OWNED copied package only. No public CLI/env/origin override.
    # All production typed parsing, durable state, locks and CAS remain unchanged.
    Add-Content "$script:repo/scripts/wish-correction-remote.ps1" @'
function Invoke-WishCorrectionHttp($Phase,$Address,$Operation,$Delivery) {
    $base=Split-Path $PSScriptRoot
    $lease=Open-WorkspaceLockFile (Join-Path $base '.agent-work/wishes/registry.lock') None
    if (!$lease) { throw 'FixtureHttpUnderRegistryLock' };$lease.Dispose()
    $config=Get-Content -Raw (Join-Path $base '.agent-work/remote.json')|ConvertFrom-Json -DateKind String
    $rows=@(Get-ChildItem (Join-Path $base '.agent-work/wishes') -Filter '000001-*.json')
    if($rows.Count -ne 1){throw 'Fixture owner record ambiguous'}
    $row=Get-Content -Raw $rows[0].FullName|ConvertFrom-Json -DateKind String
    $entry=@{operation=$Operation;requestId=$Delivery.requestId;text=$Delivery.text;expectedIdleId=$Delivery.expectedIdleId;expectedAssistantId=$Delivery.expectedAssistantId;filename=$rows[0].Name;deliveryState=$row.CorrectionDelivery.state}
    $entry|ConvertTo-Json -Compress|Add-Content (Join-Path $base '.agent-work/calls.jsonl')
    $now=[DateTimeOffset]::UtcNow;$at=$now.AddMilliseconds(-10).ToString('o')
    if($Operation -ceq 'Link') {
        $body=@{projectId=$Address.projectId;linkId=$Address.externalLinkId;observedAt=$at;session=@{sessionId=$Address.originalSession;directory=$Address.originalWorktree;nativeDirectory='C:\NotFingerprint'}}
    } elseif($Operation -ceq 'Facts') {
        if($config.expirePhase){$Phase.clock=[pscustomobject]@{Elapsed=[TimeSpan]::FromSeconds(66)}}
        if($config.slotMutate){foreach($n in 2..4){& (Join-Path $PSScriptRoot 'wishes.ps1') claim -Id $n -Session "ses_duringHttp$n" -Agent "pool-$($n-1)"|Out-Null}}
        if($config.casMutate){$row.Description+=' concurrent own writer';[IO.File]::WriteAllText($rows[0].FullName,($row|ConvertTo-Json -Depth 32))}
        $source=@{state='Observed';pending=$false;observedAt=$at;code='Observed'}
        $body=@{contract='external-chat-workturn-facts-v1';complete=$true;pending=@{contract='external-chat-pending-facts-v1';projectId=$Address.projectId;linkId=$Address.externalLinkId;sessionId=$Address.originalSession;confirmedDirectory=$Address.originalWorktree;nativeState=$config.nativeState;startedAt=$now.AddMilliseconds(-20).ToString('o');finishedAt=$now.ToString('o');questions=$source;permissions=$source;queuedInput=$source;complete=$true;pending=$false;code='Observed'};terminal=@{state='Observed';code='Observed';latestIdleId=$config.idle;idleCreated=$config.idleCreated;outcome='succeeded';precedingAssistantId='msg_assistantOwned';assistantCompleted=$config.assistantCompleted;finish='stop';observedAt=$at}}
    } else {
        if($Operation -ceq 'Submit' -and ($rows[0].Name -cnotmatch '^000001-active-' -or $row.CorrectionDelivery.state -cne 'Sending')){throw 'FixturePostBeforeDurableSending'}
        if($Operation -ceq 'Submit' -and $config.concurrentObserve) {
            $current=& (Join-Path $PSScriptRoot 'wishes.ps1') list -Id 1
            & (Join-Path $PSScriptRoot 'wishes.ps1') correction-delivery -Id 1 -Session $Address.originalSession -ExpectedCorrection $Address.correctionId -ExpectedHistoryCount $current.History.Count -ExpectedRevision $current.Correction.revision|Out-Null
        }
        $state=if($Operation -ceq 'Receipt'){$config.receiptState}else{$config.submitState}
        if($state -ceq 'Missing'){throw 'FixtureReceipt404'}
        $sent=$state -ceq 'Sent';$notSent=$state -ceq 'NotSent'
        $body=@{contract='external-chat-conditional-continuation-v1';projectId=$Address.projectId;linkId=$Address.externalLinkId;sessionId=$Address.originalSession;requestId=$Delivery.requestId;nativeMessageId=$Delivery.nativeMessageId;expectedIdleId=$Delivery.expectedIdleId;expectedAssistantId=$Delivery.expectedAssistantId;payloadFingerprint=$Delivery.payloadFingerprint;state=$state;code=$(if($sent){'ExactOriginalAccepted'}elseif($notSent){'ExpectedBoundaryNotClear'}else{'Recorded'});mayExecute=(!$notSent);observedAt=[DateTimeOffset]::UtcNow.ToString('o');proofSource=$(if($sent){'PromptAck'}else{'Journal'})}
    }
    return [pscustomobject]@{bytes=[Text.Encoding]::UTF8.GetBytes(($body|ConvertTo-Json -Depth 16 -Compress))}
}
'@ -Encoding utf8
    G init -q -b main;G config user.name fixture;G config user.email fixture@example.invalid
    @('/.agent-work/','/artifacts/')|Set-Content "$script:repo/.gitignore";G add .;G commit -qm base
    foreach($n in 1..6){& $script:cli add -Title "Own Q2 $n" -Description 'Private ordinary lifecycle fixture'|Out-Null}
    & $script:cli claim -Id 1 -Session ses_q2owner -Agent pool-1|Out-Null
    $blocked=& $script:cli block -Id 1 -Session ses_q2owner -DependsOn 6 -Reason 'Own original edge'
    if ($LegacyHistoryCheckpoint) {
        # OWNED fixture only: model a legacy prefix gap, never edit production data.
        $data=[IO.File]::ReadAllText($blocked.File)|ConvertFrom-Json -DateKind String
        $data.History=@($data.History|Select-Object -Skip 1)
        [IO.File]::WriteAllText($blocked.File,($data|ConvertTo-Json -Depth 32))
        $legacy=& $script:cli list -Id 1
        Check ($legacy.HistoryContinuity.state -ceq 'MissingPrefix') 'legacy prefix gap is explicit before checkpoint'
        & $script:cli checkpoint-history -Id 1 -Session ses_q2owner -RequestId ([guid]::NewGuid().ToString('N')) -ExpectedBlock $legacy.Block.id -ExpectedHistoryCount $legacy.History.Count -ExpectedRevision $legacy.HistoryContinuity.revision -AcceptIncompleteHistory -ApprovalReference 'own addressed fixture decision' -Reason 'Acknowledge missing prefix; no initial events invented'|Out-Null
        $blocked=& $script:cli list -Id 1
        Check ($blocked.HistoryContinuity.state -ceq 'AcknowledgedIncomplete' -and !$blocked.HistoryContinuity.prefixComplete) 'checkpoint never declares complete history'
    }
    $script:originalBlockedPath=$blocked.File
    $script:registration=@{Action='request-obsolete-correction';Id=1;Session='ses_q2owner';ExpectedBlock=$blocked.Block.id;ExpectedHistoryCount=$blocked.History.Count;ExpectedObsoleteDependency=6;CorrectionId=[guid]::NewGuid();ProjectId=[guid]::NewGuid();ExternalLinkId=[guid]::NewGuid();ApprovalReference='own addressed fixture decision';Reason='Own explicit original correction decision'}
    & $script:cli @script:registration|Out-Null
    $now=[DateTimeOffset]::UtcNow
    $script:config=[pscustomobject]@{nativeState='Idle';idle='msg_idleOwned';idleCreated=$now.AddSeconds(-10).ToUnixTimeMilliseconds();assistantCompleted=$now.AddSeconds(-11).ToUnixTimeMilliseconds();submitState='Sent';receiptState='Missing';casMutate=$false;concurrentObserve=$false}
    SaveConfig
}

NewScenario normal
$initial=ReadOwn;$intent=$initial.CorrectionIntent|ConvertTo-Json -Depth 32 -Compress
Check ($initial.Correction.state -ceq 'Requested' -and @((Calls)).Count -eq 0) 'registration has no network/admission'
$stale=$initial.Correction.revision
Deny { & $script:cli prepare-correction -Id 1 -Session ses_q2owner -ExpectedCorrection $initial.CorrectionIntent.correctionId -ExpectedHistoryCount $initial.History.Count -ExpectedRevision ('0'*64) } 'stale caller CAS'
foreach($state in 'Running','Unknown'){$script:config.nativeState=$state;SaveConfig;Deny {InvokeCorrection prepare-correction} "native $state denied"}
$script:config.nativeState='Idle';SaveConfig
OwnMutation {param($r) $r|Add-Member -Force NoteProperty ResumeDelivery ([pscustomobject]@{state='Unknown'})} {Deny {InvokeCorrection prepare-correction} 'old delivery remains guarded'}
OwnMutation {param($r) $r.Branch='main'} {Deny {InvokeCorrection prepare-correction} 'stored branch mismatch'}
& git -C $initial.Worktree -c branch.autoSetupMerge=false switch --no-track -q -c own-wrong-branch
if($LASTEXITCODE){throw 'Own fixture branch setup'}
try {Deny {InvokeCorrection prepare-correction} 'actual Git branch mismatch'} finally {& git -C $initial.Worktree switch -q $initial.Branch;if($LASTEXITCODE){throw 'Own fixture branch restore'}}
OwnMutation {param($r) $r|Add-Member -Force NoteProperty LockOperations @([pscustomobject]@{phase='Executing';requestId=('a'*32);sessionId='ses_q2owner';lockPath=(Join-Path $script:repo 'artifacts/build-test.lock')})} {Deny {InvokeCorrection prepare-correction} 'original operation unknown'}
foreach($n in 2..4){& $script:cli claim -Id $n -Session "ses_other$n" -Agent "pool-$($n-1)"|Out-Null}
Deny {InvokeCorrection prepare-correction} 'three active slot limit'
foreach($n in 2..4){& $script:cli wait -Id $n -Session "ses_other$n"|Out-Null}
InvokeCorrection prepare-correction|Out-Null
$prepared=ReadOwn;$request=$prepared.CorrectionDelivery.requestId;$eventCount=$prepared.History.Count
Check ($prepared.CorrectionDelivery.text.Contains("'$([IO.Path]::GetFullPath($script:repo))/AGENTS.md'") -and $prepared.CorrectionDelivery.text.Contains('QUEUE-UPDATE-01') -and $prepared.CorrectionDelivery.text.Contains('Это не новое разрешение; запреты конкретной задачи и guards сохраняются')) 'new correction payload points to canonical project approval with original limits'
Check ([IO.File]::ReadAllText("$script:repo/AGENTS.md").Contains('QUEUE-UPDATE-01')) 'canonical approval document is readable in owned fixture'
$originalPayload=$prepared.CorrectionDelivery.text;$originalFingerprint=$prepared.CorrectionDelivery.payloadFingerprint
Check ($prepared.Status -ceq 'active' -and $prepared.Correction.state -ceq 'Prepared' -and $null -eq $prepared.Block) 'valid machine admission published, current obsolete edge gone'
Check (($prepared.CorrectionIntent|ConvertTo-Json -Depth 32 -Compress) -ceq $intent) 'immutable intent preserved'
Check (@(Calls|Where-Object operation -ceq Submit).Count -eq 0) 'no POST until separate published delivery'
foreach($action in 'resume','prepare-resume','delivery','lock-state','observe-block','wait','block','finish','defer','cancel') { Deny { & $script:cli $action -Id 1 -Session ses_q2owner -Reason 'Own attempted legacy action' } "Prepared early $action guard" }
# Simulate exactly metadata-written / rename-not-yet-done on owned generated fixture.
[IO.File]::Move($prepared.File,$script:originalBlockedPath)
Check ((ReadOwn).Correction.state -ceq 'PublicationInterrupted') 'filename remains state authority in interrupted publication'
$templatePath="$script:repo/scripts/wish-correction-lifecycle.ps1"
$templateBytes=[IO.File]::ReadAllBytes($templatePath)
try {
    # OWNED copied source only: recovery must not regenerate an already published payload.
    $nextTemplate=[IO.File]::ReadAllText($templatePath).Replace('До установочных действий','Fixture changed instruction template')
    [IO.File]::WriteAllText($templatePath,$nextTemplate)
    InvokeCorrection prepare-correction|Out-Null
} finally { [IO.File]::WriteAllBytes($templatePath,$templateBytes) }
$recovered=ReadOwn
Check ($recovered.Status -ceq 'active' -and $recovered.CorrectionDelivery.requestId -ceq $request -and $recovered.History.Count -eq $eventCount) 'recover same GUID and same event without duplicate history'
Check ($recovered.CorrectionDelivery.text -ceq $originalPayload -and $recovered.CorrectionDelivery.payloadFingerprint -ceq $originalFingerprint) 'new instruction template never rewrites published payload or fingerprint on recovery'
$script:config.concurrentObserve=$true;SaveConfig
InvokeCorrection correction-delivery|Out-Null
$accepted=ReadOwn
Check ($accepted.Correction.state -ceq 'Sent' -and $accepted.CorrectionDelivery.receipt.proofSource -ceq 'PromptAck') 'validated exact Sent accepted'
Check (@(Calls|Where-Object operation -ceq Submit).Count -eq 1 -and @(Calls|Where-Object operation -ceq Receipt).Count -eq 1) 'concurrent caller only original GET, single POST winner'
InvokeCorrection correction-delivery|Out-Null
Check ((ReadOwn).Correction.state -ceq 'Sent' -and @(Calls|Where-Object operation -ceq Submit).Count -eq 1) 'Sent monotonic after receipt absence; zero repost'
& $script:cli wait -Id 1 -Session ses_q2owner|Out-Null
Check ((ReadOwn).Correction.state -ceq 'HandedOff' -and (ReadOwn).Status -ceq 'waiting') 'real owner wait creates handoff, not native activity'
& $script:cli resume -Id 1 -Session ses_q2owner|Out-Null
& $script:cli finish -Id 1 -Session ses_q2owner|Out-Null
Check ((ReadOwn).Status -ceq 'done') 'legal owner finish after accepted handoff'

NewScenario unknown
InvokeCorrection prepare-correction|Out-Null
$script:config.submitState='Unknown';SaveConfig
InvokeCorrection correction-delivery|Out-Null
$unknown=ReadOwn
Check ($unknown.Status -ceq 'active' -and $unknown.Correction.state -ceq 'Unknown') 'Unknown reserves active slot'
InvokeCorrection correction-delivery|Out-Null
Check ((ReadOwn).Correction.state -ceq 'Unknown' -and @(Calls|Where-Object operation -ceq Submit).Count -eq 1) 'missing receipt stays Unknown, pure observe only'
Deny {& $script:cli wait -Id 1 -Session ses_q2owner} 'Unknown cannot release through wait'
$bad=$script:registration.Clone();$bad.CorrectionId=[guid]::NewGuid();$bad.ExpectedCorrection=(ReadOwn).CorrectionIntent.correctionId;$bad.ExpectedHistoryCount=(ReadOwn).History.Count
Deny {& $script:cli @bad} 'Unknown cannot become replacement attempt'
# Original terminal receipt evidence remains available, but cannot start new work,
# mark a handoff, overwrite the receipt, or free this Unknown delivery's slot.
$row=ReadOwn;$data=[IO.File]::ReadAllText($row.File)|ConvertFrom-Json -DateKind String
$opId=[guid]::NewGuid().ToString('N');$lockPath=Join-Path $script:repo 'artifacts/build-test.lock'
New-Item -ItemType Directory "$lockPath.operations" -Force|Out-Null
$op=[pscustomobject]@{contract='workspace-operation-v1';requestId=$opId;sessionId='ses_q2owner';phase='Executing';exitCode=$null;lockPath=$lockPath;command='own inert original operation';processId=$PID;processStartedAt=(Get-Process -Id $PID).StartTime.ToUniversalTime().ToString('o');hostName=[Environment]::MachineName;parentRequestId=$null;createdAt=[DateTimeOffset]::UtcNow.ToString('o');updatedAt=[DateTimeOffset]::UtcNow.ToString('o')}
$data|Add-Member -Force NoteProperty LockOperations @($op)
[IO.File]::WriteAllText($row.File,($data|ConvertTo-Json -Depth 32))
$op.phase='Completed';$op.exitCode=0;$path=Join-Path "$lockPath.operations" "$opId.json"
[IO.File]::WriteAllText($path,($op|ConvertTo-Json -Depth 8));$receiptHash=(Get-FileHash $path).Hash
$held=[IO.File]::Open($path,'Open','ReadWrite','ReadWrite')
try {& $script:cli lock-state -Id 1 -Session ses_q2owner -OperationPath $path|Out-Null} finally {$held.Dispose()}
Check ((ReadOwn).Status -ceq 'active' -and (ReadOwn).Correction.state -ceq 'Unknown' -and (ReadOwn).LockOperations[0].phase -ceq 'Completed' -and (Get-FileHash $path).Hash -ceq $receiptHash) 'known original terminal evidence keeps standard guards and Unknown reservation; no receipt rewrite/handoff'

NewScenario notsent
InvokeCorrection prepare-correction|Out-Null
$script:config.submitState='NotSent';SaveConfig
InvokeCorrection correction-delivery|Out-Null
$closed=ReadOwn;$oldRequest=$closed.CorrectionDelivery.requestId;$oldId=$closed.CorrectionIntent.correctionId;$history=$closed.History.Count
Check ($closed.Status -ceq 'blocked' -and $closed.Correction.state -ceq 'ClosedNotSent' -and $null -eq $closed.Block) 'proven NotSent releases only as actual blocked with no obsolete current edge'
$activePath=$closed.File -replace '000001-blocked-','000001-active-'
[IO.File]::Move($closed.File,$activePath)
Check ((ReadOwn).Correction.state -ceq 'RollbackInterrupted') 'reverse rename interruption diagnosed'
$beforeCalls=@(Calls).Count
InvokeCorrection correction-delivery|Out-Null
$closed=ReadOwn
Check ($closed.Status -ceq 'blocked' -and $closed.History.Count -eq $history -and $closed.CorrectionDelivery.requestId -ceq $oldRequest -and @(Calls).Count -eq $beforeCalls) 'same rollback event/request completed without HTTP'
$archive=([pscustomobject]@{intent=$closed.CorrectionIntent;admission=$closed.CorrectionAdmission;delivery=$closed.CorrectionDelivery}|ConvertTo-Json -Depth 32 -Compress)
$new=$script:registration.Clone();$new.CorrectionId=[guid]::NewGuid();$new.ExpectedCorrection=$oldId;$new.ExpectedHistoryCount=$closed.History.Count;$new.ApprovalReference='new addressed own decision';$new.Reason='new own explicit decision after proven NotSent'
& $script:cli @new|Out-Null
$replaced=ReadOwn
Check ($replaced.Correction.state -ceq 'Requested' -and @($replaced.CorrectionAttempts).Count -eq 1 -and ($replaced.CorrectionAttempts[0]|ConvertTo-Json -Depth 32 -Compress) -ceq $archive -and $null -eq $replaced.Block) 'explicit replacement archives old attempt flat/immutable and keeps removed edge archived only'
InvokeCorrection prepare-correction|Out-Null
Check ((ReadOwn).CorrectionDelivery.requestId -cne $oldRequest) 'only new addressed attempt gets new request GUID'

NewScenario changedboundary
InvokeCorrection prepare-correction|Out-Null
$prepared=ReadOwn;$original=$prepared.CorrectionDelivery.requestId
[IO.File]::Move($prepared.File,$script:originalBlockedPath)
$script:config.idle='msg_newOwnedBoundary';SaveConfig
InvokeCorrection prepare-correction|Out-Null
Check ((ReadOwn).Correction.state -ceq 'ClosedLocalNotStarted' -and (ReadOwn).CorrectionDelivery.requestId -ceq $original -and @(Calls|Where-Object operation -ceq Submit).Count -eq 0) 'changed prepared boundary closes locally, never rebinds or submits'

NewScenario casmutation
$script:config.casMutate=$true;SaveConfig
$failed=$false;try {InvokeCorrection prepare-correction|Out-Null}catch{$failed=$true}
Check ($failed -and (ReadOwn).Status -ceq 'blocked' -and $null -eq (ReadOwn).CorrectionDelivery -and (ReadOwn).Description -like '*concurrent own writer') 'reload CAS refuses concurrent metadata without overwrite'

NewScenario sendingcrash
InvokeCorrection prepare-correction|Out-Null
# Owned inert crash state: durable Sending persisted, no transport submit executed.
$row=ReadOwn;$data=[IO.File]::ReadAllText($row.File)|ConvertFrom-Json -DateKind String
$data.CorrectionDelivery.state='Sending';$data.CorrectionDelivery|Add-Member NoteProperty sendingAt ([DateTimeOffset]::UtcNow.ToString('o'))
[IO.File]::WriteAllText($row.File,($data|ConvertTo-Json -Depth 32))
InvokeCorrection correction-delivery|Out-Null
Check ((ReadOwn).Correction.state -ceq 'Unknown' -and @(Calls|Where-Object operation -ceq Submit).Count -eq 0 -and @(Calls|Where-Object operation -ceq Receipt).Count -eq 1) 'crash after Sending before possible POST still GET-only, zero submit'

NewScenario slotrecovery
InvokeCorrection prepare-correction|Out-Null
$row=ReadOwn;$original=$row.CorrectionDelivery.requestId;$proposed=$row.CorrectionAdmission.initialProposedSlot;$history=$row.History.Count
[IO.File]::Move($row.File,$script:originalBlockedPath)
& $script:cli claim -Id 2 -Session ses_slotother -Agent pool-1|Out-Null
InvokeCorrection prepare-correction|Out-Null
$row=ReadOwn
Check ($row.Agent -ceq 'pool-2' -and $row.CorrectionAdmission.actualSlot -ceq 'pool-2' -and $row.CorrectionAdmission.initialProposedSlot -ceq $proposed -and $row.CorrectionDelivery.requestId -ceq $original -and $row.History.Count -eq $history) 'recovery selects current free interchangeable slot preserving proposed slot/event/GUID'

NewScenario issuedlimit
# Synthetic OWNED resource reservations model all 9 issued, with no executable command.
foreach($n in 7..10){& $script:cli add -Title "Own issued $n"|Out-Null}
foreach($n in 2..10){
    $row=& $script:cli list -Id $n;$data=[IO.File]::ReadAllText($row.File)|ConvertFrom-Json -DateKind String
    $data|Add-Member -Force NoteProperty Block ([pscustomobject]@{kind='build-test.lock'})
    [IO.File]::WriteAllText($row.File,($data|ConvertTo-Json -Depth 32))
    [IO.File]::Move($row.File,($row.File -replace ('{0:D6}-new-' -f $n),('{0:D6}-blocked-' -f $n)))
}
Deny {InvokeCorrection prepare-correction} 'nine issued reservation limit'
Check (@(Calls).Count -eq 0) 'issued limit checked before HTTP'

NewScenario expiredphase
$script:config|Add-Member NoteProperty expirePhase $true;SaveConfig
Deny {InvokeCorrection prepare-correction} 'expired phase rechecked after observation before admission'
Check ($null -eq (ReadOwn).CorrectionDelivery -and (ReadOwn).Status -ceq 'blocked') 'expired phase never publishes delivery or slot'

NewScenario concurrentcapacity
$script:config|Add-Member NoteProperty slotMutate $true;SaveConfig
Deny {InvokeCorrection prepare-correction} 'all current slot records reloaded after HTTP'
Check ($null -eq (ReadOwn).CorrectionDelivery -and @(& $script:cli list -Status active).Count -eq 3) 'no admission over concurrent capacity, other owned records retained'

NewScenario sessionunique
$other=& $script:cli list -Id 2;$bytes=[IO.File]::ReadAllBytes($other.File);$data=[IO.File]::ReadAllText($other.File)|ConvertFrom-Json -DateKind String
$data.Session='ses_q2owner';[IO.File]::WriteAllText($other.File,($data|ConvertTo-Json -Depth 32))
try {Deny {InvokeCorrection prepare-correction} 'original session uniqueness across all current records'} finally {[IO.File]::WriteAllBytes($other.File,$bytes)}

@{passed=$true;assertions=$script:checks;denials=$script:denials;scenarios=11;productionQueueTouched=$false;realHttpCalls=0;nativeCalls=0;transport='owned copied helper inert seam; actual owner locks/CAS/parser/Git unchanged'}|ConvertTo-Json|Set-Content "$Output/result.json" -Encoding utf8
Write-Host "PASS Q2 lifecycle: $script:checks assertions/$script:denials denials; eleven owned Git/queue scenarios; no real HTTP/native."
$global:LASTEXITCODE=0
