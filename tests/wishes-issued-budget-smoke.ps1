#requires -Version 7.5
$ErrorActionPreference='Stop'
if (!$env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
$source=Split-Path $PSScriptRoot
$proof=Join-Path $source ('artifacts/wishes-issued-proof/'+[guid]::NewGuid().ToString('N'))
$repo=Join-Path $proof 'repo'
[void][IO.Directory]::CreateDirectory((Join-Path $repo 'scripts'))
foreach($name in @('wishes.ps1','workspace-lock.ps1','wish-lock-lifecycle.ps1','wish-pool-status.ps1','wish-pool-task.ps1','wish-pool.ps1','wish-pool-corrections.ps1')){Copy-Item (Join-Path $source "scripts/$name") (Join-Path $repo "scripts/$name")}
function Check($ok,$message){if(!$ok){throw $message}}
function Reject([scriptblock]$command){$rejected=$false;try{& $command|Out-Null}catch{Check ($_ -match 'Лимит выданных исполнений') "Unexpected refusal: $_";$rejected=$true};Check $rejected 'Issued capacity was bypassed.'}
function GitFixture { & git -C $repo @args;if($LASTEXITCODE){throw "Own fixture Git: $args"} }
GitFixture init -q -b main
GitFixture config user.name fixture
GitFixture config user.email fixture@example.invalid
@('/.agent-work/','/artifacts/')|Set-Content (Join-Path $repo '.gitignore')
GitFixture add .
GitFixture commit -qm base
$cli=Join-Path $repo 'scripts/wishes.ps1';$pool=Join-Path $repo 'scripts/wish-pool.ps1'
. (Join-Path $repo 'scripts/workspace-lock.ps1')
. (Join-Path $repo 'scripts/wish-lock-lifecycle.ps1')
$operations=[Collections.Generic.List[object]]::new()
$nativeCalls=[Collections.Generic.List[string]]::new()
function opencode($verb,$method,$route,$flag,$body){
    $global:LASTEXITCODE=0
    $payload=if($body){$body|ConvertFrom-Json}
    switch($route){
        '/api/session' {$nativeCalls.Add('create');@{data=@{id='ses_budgetnew';location=$payload.location;model=$payload.model}}|ConvertTo-Json -Depth 6 -Compress}
        '/api/session/ses_budgetnew/prompt' {$nativeCalls.Add('prompt');'{}'}
        default {throw "Unexpected native call at issued capacity: $method $route"}
    }
}
try{
    foreach($number in 1..13){& $cli add -Title "Issued fixture $number"|Out-Null}
    # Owner policy fixture uses real, held lifecycle receipt streams; actual FIFO
    # execution/leases are covered separately by wishes-lock-lifecycle-smoke.
    foreach($number in 1..9){
        & $cli claim -Id $number -Session "ses_budget$number" -Agent pool-1|Out-Null
        $operation=New-WorkspaceOperation -Root $repo -LockPath (Join-Path $repo 'artifacts/build-test.lock') -SessionId "ses_budget$number" -Command 'Own capacity fixture; never execute'
        $operations.Add($operation)
        Update-WorkspaceOperation $operation Queued @{position=$number;queuedCount=$number} $null
    }
    Check (@(& $cli list -Status active).Count -eq 0) 'Resource waits occupied active slots.'
    Reject {& $cli claim -Id 10 -Session ses_budget10 -Agent pool-2}
    & $pool -Once|Out-Null
    Check ($nativeCalls.Count -eq 0 -and (& $cli list -Id 10).Status -eq 'new') 'Full issued capacity spawned a session/prompt.'
    & $cli defer -Id 1 -Session ses_budget1 -Reason 'Release one waiting reservation'|Out-Null
    & $pool -Once|Out-Null
    Check (($nativeCalls -join ',') -ceq 'create,prompt' -and (& $cli list -Id 10).Status -eq 'active' -and (& $cli list -Id 11).Status -eq 'new') "Dispatcher did not admit exactly one original queue item. Calls: $($nativeCalls -join ',')"
    Reject {& $cli claim -Id 11 -Session ses_budget11 -Agent pool-3}
    # Waiting human/dependency actors do not waive admission on manual resume.
    & $cli wait -Id 10 -Session ses_budgetnew|Out-Null
    & $cli claim -Id 11 -Session ses_budget11 -Agent pool-3|Out-Null
    Reject {& $cli resume -Id 10 -Session ses_budgetnew}
    Check ((& $cli list -Id 10).Session -ceq 'ses_budgetnew') 'Capacity refusal changed ownership.'
}finally{
    foreach($operation in $operations){try{Close-WorkspaceOperation $operation 1}catch{$operation.stream.Dispose();throw}}
}
@{passed=$true;maximumActive=3;maximumIssued=9;ownerAdmission=$true;dispatcherBackpressure=$true;noDuplicateNativeSession=$true;manualResumeChecked=$true;productionQueueTouched=$false}|ConvertTo-Json|Set-Content (Join-Path $proof 'result.json') -Encoding utf8
Write-Host "PASS issued execution budget: $proof"
