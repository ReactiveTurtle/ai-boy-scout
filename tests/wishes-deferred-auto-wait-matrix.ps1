#requires -Version 7.5
$ErrorActionPreference='Stop'
if (!$env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
$source=Split-Path $PSScriptRoot
$proof=Join-Path $env:LOCALAPPDATA ('Temp/opencode/queue-audit-20261221-a81c7e/deferred-auto-wait-independent-tests/matrix-'+[guid]::NewGuid().ToString('N'))
$repo=Join-Path $proof 'repo'
[void][IO.Directory]::CreateDirectory((Join-Path $repo 'scripts'))
foreach($name in @('wishes.ps1','workspace-lock.ps1','wish-lock-lifecycle.ps1','wish-pool-status.ps1','wish-pool-task.ps1','wish-pool.ps1','wish-pool-corrections.ps1')) { Copy-Item (Join-Path $source "scripts/$name") (Join-Path $repo "scripts/$name") }
$checks=0;$denials=[Collections.Generic.List[object]]::new()
function Check($ok,$message) { $script:checks++;if(!$ok){throw $message} }
function JsonValue($v) { ConvertTo-Json -InputObject $v -Depth 30 -Compress }
function GitFixture { & git -C $repo @args;if($LASTEXITCODE){throw "Fixture git failed: $args"} }
GitFixture init -q -b main
GitFixture config user.name fixture
GitFixture config user.email fixture@example.invalid
@('/.agent-work/','/artifacts/')|Set-Content (Join-Path $repo '.gitignore')
GitFixture add .
GitFixture commit -qm base
$cli=Join-Path $repo 'scripts/wishes.ps1';$pool=Join-Path $repo 'scripts/wish-pool.ps1'
foreach($n in 1..3){& $cli add -Title "Independent enrollment $n"|Out-Null}
$one=& $cli claim -Id 1 -Session ses_matrix -Agent pool-1
$two=& $cli claim -Id 2 -Session ses_old -Agent pool-2
$three=& $cli claim -Id 3 -Session ses_new -Agent pool-3
& $cli wait -Id 3 -Session ses_new|Out-Null
# Keep a genuine interrupted original operation throughout every combined flag test.
# No wrapper nesting: this child invokes only lifecycle helpers in its own repo.
$init=Join-Path $proof 'interrupt.ps1'
@"
. '$repo/scripts/workspace-lock.ps1'
. '$repo/scripts/wish-lock-lifecycle.ps1'
`$c=New-WorkspaceOperation '$repo' '$repo/artifacts/build-test.lock' 'ses_matrix' 'inert independent enrollment operation'
Update-WorkspaceOperation `$c Queued @{position=1;queuedCount=1} `$null
Update-WorkspaceOperation `$c Acquired `$null `$null
Update-WorkspaceOperation `$c Executing `$null `$null
[IO.File]::WriteAllText('$proof/request.txt',`$c.data.requestId)
[Environment]::Exit(17)
"@|Set-Content $init
$pi=[Diagnostics.ProcessStartInfo]::new('pwsh');$pi.UseShellExecute=$false
foreach($key in @('BOY_SCOUT_VERIFY_SESSION','BOY_SCOUT_LOCK_PARENT')){[void]$pi.Environment.Remove($key)}
foreach($arg in @('-NoProfile','-File',$init)){$pi.ArgumentList.Add($arg)}
$child=[Diagnostics.Process]::Start($pi)
try{$child.WaitForExit();Check ($child.ExitCode -eq 17) 'Original own interrupted process did not exit 17.'}finally{$child.Dispose()}
$request=[IO.File]::ReadAllText((Join-Path $proof 'request.txt'))
$receipt=Join-Path "$repo/artifacts/build-test.lock.operations" "$request.json"
$originalReceipt=[IO.File]::ReadAllBytes($receipt)
$view=& $cli inspect-operation -Id 1 -Session ses_matrix -RequestId $request
Check ($view.reasonCode -ceq 'LegacyScopeIncomplete') 'Original own interruption is not LegacyScopeIncomplete.'
& $cli resolve-interrupted -Id 1 -Session ses_matrix -RequestId $request -ExpectedRevision $view.revision -Reason 'Explicit isolated fixture decision only' -AcceptUnknownScope|Out-Null
. (Join-Path $repo 'scripts/workspace-lock.ps1')
. (Join-Path $repo 'scripts/wish-lock-lifecycle.ps1')
$complete=Join-Path $proof 'complete.ps1'
@"
. '$repo/scripts/workspace-lock.ps1'
. '$repo/scripts/wish-lock-lifecycle.ps1'
`$paths=@()
foreach(`$n in 1..9){
    `$c=New-WorkspaceOperation '$repo' '$repo/artifacts/build-test.lock' 'ses_matrix' "inert terminal fixture `$n"
    Update-WorkspaceOperation `$c Queued @{position=1;queuedCount=1} `$null
    Update-WorkspaceOperation `$c Acquired `$null `$null
    Update-WorkspaceOperation `$c Executing `$null `$null
    Close-WorkspaceOperation `$c `$(if(`$n -in @(2,3)){1}else{0})
    `$paths+=`$c.path
}
`$paths|ConvertTo-Json|Set-Content '$proof/terminal-paths.json'
"@|Set-Content $complete
$pi=[Diagnostics.ProcessStartInfo]::new('pwsh');$pi.UseShellExecute=$false
foreach($key in @('BOY_SCOUT_VERIFY_SESSION','BOY_SCOUT_LOCK_PARENT')){[void]$pi.Environment.Remove($key)}
foreach($arg in @('-NoProfile','-File',$complete)){$pi.ArgumentList.Add($arg)}
$child=[Diagnostics.Process]::Start($pi)
try{$child.WaitForExit();Check ($child.ExitCode -eq 0) 'Own terminal lifecycle child failed.'}finally{$child.Dispose()}
$terminalPaths=Get-Content (Join-Path $proof 'terminal-paths.json') -Raw|ConvertFrom-Json
$terminalPath=$terminalPaths[0];$terminalBytes=[IO.File]::ReadAllBytes($terminalPath)
$terminalSnapshots=@($terminalPaths|ForEach-Object {@{path=$_;bytes=[IO.File]::ReadAllBytes($_)}})
$legacyTerminal=& $cli inspect-operation -Id 1 -Session ses_matrix -RequestId ([IO.Path]::GetFileNameWithoutExtension($terminalPath))
Check ($legacyTerminal.executionState -ceq 'Unknown' -and $legacyTerminal.reasonCode -ceq 'UnknownEvidenceUnavailable' -and $legacyTerminal.scope[0].lease -ceq 'Free') 'Representative terminal legacy fixture shape not reproduced.'
$old=& $cli block -Id 1 -Session ses_matrix -DependsOn 2 -Reason 'Previous dependency'
$deferred=& $cli defer -Id 1 -Session ses_matrix -Reason 'Human postponed own fixture'
Check ($deferred.History[0].dependsOn.Count -eq 1 -and $null -eq $deferred.History[0].dependsOn[0]) 'Canonical initial [null] dependency history shape changed.'
function Params {
    $r=& $cli list -Id 1
    @{Action='block';Id=1;Session='ses_matrix';EnrollDeferredForAutoResume=$true;ExpectedBlock=$r.Block.id;ExpectedHistoryCount=$r.History.Count;DependsOn=@(3);Reason='Addressed fixture decision to auto-wait'}
}
function Deny([hashtable]$p,[string]$label,[switch]$ReceiptUnavailable){
    $r=& $cli list -Id 1;$bytes=[IO.File]::ReadAllBytes($r.File)
    $receiptBytes=if(!$ReceiptUnavailable){@([IO.File]::ReadAllBytes($receipt),[IO.File]::ReadAllBytes($terminalPath))}else{$null}
    $errorText=$null
    try{& $cli @p|Out-Null}catch{$errorText=$_.Exception.Message}
    Check ($null -ne $errorText) "Expected refusal: $label"
    $fresh=& $cli list -Id 1
    Check ($fresh.File -ceq $r.File -and [Convert]::ToBase64String($bytes) -ceq [Convert]::ToBase64String([IO.File]::ReadAllBytes($fresh.File))) "Refusal changed metadata: $label"
    if(!$ReceiptUnavailable){
        Check ([Convert]::ToBase64String($receiptBytes[0]) -ceq [Convert]::ToBase64String([IO.File]::ReadAllBytes($receipt))) "Refusal changed original interrupted receipt: $label"
        Check ([Convert]::ToBase64String($receiptBytes[1]) -ceq [Convert]::ToBase64String([IO.File]::ReadAllBytes($terminalPath))) "Refusal changed original terminal receipt: $label"
    }
    $denials.Add(@{label=$label;error=$errorText})
}
function Corrupt([scriptblock]$change,[scriptblock]$attempt){
    $r=& $cli list -Id 1;$bytes=[IO.File]::ReadAllBytes($r.File)
    $copy=[IO.File]::ReadAllText($r.File)|ConvertFrom-Json -DateKind String
    & $change $copy
    [IO.File]::WriteAllText($r.File,(JsonValue $copy))
    try{& $attempt}finally{[IO.File]::WriteAllBytes($r.File,$bytes)}
}
Deny (Params) 'old dependency Pending with genuine continuous CLI history'
& git -C $two.Worktree commit --allow-empty -qm old-dependency
Check ($LASTEXITCODE -eq 0) 'Old dependency commit failed.'
& $cli finish -Id 2 -Session ses_old|Out-Null
Check ((& $cli check-block -Id 1).state -ceq 'Ready') 'Old dependency not Ready after real finish.'
# Create a historical Sent delivery by supported CLI only, then defer again.
& $cli resume -Id 1 -Session ses_matrix -ExpectedBlock $old.Block.id|Out-Null
$ready=& $cli block -Id 1 -Session ses_matrix -DependsOn 2 -Reason 'Previous dependency'
$prepared=& $cli prepare-resume -Id 1 -Session ses_matrix -ExpectedBlock $ready.Block.id -IdleMessage msg_history
& $cli delivery -Id 1 -Session ses_matrix -ExpectedBlock $ready.Block.id -DeliveryState Sending|Out-Null
& $cli delivery -Id 1 -Session ses_matrix -ExpectedBlock $ready.Block.id -DeliveryState Sent|Out-Null
$deferred=& $cli defer -Id 1 -Session ses_matrix -Reason 'Human postponed own fixture'
$p=Params
# Authentic terminal legacy receipts above deliberately have Unknown historical
# process scope. Enrollment must accept those without requiring quiescence, but
# reject a readable same-phase receipt that cannot prove original identity/result.
$terminalCases=@(
    @{name='incomplete-valid-json';path=$terminalPath;change={param($r) [pscustomobject]@{phase='Completed'}}}
    @{name='foreign-contract';path=$terminalPath;change={param($r)$r.contract='foreign-v1';$r}}
    @{name='foreign-requestId';path=$terminalPath;change={param($r)$r.requestId=('f'*32);$r}}
    @{name='foreign-sessionId';path=$terminalPath;change={param($r)$r.sessionId='ses_foreign';$r}}
    @{name='foreign-command';path=$terminalPath;change={param($r)$r.command='another inert command';$r}}
    @{name='foreign-parentRequestId';path=$terminalPath;change={param($r)$r.parentRequestId=('e'*32);$r}}
    @{name='foreign-lockPath';path=$terminalPath;change={param($r)$r.lockPath=Join-Path $proof 'foreign/build-test.lock';$r}}
    @{name='foreign-processId';path=$terminalPath;change={param($r)$r.processId=2000000000;$r}}
    @{name='foreign-processStartedAt';path=$terminalPath;change={param($r)$r.processStartedAt=[DateTimeOffset]::Parse($r.processStartedAt).AddSeconds(-1).ToString('o');$r}}
    @{name='foreign-hostName';path=$terminalPath;change={param($r)$r.hostName='foreign-fixture-host';$r}}
    @{name='foreign-createdAt';path=$terminalPath;change={param($r)$r.createdAt=[DateTimeOffset]::Parse($r.createdAt).AddSeconds(-1).ToString('o');$r}}
    @{name='completed-exit-missing';path=$terminalPath;change={param($r)$r.PSObject.Properties.Remove('exitCode');$r}}
    @{name='completed-exit-string';path=$terminalPath;change={param($r)$r.exitCode='0';$r}}
    @{name='completed-exit-fractional';path=$terminalPath;change={param($r)$r.exitCode=0.5;$r}}
    @{name='completed-exit-nonzero';path=$terminalPath;change={param($r)$r.exitCode=1;$r}}
    @{name='failed-exit-missing';path=$terminalPaths[1];change={param($r)$r.PSObject.Properties.Remove('exitCode');$r}}
    @{name='failed-exit-string';path=$terminalPaths[1];change={param($r)$r.exitCode='1';$r}}
    @{name='failed-exit-zero';path=$terminalPaths[1];change={param($r)$r.exitCode=0;$r}}
    @{name='failed-exit-mismatched';path=$terminalPaths[1];change={param($r)$r.exitCode=128;$r}}
)
foreach($case in $terminalCases){
    $savedReceipt=[IO.File]::ReadAllBytes($case.path)
    $row=& $cli list -Id 1;$savedMetadata=[IO.File]::ReadAllBytes($row.File)
    $damaged=& $case.change ([IO.File]::ReadAllText($case.path)|ConvertFrom-Json -DateKind String)
    [IO.File]::WriteAllText($case.path,(JsonValue $damaged))
    $damagedBytes=[IO.File]::ReadAllBytes($case.path)
    try{
        $errorText=$null
        try{& $cli @p|Out-Null}catch{$errorText=$_.Exception.Message}
        $actual=& $cli list -Id 1
        $unchanged=$actual.File -ceq $row.File -and [Convert]::ToBase64String([IO.File]::ReadAllBytes($actual.File)) -ceq [Convert]::ToBase64String($savedMetadata)
        @{case=$case.name;expected='refused, metadata and original receipts unchanged';refused=($null -ne $errorText);error=$errorText;metadataUnchanged=$unchanged;beforeFile=$row.File;afterFile=$actual.File;beforeStatus=$row.Status;afterStatus=$actual.Status;beforeHistoryCount=$row.History.Count;afterHistoryCount=$actual.History.Count;receiptPath=$case.path;damagedReceipt=$damaged;parameters=$p}|ConvertTo-Json -Depth 15|Set-Content (Join-Path $proof ("terminal-case-"+$case.name+'.json'))
        Check $unchanged "Terminal receipt $($case.name) changed task metadata: expected deferred unchanged, actual $($actual.Status)."
        Check ($null -ne $errorText) "Terminal receipt $($case.name) was accepted without original identity/result proof."
        Check ([Convert]::ToBase64String([IO.File]::ReadAllBytes($case.path)) -ceq [Convert]::ToBase64String($damagedBytes)) "Terminal receipt $($case.name) was rewritten on refusal."
    }finally{[IO.File]::WriteAllBytes($case.path,$savedReceipt)}
}
foreach($action in @('list','status','defer','resume','prepare-resume','delivery','finish','observe-block')){$bad=$p.Clone();$bad.Action=$action;Deny $bad "flag on wrong action $action"}
$bad=$p.Clone();$bad.Remove('EnrollDeferredForAutoResume');$bad.Remove('ExpectedHistoryCount');Deny $bad 'generic block still rejects deferred'
$bad=$p.Clone();$bad.Remove('EnrollDeferredForAutoResume');Deny $bad 'count without flag'
foreach($value in @(-1,0,($p.ExpectedHistoryCount-1),'not-an-integer',$null)){$bad=$p.Clone();$bad.ExpectedHistoryCount=$value;Deny $bad "count invalid/stale: $value"}
$bad=$p.Clone();$bad.Remove('ExpectedHistoryCount');Deny $bad 'count missing is not zero'
foreach($field in @('ExpectedBlock','Session')){$bad=$p.Clone();$bad[$field]='stale';Deny $bad "wrong $field"}
foreach($deps in @(@(2),@(1),@(999))){$bad=$p.Clone();$bad.DependsOn=$deps;Deny $bad "new Ready/self/missing: $deps"}
GitFixture branch -m main temporarily-unavailable-main
try{Deny $p 'old dependency Unknown on unavailable main'}finally{GitFixture branch -m temporarily-unavailable-main main}
# All following edits are explicitly negative corruptions of this own queue only.
foreach($fault in @('missing-history','scalar-history','missing-field','timestamp-type','timestamp-invalid','timestamp-reversed','timestamp-future','chain','last-reason','last-session','last-block','last-deps','last-kind','wait-return','resource-block','worktree','branch','unknown-operation','foreign-operation','operation-path','phase','resolution-missing')){
    Corrupt {
        param($r)
        switch($fault){
            missing-history {$r.PSObject.Properties.Remove('History')}
            scalar-history {$r.History=$r.History[-1]}
            missing-field {$r.History[0].PSObject.Properties.Remove('reason')}
            timestamp-type {$r.History[0].at=17}
            timestamp-invalid {$r.History[0].at='bad-date'}
            timestamp-reversed {$r.History[-1].at='2000-01-01T00:00:00Z'}
            timestamp-future {$r.History[-1].at=[DateTimeOffset]::UtcNow.AddDays(1).ToString('o')}
            chain {$r.History[1].from='cancelled'}
            last-reason {$r.History[-1].reason='not the current reason'}
            last-session {$r.History[-1].session='ses_other'}
            last-block {$r.History[-1].blockId='stale'}
            last-deps {$r.History[-1].dependsOn=@(3)}
            last-kind {$r.History[-1].blockKind='build-test.lock'}
            wait-return {$r|Add-Member -Force NoteProperty WaitReturnState 'blocked'}
            resource-block {$r.Block.kind='build-test.lock'}
            worktree {$r.Worktree=$repo}
            branch {$r.Branch='main'}
            unknown-operation {$r.LockOperations[0].requestId=('a'*32)}
            foreign-operation {$r.LockOperations[0].sessionId='ses_foreign'}
            operation-path {$r.LockOperations[0].lockPath=Join-Path $proof 'foreign/build-test.lock'}
            phase {$r.LockOperations[0].phase='unrecognized'}
            resolution-missing {$r.PSObject.Properties.Remove('OperationResolutions')}
        }
    } {Deny $p $fault}
}
foreach($state in @('Prepared','Sending','Unknown','unrecognized','')){Corrupt {param($r)$r.ResumeDelivery.state=$state} {Deny $p "delivery $state"}}
foreach($field in @('id','blockId')){
    Corrupt {param($r)$r.ResumeDelivery.PSObject.Properties.Remove($field)} {Deny $p "malformed historical Sent delivery missing $field"}
}
foreach($phase in @('Created','Queued','Acquired','Delegating','Completed','Failed')){
    Corrupt {
        param($r)
        ($r.LockOperations|Where-Object requestId -CEQ $request).phase=$phase
        # A known earlier phase may legitimately trail its receipt. Refusal here
        # requires absent proof, NOT a false assertion that valid resolution fails.
        if($phase -in @('Created','Queued','Acquired','Delegating')){$r.PSObject.Properties.Remove('OperationResolutions')}
    } {Deny $p "nonterminal without fresh proof / terminal mismatch $phase"}
}
& git -C $one.Worktree checkout --detach -q
Check ($LASTEXITCODE -eq 0) 'Own detach failed.'
try{Deny $p 'actual Git branch mismatch despite valid resolution'}finally{& git -C $one.Worktree checkout -q $one.Branch;Check ($LASTEXITCODE -eq 0) 'Own branch restoration failed.'}
foreach($mode in @('held','read-denied','corrupt','missing')){
    $h=$null
    try{
        if($mode -eq 'held'){$h=[IO.File]::Open($receipt,'Open','ReadWrite','Read')}
        if($mode -eq 'read-denied'){$h=[IO.File]::Open($receipt,'Open','ReadWrite','None')}
        if($mode -eq 'corrupt'){'{bad-json'|Set-Content $receipt}
        if($mode -eq 'missing'){Move-Item $receipt "$receipt.saved"}
        Deny $p "original receipt $mode" -ReceiptUnavailable:($mode -in @('held','read-denied','missing'))
    }finally{if($h){$h.Dispose()};if($mode -eq 'missing'){Move-Item "$receipt.saved" $receipt};if($mode -eq 'corrupt'){[IO.File]::WriteAllBytes($receipt,$originalReceipt)}}
    Check ([Convert]::ToBase64String([IO.File]::ReadAllBytes($receipt)) -ceq [Convert]::ToBase64String($originalReceipt)) "Original receipt changed after $mode refusal."
}
# Test the NEW enrollment lease/read gate using an actual Completed operation;
# AssertWishTransition cannot reject this terminal operation in its older loop.
foreach($mode in @('held','read-denied','corrupt','missing')){
    $h=$null
    try{
        if($mode -eq 'held'){$h=[IO.File]::Open($terminalPath,'Open','ReadWrite','Read')}
        if($mode -eq 'read-denied'){$h=[IO.File]::Open($terminalPath,'Open','ReadWrite','None')}
        if($mode -eq 'corrupt'){'{bad-json'|Set-Content $terminalPath}
        if($mode -eq 'missing'){Move-Item $terminalPath "$terminalPath.saved"}
        Deny $p "terminal resource $mode" -ReceiptUnavailable:($mode -in @('held','read-denied','missing'))
    }finally{if($h){$h.Dispose()};if($mode -eq 'missing'){Move-Item "$terminalPath.saved" $terminalPath};if($mode -eq 'corrupt'){[IO.File]::WriteAllBytes($terminalPath,$terminalBytes)}}
    Check ([Convert]::ToBase64String([IO.File]::ReadAllBytes($terminalPath)) -ceq [Convert]::ToBase64String($terminalBytes)) "Original terminal receipt changed after $mode refusal."
}
$dep=& $cli list -Id 3;$depBytes=[IO.File]::ReadAllBytes($dep.File)
foreach($fault in @('cycle','cancelled','review')){
    $r=[IO.File]::ReadAllText($dep.File)|ConvertFrom-Json -DateKind String
    $file=$dep.File
    try{
        if($fault -eq 'cycle'){$r|Add-Member -Force NoteProperty Block ([pscustomobject]@{dependsOn=@(1)});$file=$file.Replace('-waiting-','-blocked-')}
        else{$file=$file.Replace('-waiting-',"-$fault-")}
        Move-Item $dep.File $file;[IO.File]::WriteAllText($file,(JsonValue $r))
        Deny $p "new dependency Unknown/$fault"
    }finally{[IO.File]::WriteAllBytes($file,$depBytes);Move-Item $file $dep.File}
}
& $cli defer -Id 1 -Session ses_matrix -Reason 'Later decision'|Out-Null
Deny $p 'old count after later defer'
& $cli defer -Id 1 -Session ses_matrix -Reason 'Human postponed own fixture'|Out-Null
Deny $p 'old count after reverted reason'
$p=Params;$before=& $cli list -Id 1
'сохранённая незавершённая работа'|Set-Content (Join-Path $one.Worktree 'unfinished.txt')
$enrolled=& $cli @p
Check ($enrolled.Status -ceq 'blocked' -and $enrolled.History.Count -eq $before.History.Count+1 -and $enrolled.Block.id -cne $before.Block.id) 'Enrollment did not directly append one blocked event.'
Check ((JsonValue @($enrolled.History|Select-Object -First $before.History.Count)) -ceq (JsonValue @($before.History))) 'Enrollment changed history prefix.'
Check ((JsonValue $enrolled.History[-1].deferredEnrollment.previousBlock) -ceq (JsonValue $before.Block)) 'Nested previousBlock lost fields in SaveWish roundtrip.'
foreach($field in @('Agent','Session','Worktree','Branch','LockOperations','OperationResolutions','OperationReconciliations','ResumeDelivery')){Check ((JsonValue $enrolled.$field) -ceq (JsonValue $before.$field)) "Enrollment changed $field"}
Check ($enrolled.History[-1].from -ceq 'deferred' -and $enrolled.History[-1].to -ceq 'blocked' -and $enrolled.ResumeDelivery.id -ceq $prepared.ResumeDelivery.id) 'Intermediate admission or historical Sent delivery loss.'
Deny $p 'old CAS replay'
$freshJson=& pwsh -NoProfile -File $cli list -Id 1 -Json
Check ($LASTEXITCODE -eq 0) 'Fresh process JSON read failed.'
$fresh=($freshJson|ConvertFrom-Json -DateKind String)[0]
Check ((JsonValue $fresh.History) -ceq (JsonValue $enrolled.History)) 'Persisted nested enrollment History lost data.'
# Real dispatcher selection/delivery; only its transport is mocked. No provider calls.
$calls=[Collections.Generic.List[object]]::new();$receipts=@{};$nativeMode='normal';$transport=@{busy=$false}
function opencode($verb,$method,$route,$flag,$body){
    $global:LASTEXITCODE=0;$sid=$route.Split('/')[3];$data=$null
    if($method -eq 'post'){
        if($route -ne '/api/session/ses_matrix/prompt'){throw "Unexpected create/foreign POST: $route"}
        $payload=$body|ConvertFrom-Json;$calls.Add($payload);$data=@{id=$payload.id;sessionID=$sid;type='user'};$receipts[$payload.id]=$data;$transport.busy=$true
    }elseif($route -eq '/api/session/active'){$data=if($nativeMode -eq 'unknown'){$null}elseif($transport.busy){@{ses_matrix=$true}}else{@{}}}
    elseif($route -eq '/api/session/ses_matrix'){$data=@{id=$(if($nativeMode -eq 'identity'){'ses_wrong'}else{'ses_matrix'});location=@{directory=$one.Worktree};time=@{idle=100;busy=1}}}
    elseif($route -match '/message/(msg_.*)$'){$data=$receipts[$Matches[1]]}
    elseif($route -match '/(form|permission|inbox)$'){$data=@()}
    elseif($route.Contains('/message?')){$data=@(@{id='msg_original_idle';type='idle';outcome='succeeded'})}
    else{throw "Unexpected fixture transport: $method $route"}
    @{data=$data}|ConvertTo-Json -Depth 10 -Compress
}
& $pool -Once|Out-Null
Check ($calls.Count -eq 0 -and (& $cli list -Id 1).Status -ceq 'blocked') 'Pending enrollment admitted or delivered.'
& $cli resume -Id 3 -Session ses_new|Out-Null
& git -C $three.Worktree merge --ff-only main|Out-Null;Check ($LASTEXITCODE -eq 0) 'New dependency main merge failed.'
& git -C $three.Worktree commit --allow-empty -qm new-dependency;Check ($LASTEXITCODE -eq 0) 'New dependency commit failed.'
& $cli finish -Id 3 -Session ses_new|Out-Null
Check ((& $cli check-block -Id 1).state -ceq 'Ready') 'New dependency finish did not become Ready.'
foreach($nativeMode in @('unknown','identity')){
    $errorText=$null;try{& $pool -Once|Out-Null}catch{$errorText=$_.Exception.Message}
    Check ($errorText -and $calls.Count -eq 0 -and (& $cli list -Id 1).Status -ceq 'blocked') "Native $nativeMode bypassed enrollment block."
}
$nativeMode='normal'
& $pool -Once|Out-Null
& $pool -Once|Out-Null
& $pool -Once|Out-Null
$continued=& $cli list -Id 1
Check ($calls.Count -eq 1 -and $continued.Status -ceq 'active' -and $continued.ResumeDelivery.state -ceq 'Sent' -and $calls[0].id -ceq $continued.ResumeDelivery.id -and $continued.Session -ceq $one.Session -and $continued.Worktree -ceq $one.Worktree) 'Enrolled original session did not continue exactly once.'
Check ((Test-Path (Join-Path $one.Worktree 'unfinished.txt')) -and (JsonValue $continued.LockOperations) -ceq (JsonValue $before.LockOperations)) 'Continuation lost dirty work or original operations.'
Check ([Convert]::ToBase64String([IO.File]::ReadAllBytes($receipt)) -ceq [Convert]::ToBase64String($originalReceipt)) 'Original interrupted receipt changed.'
Check ([Convert]::ToBase64String([IO.File]::ReadAllBytes($terminalPath)) -ceq [Convert]::ToBase64String($terminalBytes)) 'Original terminal receipt changed.'
foreach($saved in $terminalSnapshots){Check ([Convert]::ToBase64String([IO.File]::ReadAllBytes($saved.path)) -ceq [Convert]::ToBase64String($saved.bytes)) 'One of nine terminal legacy receipts changed.'}
# A second legitimate CLI history path retains historical NotSent, then exercises
# persisted quiescence. ONLY receipt/process evidence is synthetic (old boot);
# History is never seeded/normalized and original operations are never dropped.
$b=& $cli block -Id 1 -Session ses_matrix -DependsOn 3 -Reason 'Second old dependency'
& $cli prepare-resume -Id 1 -Session ses_matrix -ExpectedBlock $b.Block.id -IdleMessage msg_not_sent_history|Out-Null
& $cli delivery -Id 1 -Session ses_matrix -ExpectedBlock $b.Block.id -DeliveryState NotSent|Out-Null
& $cli defer -Id 1 -Session ses_matrix -Reason 'Second addressed postponement'|Out-Null
& $cli add -Title 'Second pending dependency'|Out-Null
$qp=Params;$qp.DependsOn=@(4)
$r=& $cli list -Id 1
$snapshot=Get-WorkspaceReconciliationSystemSnapshot
Check ($snapshot.state -ceq 'Known') 'Cannot build bounded quiescence fixture without OS evidence.'
$oldBoot=[DateTimeOffset]::Parse($snapshot.bootAt).AddDays(-1)
$op=$r.LockOperations|Where-Object requestId -CEQ $request
$op.processId=2000000000;$op.processStartedAt=$oldBoot.ToString('o');$op.createdAt=$oldBoot.AddSeconds(1).ToString('o');$op.updatedAt=$oldBoot.AddSeconds(2).ToString('o')
[IO.File]::WriteAllText($receipt,(JsonValue $op))
[IO.File]::WriteAllText($r.File,(JsonValue ($r|Select-Object * -ExcludeProperty File,Status)))
$syntheticReceipt=[IO.File]::ReadAllBytes($receipt)
Deny $qp 'synthetic quiescence not persisted; stale original resolution not enough'
$q=& $cli inspect-operation -Id 1 -Session ses_matrix -RequestId $request
Check ($q.transitionEligible -and $q.outcome -ceq 'Unknown') 'Old boot fixture did not prove quiescence.'
& $cli reconcile-operation -Id 1 -Session ses_matrix -RequestId $request -ExpectedRevision $q.revision|Out-Null
$qBefore=& $cli list -Id 1
$qAfter=& $cli @qp
Check ($qAfter.Status -ceq 'blocked' -and $qAfter.ResumeDelivery.state -ceq 'NotSent' -and $qAfter.History.Count -eq $qBefore.History.Count+1) 'Persisted quiescence/NotSent enrollment rejected or lost state.'
foreach($field in @('LockOperations','OperationResolutions','OperationReconciliations','ResumeDelivery')){Check ((JsonValue $qAfter.$field) -ceq (JsonValue $qBefore.$field)) "Quiescence enrollment changed $field"}
Check ((JsonValue $qAfter.History[-1].deferredEnrollment.previousBlock) -ceq (JsonValue $qBefore.Block)) 'Second nested enrollment lost old Block.'
Check ([Convert]::ToBase64String([IO.File]::ReadAllBytes($receipt)) -ceq [Convert]::ToBase64String($syntheticReceipt)) 'Synthetic original receipt changed by enrollment.'
@{passed=$true;assertions=$checks;denialCount=$denials.Count;denials=$denials.ToArray();postCount=$calls.Count;realDispatcherEntry=$true;realDependencyCommits=$true;historicalSentPreserved=$true;originalOwnerResolutionRetained=$true;terminalLegacyOperations=9;initialCanonicalNullHistory=$true;processRestartDispatcher=$false;productionQueueTouched=$false;persistedQuiescenceCombinedFlag=$true;historicalNotSentCombinedFlag=$true;actualReboot=$false}|ConvertTo-Json -Depth 12|Set-Content (Join-Path $proof 'result.json')
$global:LASTEXITCODE=0
Write-Host "PASS independent enrollment matrix ($checks assertions; $($denials.Count) denials): $proof"
