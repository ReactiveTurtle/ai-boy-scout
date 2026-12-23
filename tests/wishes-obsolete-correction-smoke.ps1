#requires -Version 7.5
$ErrorActionPreference='Stop'
if (!$env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
$source=Split-Path $PSScriptRoot
$proof=Join-Path $env:LOCALAPPDATA ('Temp/opencode/wishes-obsolete-correction-'+[guid]::NewGuid().ToString('N'))
$repo=Join-Path $proof 'repo';[void][IO.Directory]::CreateDirectory((Join-Path $repo 'scripts'))
foreach ($name in 'wishes.ps1','workspace-lock.ps1','wish-lock-lifecycle.ps1','wish-pool-status.ps1','wish-pool-task.ps1') { Copy-Item (Join-Path $source "scripts/$name") (Join-Path $repo "scripts/$name") }
$script:checks=0;$script:denials=0
function Check($ok,$message) {
    $script:checks++;[IO.File]::AppendAllText((Join-Path $proof 'assertions.jsonl'),(([ordered]@{number=$script:checks;passed=[bool]$ok;case=$message}|ConvertTo-Json -Compress)+"`n"))
    if (!$ok) { throw "$message; evidence $proof" }
}
function GitFixture { & git -C $repo @args; if ($LASTEXITCODE) { throw "Git fixture: $args" } }
GitFixture init -q -b main;GitFixture config user.name fixture;GitFixture config user.email fixture@example.invalid
@('/.agent-work/','/artifacts/')|Set-Content (Join-Path $repo '.gitignore');GitFixture add .;GitFixture commit -qm base
$cli=Join-Path $repo 'scripts/wishes.ps1'
foreach ($n in 1..3) { & $cli add -Title "Own correction fixture $n"|Out-Null }
$one=& $cli claim -Id 1 -Session ses_q1 -Agent pool-1
$blocked=& $cli block -Id 1 -Session ses_q1 -DependsOn 2 -Reason 'Original pending edge'
$parameters=@{Action='request-obsolete-correction';Id=1;Session='ses_q1';ExpectedBlock=$blocked.Block.id;ExpectedHistoryCount=$blocked.History.Count;ExpectedObsoleteDependency=2;CorrectionId=[guid]::NewGuid();ProjectId=[guid]::NewGuid();ExternalLinkId=[guid]::NewGuid();ApprovalReference='own fixture addressed decision (audit only)';Reason='Own addressed obsolete edge decision'}
function Deny([hashtable]$p,[string]$message,[string]$expectedPattern='') {
    $before=& $cli list -Id $p.Id;$bytes=[Convert]::ToBase64String([IO.File]::ReadAllBytes($before.File));$errorText=$null
    try { & $cli @p|Out-Null } catch { $errorText=$_.Exception.Message }
    Check ($null -ne $errorText) $message
    if ($expectedPattern) { Check ($errorText -match $expectedPattern) "Expected early guard diagnostic: $message ($errorText)" }
    $after=& $cli list -Id $p.Id
    Check ($after.File -ceq $before.File -and [Convert]::ToBase64String([IO.File]::ReadAllBytes($after.File)) -ceq $bytes) "Denial preserves metadata: $message"
    $script:denials++
}
function OwnMutation([scriptblock]$change,[scriptblock]$attempt) {
    $row=& $cli list -Id 1;$bytes=[IO.File]::ReadAllBytes($row.File);$data=[IO.File]::ReadAllText($row.File)|ConvertFrom-Json -DateKind String
    & $change $data;[IO.File]::WriteAllText($row.File,($data|ConvertTo-Json -Depth 32))
    try { & $attempt } finally { [IO.File]::WriteAllBytes($row.File,$bytes) }
}
foreach ($fault in 'ExpectedBlock','ExpectedHistoryCount','ExpectedObsoleteDependency','Session','CorrectionId','ProjectId','ExternalLinkId','ApprovalReference','Reason') {
    $bad=$parameters.Clone()
    switch ($fault) {
        ExpectedBlock {$bad.ExpectedBlock='0'*32}
        ExpectedHistoryCount {$bad.ExpectedHistoryCount=0}
        ExpectedObsoleteDependency {$bad.ExpectedObsoleteDependency=1}
        Session {$bad.Session='ses_foreign'}
        CorrectionId {$bad.CorrectionId=[guid]::Empty}
        ProjectId {$bad.ProjectId=[guid]::Empty}
        ExternalLinkId {$bad.ExternalLinkId='not-a-guid'}
        ApprovalReference {$bad.ApprovalReference=' '}
        Reason {$bad.Reason='x'*2001}
    }
    Deny $bad "Invalid request $fault"
}
$bad=$parameters.Clone();$bad.Remove('ExpectedHistoryCount');Deny $bad 'Missing CAS denied'
OwnMutation { param($r) $r.Block.dependsOn=@(2,3) } { Deny $parameters 'Additional dependency denied' }
OwnMutation { param($r) $r.Worktree=$repo } { Deny $parameters 'Foreign worktree denied' }
OwnMutation { param($r) $r.Branch='main' } { Deny $parameters 'Foreign branch denied' }
OwnMutation { param($r) $r.History[1].from='cancelled' } { Deny $parameters 'Inconsistent history denied' }
OwnMutation { param($r) $r|Add-Member -Force NoteProperty WaitReturnState 'blocked' } { Deny $parameters 'Unexpected question return denied' }
OwnMutation { param($r) $r.Block.dependsOn=@('2') } { Deny $parameters 'Invalid stored dependency type denied' }
foreach ($phase in 'Prepared','Sending','Unknown','unrecognized') {
    OwnMutation { param($r) $r|Add-Member -Force NoteProperty ResumeDelivery ([pscustomobject]@{state=$phase}) } { Deny $parameters "Original delivery $phase remains guarded" }
}
OwnMutation { param($r) $r|Add-Member -Force NoteProperty LockOperations @([pscustomobject]@{phase='Executing';sessionId='ses_q1';requestId=('a'*32);lockPath=(Join-Path $repo 'artifacts/build-test.lock')}) } { Deny $parameters 'Unknown original operation remains guarded' }
# Real original receipt bytes here are inert own terminal fixture data, never a shared/native operation.
$row=& $cli list -Id 1;$data=[IO.File]::ReadAllText($row.File)|ConvertFrom-Json -DateKind String
$oldId=[guid]::NewGuid().ToString('N');$receiptPath=Join-Path $proof 'original-receipt.json'
$old=[pscustomobject]@{contract='workspace-operation-v1';requestId=$oldId;sessionId='ses_q1';phase='Completed';exitCode=0;lockPath=(Join-Path $repo 'artifacts/build-test.lock');command='inert previous own fixture result'}
[IO.File]::WriteAllText($receiptPath,($old|ConvertTo-Json));$receiptBytes=[Convert]::ToBase64String([IO.File]::ReadAllBytes($receiptPath))
$data|Add-Member -Force NoteProperty LockOperations @($old)
$data|Add-Member -Force NoteProperty OperationReconciliations @()
$data|Add-Member -Force NoteProperty OperationResolutions @()
$data|Add-Member -Force NoteProperty ResumeDelivery ([pscustomobject]@{state='Sent';id='msg_original_fixture';blockId=[guid]::NewGuid().ToString('N')})
$data|Add-Member -Force NoteProperty NativeFixtureState 'Running' # Not a real native observation; Q1 performs no native reads.
[IO.File]::WriteAllText($row.File,($data|ConvertTo-Json -Depth 32))
$before=& $cli list -Id 1;$blockJson=$before.Block|ConvertTo-Json -Depth 32 -Compress;$historyJson=$before.History|ConvertTo-Json -Depth 32 -Compress
$response=& $cli @parameters
$after=& $cli list -Id 1
Check ($after.Status -ceq 'blocked' -and $after.File -ceq $before.File -and $response.admission.state -ceq 'Requested' -and !$response.admission.admitted -and $null -eq $response.admission.checkedAt) 'Registration stays blocked/Requested/not admitted'
Check ($after.History.Count -eq $before.History.Count+1 -and $after.History[-1].from -ceq 'blocked' -and $after.History[-1].to -ceq 'blocked' -and $after.History[-1].correctionRegistration.correctionId -ceq $parameters.CorrectionId.ToString('D')) 'Exactly one addressed no-status-change audit event'
Check (($after.Block|ConvertTo-Json -Depth 32 -Compress) -ceq $blockJson -and ($after.CorrectionIntent.archiveOriginalBlock|ConvertTo-Json -Depth 32 -Compress) -ceq $blockJson) 'Original full Block and archived copy retained'
Check ((@($after.History|Select-Object -First $before.History.Count)|ConvertTo-Json -Depth 32 -Compress) -ceq $historyJson) 'History prefix unchanged'
foreach ($field in 'Agent','Session','Worktree','Branch','Description','ResumeDelivery','LockOperations','OperationResolutions','OperationReconciliations','NativeFixtureState') { Check (($after.$field|ConvertTo-Json -Depth 32 -Compress) -ceq ($before.$field|ConvertTo-Json -Depth 32 -Compress)) "Registration preserves $field" }
Check (@(& $cli list -Status active).Count -eq 0 -and $null -eq $after.CorrectionDelivery) 'No active executor reservation or correction delivery'
$registeredBytes=[Convert]::ToBase64String([IO.File]::ReadAllBytes($after.File))
$replay=& $cli @parameters
Check (($replay.intent|ConvertTo-Json -Depth 32 -Compress) -ceq ($response.intent|ConvertTo-Json -Depth 32 -Compress) -and [Convert]::ToBase64String([IO.File]::ReadAllBytes($after.File)) -ceq $registeredBytes) 'Exact replay is immutable despite own History increment'
foreach ($field in 'Reason','CorrectionId','ExpectedHistoryCount','ApprovalReference') { $bad=$parameters.Clone();$bad[$field]=switch($field){Reason{'changed'} CorrectionId{[guid]::NewGuid()} ExpectedHistoryCount{$after.History.Count} ApprovalReference{'changed audit'}};Deny $bad "Changed same/new GUID payload refuses $field" }
foreach ($action in 'resume','prepare-resume','delivery','lock-state','observe-block','block','finish','claim','bind') { Deny @{Action=$action;Id=1;Session='ses_q1';ExpectedBlock=$after.Block.id;IdleMessage='msg_fixture';Reason='own attempt';DependsOn=@(2)} "Early Requested guard at $action" 'Correction Requested' }
foreach ($fault in 'admitted','state','binding','archive','event') {
    OwnMutation { param($r) switch($fault){admitted{$r.CorrectionAdmission.admitted='false'} state{$r.CorrectionAdmission.state='Ready'} binding{$r.CorrectionIntent.projectId=42} archive{$r.CorrectionIntent.archiveOriginalBlock.dependsOn=@(3)} event{$r.History[-1].correctionRegistration.correctionId=[guid]::NewGuid().ToString('D')}} } {
        Check ((& $cli list -Id 1).Correction.state -ceq 'Invalid') "Malformed $fault read projection is Invalid"
        Check ((& $cli check-block -Id 1).state -ceq 'Pending') "Malformed $fault does not hide original dependency read"
        Deny @{Action='resume';Id=1;Session='ses_q1'} "Malformed $fault fails closed"
    }
}
$waiting=& $cli wait -Id 1 -Session ses_q1
Check ($waiting.Status -ceq 'waiting' -and $waiting.WaitReturnState -ceq 'blocked' -and $waiting.CorrectionAdmission.state -ceq 'Requested') 'Human question preserves Requested and blocked return state'
$returned=& $cli resume -Id 1 -Session ses_q1
Check ($returned.Status -ceq 'blocked' -and !$returned.WaitReturnState -and $returned.CorrectionAdmission.state -ceq 'Requested') 'Question answer returns blocked, not active'
# Ordinary dependency integration may become Ready, but it does not admit a Requested correction.
& $cli claim -Id 2 -Session ses_q2 -Agent pool-2|Out-Null;& $cli finish -Id 2 -Session ses_q2|Out-Null
$readBytes=[Convert]::ToBase64String([IO.File]::ReadAllBytes($returned.File))
$view=& $cli status -Id 1 -Json|ConvertFrom-Json
Check ([Convert]::ToBase64String([IO.File]::ReadAllBytes($returned.File)) -ceq $readBytes) 'Status is read-only for intent/block/history'
Check ($view.contract -ceq 'wish-queue-status-v1' -and $view.capabilities.obsoleteCorrectionRegistration -ceq 'wish-obsolete-correction-registration-v1' -and $view.tasks[0].status -ceq 'blocked' -and $view.tasks[0].block.observation.state -ceq 'Ready' -and $view.tasks[0].correction.state -ceq 'Requested' -and !$view.tasks[0].correction.admitted -and $view.tasks[0].correction.nextAction -match 'Q2' -and $null -eq $view.tasks[0].correctionDelivery) 'Read projection separates original Ready dependency from not-admitted Requested intent'
Deny @{Action='resume';Id=1;Session='ses_q1';ExpectedBlock=$after.Block.id} 'Even Ready old dependency does not resume Requested'
$intentJson=$after.CorrectionIntent|ConvertTo-Json -Depth 32 -Compress
$closed=& $cli defer -Id 1 -Session ses_q1 -Reason 'Own explicit close/defer'
Check ($closed.Status -ceq 'deferred' -and $closed.CorrectionAdmission.state -ceq 'Closed' -and @($closed.History|Where-Object correctionClosure).Count -eq 1 -and ($closed.CorrectionIntent|ConvertTo-Json -Depth 32 -Compress) -ceq $intentJson) 'Explicit defer closes once, preserves immutable intent'
$again=& $cli defer -Id 1 -Session ses_q1 -Reason 'Own explicit close/defer'
Check ($again.History.Count -eq $closed.History.Count -and $again.CorrectionAdmission.closedAt -ceq $closed.CorrectionAdmission.closedAt) 'Repeated identical defer does not duplicate closure'
$active=& $cli resume -Id 1 -Session ses_q1 -ExpectedBlock $closed.Block.id
Check ($active.Status -ceq 'active' -and $active.CorrectionAdmission.state -ceq 'Closed') 'Historical closed intent does not permanently guard old resume'
$newBlock=& $cli block -Id 1 -Session ses_q1 -DependsOn 2 -Reason 'Own later normal block'
& $cli observe-block -Id 1 -Session ses_q1 -ExpectedBlock $newBlock.Block.id|Out-Null
Check (((& $cli list -Id 1).CorrectionIntent.archiveOriginalBlock|ConvertTo-Json -Depth 32 -Compress) -ceq $blockJson) 'Later ordinary block/observe cannot alias-mutate archive'
$three=& $cli claim -Id 3 -Session ses_q3 -Agent pool-3
$third=& $cli block -Id 3 -Session ses_q3 -DependsOn 2 -Reason 'Own cancel fixture'
$cancelParameters=$parameters.Clone();$cancelParameters.Id=3;$cancelParameters.Session='ses_q3';$cancelParameters.ExpectedBlock=$third.Block.id;$cancelParameters.ExpectedHistoryCount=$third.History.Count;$cancelParameters.CorrectionId=[guid]::NewGuid()
& $cli @cancelParameters|Out-Null;& $cli wait -Id 3 -Session ses_q3|Out-Null
$cancelled=& $cli cancel -Id 3 -Session ses_q3 -Reason 'Own explicit cancel from question'
Check ($cancelled.Status -ceq 'cancelled' -and $cancelled.CorrectionAdmission.state -ceq 'Closed' -and @($cancelled.History|Where-Object correctionClosure).Count -eq 1) 'Explicit cancel from question closes once without delivery'
Deny @{Action='cancel';Id=3;Session='ses_q3';Reason='Own explicit cancel from question'} 'Repeat cancelled transition preserves closure evidence'
Check ([Convert]::ToBase64String([IO.File]::ReadAllBytes($receiptPath)) -ceq $receiptBytes) 'Original receipt bytes unchanged'
@{passed=$true;assertions=$script:checks;denials=$script:denials;registrationOnly=$true;nativeCalls=0;productionQueueTouched=$false;admissionImplemented=$false;deliveryImplemented=$false}|ConvertTo-Json|Set-Content (Join-Path $proof 'result.json')
Write-Host "PASS obsolete correction Q1 ($script:checks assertions/$script:denials denials): $proof"
$global:LASTEXITCODE=0
