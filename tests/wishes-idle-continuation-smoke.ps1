#requires -Version 7.5
param([Parameter(Mandatory)][string]$Output)
$ErrorActionPreference='Stop'
if (!$env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
if (Test-Path $Output) { throw 'Fresh output required' }
New-Item -ItemType Directory $Output|Out-Null
$source=Split-Path $PSScriptRoot;$script:checks=0
function Check($Ok,[string]$Name) {
    $script:checks++
    [IO.File]::AppendAllText("$Output/assertions.jsonl",((@{passed=[bool]$Ok;name=$Name}|ConvertTo-Json -Compress)+"`n"))
    if (!$Ok) { throw "Idle continuation assertion: $Name" }
}
function G { & git -C $script:repo @args;if($LASTEXITCODE){throw "Own fixture Git: $args"} }
function ReadOwn { & $script:cli list -Id 1 }
function SaveConfig { $script:config|ConvertTo-Json -Depth 16|Set-Content "$script:repo/.agent-work/remote.json" -Encoding utf8 }
function Calls { if(Test-Path "$script:repo/.agent-work/calls.jsonl"){Get-Content "$script:repo/.agent-work/calls.jsonl"|ForEach-Object {$_|ConvertFrom-Json}} }
function ContinueOwn {
    $r=ReadOwn
    & $script:cli continue-idle -Id 1 -Session ses_idleowner -ExpectedRevision $r.HistoryContinuity.revision -ExpectedHistoryCount $r.History.Count
}
function Deny([scriptblock]$Work,[string]$Name) {
    $before=ReadOwn;$bytes=[IO.File]::ReadAllText($before.File);$failed=$false
    try { & $Work|Out-Null } catch { $failed=$true }
    Check $failed $Name
    Check ([IO.File]::ReadAllText((ReadOwn).File) -ceq $bytes) "$Name preserves original bytes"
}
function Mutate([scriptblock]$Change,[scriptblock]$Work) {
    $r=ReadOwn;$bytes=[IO.File]::ReadAllText($r.File);$data=$bytes|ConvertFrom-Json -DateKind String
    & $Change $data
    [IO.File]::WriteAllText($r.File,($data|ConvertTo-Json -Depth 32))
    try { & $Work } finally { [IO.File]::WriteAllText($r.File,$bytes) }
}
function NewScenario([string]$Name) {
    $script:repo=Join-Path $Output $Name;$script:cli=Join-Path $script:repo 'scripts/wishes.ps1'
    New-Item -ItemType Directory "$script:repo/scripts"|Out-Null
    foreach($f in 'wishes.ps1','workspace-lock.ps1','wish-lock-lifecycle.ps1','wish-pool-status.ps1','wish-pool-task.ps1','wish-correction-remote.ps1','wish-correction-lifecycle.ps1','wish-idle-continuation.ps1') { Copy-Item "$source/scripts/$f" "$script:repo/scripts/$f" }
    # Private transport in an OWNED copied package only. Production CLI has no URL,
    # Ready, message, fixture toggle or retry argument. Real locks/parser/CAS are used.
    Add-Content "$script:repo/scripts/wish-correction-remote.ps1" @'
function Invoke-WishCorrectionHttp($Phase,$Address,$Operation,$Delivery) {
    $base=Split-Path $PSScriptRoot
    $lease=Open-WorkspaceLockFile (Join-Path $base '.agent-work/wishes/registry.lock') None
    if (!$lease) { throw 'FixtureHttpUnderRegistryLock' };$lease.Dispose()
    $config=Get-Content -Raw (Join-Path $base '.agent-work/remote.json')|ConvertFrom-Json -DateKind String
    $file=@(Get-ChildItem (Join-Path $base '.agent-work/wishes') -Filter '000001-*.json')[0]
    $row=Get-Content -Raw $file.FullName|ConvertFrom-Json -DateKind String
    @{operation=$Operation;requestId=$Delivery.requestId;state=$(if($row.IdleContinuations){$row.IdleContinuations[-1].state}else{$null})}|ConvertTo-Json -Compress|Add-Content (Join-Path $base '.agent-work/calls.jsonl')
    $now=[DateTimeOffset]::UtcNow;$at=$now.AddMilliseconds(-10).ToString('o')
    switch -CaseSensitive ($Operation) {
        Projects { $body=@(@{id=$config.project;fullPath=$base}) }
        Lookup { $body=@{contract='external-chat-existing-link-v1';projectId=$Address.projectId;sessionId=$Address.originalSession;directory=$Address.originalWorktree;linkId=$config.link;observedAt=$at} }
        Link { $body=@{projectId=$Address.projectId;linkId=$Address.externalLinkId;observedAt=$at;session=@{sessionId=$Address.originalSession;directory=$Address.originalWorktree}} }
        Facts {
            if($config.casMutate){$row.Description+=' concurrent writer';[IO.File]::WriteAllText($file.FullName,($row|ConvertTo-Json -Depth 32))}
            $s=@{state='Observed';pending=$false;observedAt=$at;code='Observed'}
            $body=@{contract='external-chat-workturn-facts-v1';complete=$true;pending=@{contract='external-chat-pending-facts-v1';projectId=$Address.projectId;linkId=$Address.externalLinkId;sessionId=$Address.originalSession;confirmedDirectory=$Address.originalWorktree;nativeState=$config.native;startedAt=$now.AddMilliseconds(-20).ToString('o');finishedAt=$now.ToString('o');questions=$s.Clone();permissions=$s.Clone();queuedInput=$s.Clone();complete=$true;pending=$false;code='Observed'};terminal=@{state='Observed';code='Observed';latestIdleId=$config.idle;idleCreated=$now.AddSeconds(-10).ToUnixTimeMilliseconds();outcome='succeeded';precedingAssistantId='msg_assistantOwned';assistantCompleted=$now.AddSeconds(-11).ToUnixTimeMilliseconds();finish='stop';observedAt=$at}}
            if($config.pending){$body.pending[$config.pending].pending=$true;$body.pending.pending=$true}
        }
        default {
            if($Operation -ceq 'Submit') {
                if($row.IdleContinuations[-1].state -cne 'Sending'){throw 'FixturePostBeforeDurableSending'}
                if($config.concurrent){& (Join-Path $PSScriptRoot 'wishes.ps1') continuation-status -Id 1 -Session $Address.originalSession -RequestId $Delivery.requestId|Out-Null}
            }
            $state=if($Operation -ceq 'Receipt'){$config.receipt}else{$config.submit}
            if($state -ceq 'Missing'){throw 'FixtureLostResponseOr404'}
            $sent=$state -ceq 'Sent';$no=$state -ceq 'NotSent'
            $body=@{contract='external-chat-conditional-continuation-v1';projectId=$Address.projectId;linkId=$Address.externalLinkId;sessionId=$Address.originalSession;requestId=$Delivery.requestId;nativeMessageId=$Delivery.nativeMessageId;expectedIdleId=$Delivery.expectedIdleId;expectedAssistantId=$Delivery.expectedAssistantId;payloadFingerprint=$Delivery.payloadFingerprint;state=$state;code=$(if($sent){'ExactOriginalAccepted'}elseif($no){'ExpectedBoundaryNotClear'}else{'Recorded'});mayExecute=(!$no);observedAt=[DateTimeOffset]::UtcNow.ToString('o');proofSource=$(if($sent){'PromptAck'}else{'Journal'})}
        }
    }
    return [pscustomobject]@{bytes=[Text.Encoding]::UTF8.GetBytes((ConvertTo-Json -InputObject $body -Depth 16 -Compress))}
}
'@ -Encoding utf8
    G init -q -b main;G config user.name fixture;G config user.email fixture@example.invalid
    @('/.agent-work/','/artifacts/')|Set-Content "$script:repo/.gitignore";G add .;G commit -qm base
    & $script:cli add -Title 'Own idle fixture' -Description 'Report-only stop, no user question'|Out-Null
    & $script:cli claim -Id 1 -Session ses_idleowner -Agent pool-1|Out-Null
    $script:config=[pscustomobject]@{project=[guid]::NewGuid().ToString('D');link=[guid]::NewGuid().ToString('D');native='Idle';idle='msg_idleOwned';pending='';submit='Sent';receipt='Missing';casMutate=$false;concurrent=$false}
    SaveConfig
}
NewScenario normal
Check ((& $script:cli status -Json|ConvertFrom-Json).capabilities.idleContinuation -ceq 'wish-idle-continuation-v1') 'canonical capability'
Deny { & $script:cli continue-idle -Id 1 -Session ses_idleowner -ExpectedRevision ('0'*64) -ExpectedHistoryCount 2 } 'stale CAS'
foreach($p in 'questions','permissions','queuedInput') { $script:config.pending=$p;SaveConfig;Deny {ContinueOwn} "real $p pending" }
$script:config.pending=''
foreach($state in 'Running','Unknown') { $script:config.native=$state;SaveConfig;Deny {ContinueOwn} "native $state" }
$script:config.native='Idle';SaveConfig
Mutate {param($r) $r.Branch='main'} {Deny {ContinueOwn} 'stored branch changed'}
Mutate {param($r) $r|Add-Member -Force NoteProperty ResumeDelivery @{state='Unknown'}} {Deny {ContinueOwn} 'old Unknown delivery'}
Mutate {param($r) $r|Add-Member -Force NoteProperty WaitReturnState 'blocked'} {Deny {ContinueOwn} 'human question return'}
Mutate {param($r) $r|Add-Member -Force NoteProperty Block @{kind='wish-dependency';dependsOn=@(2)}} {Deny {ContinueOwn} 'dependency not bypassed'}
Mutate {param($r) $r|Add-Member -Force NoteProperty LockOperations @(@{phase='Executing';requestId=('a'*32)})} {Deny {ContinueOwn} 'live or Unknown command'}
Mutate {param($r) $r.Agent='pool-unknown'} {Deny {ContinueOwn} 'invalid executor slot'}
$before=ReadOwn;$history=$before.History|ConvertTo-Json -Depth 32 -Compress
$script:config.concurrent=$true;SaveConfig
$sent=ContinueOwn
Check ($sent.state -ceq 'Sent' -and @((Calls)|Where-Object operation -ceq Submit).Count -eq 1) 'one durable submit despite concurrent original receipt read'
$same=ContinueOwn
Check ($same.code -ceq 'BoundaryAlreadyHandled' -and @((Calls)|Where-Object operation -ceq Submit).Count -eq 1) 'same boundary never submitted twice'
$script:config.idle='msg_nextIdle';SaveConfig
Check ((ContinueOwn).code -ceq 'AwaitingOwnerProgress') 'own reminder final report does not self-nudge forever'
Check (((ReadOwn).History|ConvertTo-Json -Depth 32 -Compress) -ceq $history) 'original History preserved'
Check ((ReadOwn).Status -ceq 'active' -and (ReadOwn).Session -ceq 'ses_idleowner') 'original task/session/slot preserved'
Check ((ReadOwn).IdleContinuations[0].text.Contains('НЕ сообщение человека') -and (ReadOwn).IdleContinuations[0].text.Contains('question')) 'service text is not human approval and requires missing question'
Mutate {param($r) $r.IdleContinuations[0].text+=' changed'} {Deny {ContinueOwn} 'immutable journal payload corruption'}
& $script:cli wait -Id 1 -Session ses_idleowner|Out-Null
Deny {ContinueOwn} 'real waiting never resumed'

NewScenario unknown
$script:config.submit='Missing';SaveConfig
$unknown=ContinueOwn;$original=ReadOwn
Check ($unknown.state -ceq 'Unknown' -and $original.Status -ceq 'active') 'lost response preserves Unknown reservation'
foreach($a in 'wait','resume','block','finish','defer','cancel') {Deny { & $script:cli $a -Id 1 -Session ses_idleowner -Reason 'own guard fixture' } "Unknown fences $a"}
$again=ContinueOwn
Check ($again.state -ceq 'Unknown' -and $again.requestId -ceq $unknown.requestId -and @((Calls)|Where-Object operation -ceq Submit).Count -eq 1) 'Unknown only reads original receipt'
$script:config.receipt='Sent';SaveConfig
# Fresh process models plugin/server restart, using original ID, not another send.
$json=& pwsh -NoProfile -File $script:cli continuation-status -Id 1 -Session ses_idleowner -RequestId $unknown.requestId -Json
Check (!$LASTEXITCODE -and ($json|ConvertFrom-Json).state -ceq 'Sent') 'restart reconciliation observes original Sent'
Check (@((Calls)|Where-Object operation -ceq Submit).Count -eq 1 -and (ReadOwn).IdleContinuations.Count -eq 1) 'restart preserves one original request'

NewScenario notsent
$script:config.submit='NotSent';SaveConfig
Check ((ContinueOwn).state -ceq 'NotSent') 'explicit NotSent preserved'
$script:config.idle='msg_newAfterNotSent';SaveConfig
Check ((ContinueOwn).code -ceq 'AddressedDecisionRequired' -and @((Calls)|Where-Object operation -ceq Submit).Count -eq 1) 'NotSent is not automatic retry on new boundary'

NewScenario cas
$script:config.casMutate=$true;SaveConfig
$failed=$false;try {ContinueOwn|Out-Null}catch{$failed=$true}
Check ($failed -and @((Calls)|Where-Object operation -ceq Submit).Count -eq 0 -and !(ReadOwn).IdleContinuations) 'concurrent owner change before publication forbids sending'

NewScenario missinglink
$script:config.link=$null;SaveConfig
Deny {ContinueOwn} 'missing existing link never attaches or sends'
Check (@((Calls)|Where-Object operation -ceq Submit).Count -eq 0 -and !(ReadOwn).IdleContinuations) 'missing link leaves original task untouched'
foreach($stop in 'defer','cancel') {
    NewScenario $stop
    & $script:cli $stop -Id 1 -Session ses_idleowner -Reason 'Real explicit owner stop'|Out-Null
    Deny {ContinueOwn} "real $stop never resumed"
    Check (@(Calls).Count -eq 0) "$stop performs no remote continuation reads or writes"
}
@{passed=$true;assertions=$script:checks;scope='owned queue/transport fixtures; no real queue or native writes'}|ConvertTo-Json|Set-Content "$Output/result.json"
Get-Content "$Output/result.json"
