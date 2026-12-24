#requires -Version 7.5
$ErrorActionPreference='Stop'
if (!$env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
$source=Split-Path $PSScriptRoot
$proof=Join-Path $source ('artifacts/wishes-blocked-proof/'+[guid]::NewGuid().ToString('N'))
$repo=Join-Path $proof 'repo'
[void][IO.Directory]::CreateDirectory((Join-Path $repo 'scripts'))
foreach ($name in @('wishes.ps1','workspace-lock.ps1','wish-lock-lifecycle.ps1','wish-pool-status.ps1','wish-pool-task.ps1','wish-pool.ps1','wish-pool-corrections.ps1')) {
    Copy-Item (Join-Path $source "scripts/$name") (Join-Path $repo "scripts/$name")
}
function Check($ok,$message) { if (!$ok) { throw $message } }
function Reject([scriptblock]$command,[string]$message) {
    $rejected=$false
    try { & $command | Out-Null } catch { $rejected=$true }
    Check $rejected $message
}
function GitFixture { & git -C $repo @args; if ($LASTEXITCODE) { throw "Git fixture: $args" } }
GitFixture init -q -b main
GitFixture config user.name fixture
GitFixture config user.email fixture@example.invalid
'/.agent-work/' | Set-Content (Join-Path $repo '.gitignore')
GitFixture add .
GitFixture commit -qm base
$cli=Join-Path $repo 'scripts/wishes.ps1'
foreach ($number in 1..8) { & $cli add -Title "Fixture $number" | Out-Null }
$one=& $cli claim -Id 1 -Session ses_one -Agent pool-1
$two=& $cli claim -Id 2 -Session ses_two -Agent pool-2
$three=& $cli claim -Id 3 -Session ses_three -Agent pool-3
$blocked=& $cli block -Id 1 -Session ses_one -Reason 'Дождаться интеграции №2' -DependsOn 2
Check ($blocked.Status -eq 'blocked' -and $blocked.Session -ceq $one.Session -and $blocked.Worktree -eq $one.Worktree) 'Block lost identity.'
Check ((& $cli list -Status active).Count -eq 2) 'Blocked still consumes slot.'
Check ((& $cli check-block -Id 1 -Json | ConvertFrom-Json).state -eq 'Pending') 'Pending dependency became ready.'
$again=& $cli block -Id 1 -Session ses_one -Reason 'Дождаться интеграции №2' -DependsOn 2
Check ($again.Block.id -ceq $blocked.Block.id -and $again.History.Count -eq $blocked.History.Count) 'Repeated block created duplicate event.'
Reject { & $cli block -Id 2 -Session ses_two -Reason cycle -DependsOn 1 } 'Cycle accepted.'
& $cli wait -Id 1 -Session ses_one | Out-Null
Check ((& $cli list -Id 1).Status -eq 'waiting') 'Blocked question did not enter human waiting.'
Reject { & $cli block -Id 2 -Session ses_two -Reason cycle -DependsOn 1 } 'Cycle through human-wait return state accepted.'
& $cli resume -Id 1 -Session ses_one | Out-Null
Check ((& $cli list -Id 1).Status -eq 'blocked') 'Human answer silently unblocked dependency.'
Reject { & $cli block -Id 2 -Session ses_two -Reason self -DependsOn 2 } 'Self dependency accepted.'
Reject { & $cli block -Id 2 -Session ses_two -Reason missing -DependsOn 999 } 'Missing dependency accepted.'
Reject { & $cli block -Id 1 -Session ses_other -Reason foreign -DependsOn 3 } 'Foreign owner changed block.'
Reject { & $cli resume -Id 1 -Session ses_one -ExpectedBlock $blocked.Block.id } 'Pending resumed.'
# No free slot and Pending dependency still prevent continuation.
$four=& $cli claim -Id 4 -Session ses_four -Agent pool-1
Reject { & $cli resume -Id 1 -Session ses_one -ExpectedBlock $blocked.Block.id } 'Occupied slot resumed.'
& $cli wait -Id 4 -Session ses_four | Out-Null
# Actual finish integrates the dependency, preserving its original session/commit.
& git -C $two.Worktree commit --allow-empty -qm dependency
Check ($LASTEXITCODE -eq 0) 'Dependency commit failed.'
& $cli finish -Id 2 -Session ses_two | Out-Null
Check ((& $cli check-block -Id 1).state -eq 'Ready') 'Integrated dependency not ready.'
GitFixture branch -m main fixture-main-unavailable
Check ((& $cli check-block -Id 1).state -eq 'Unknown') 'Missing main was treated as ready.'
Reject { & $cli resume -Id 1 -Session ses_one -ExpectedBlock $blocked.Block.id } 'Unknown integration resumed.'
GitFixture branch -m fixture-main-unavailable main
Reject { & $cli resume -Id 1 -Session ses_one -ExpectedBlock stale } 'Stale block revision resumed.'
# Dirty own work survives defer/restart/resume; no new worktree or session.
'unfinished' | Set-Content (Join-Path $one.Worktree 'own.txt')
$deferred=& $cli defer -Id 1 -Session ses_one -Reason 'Отложено человеком'
Check ($deferred.Status -eq 'deferred' -and $deferred.Block.id -ceq $blocked.Block.id) 'Defer lost block.'
$resumed=& $cli resume -Id 1 -Session ses_one -ExpectedBlock $blocked.Block.id
Check ($resumed.Status -eq 'active' -and (Test-Path (Join-Path $one.Worktree 'own.txt'))) 'Resume lost unfinished work.'
Check ($resumed.History[-1].to -eq 'active' -and $resumed.History[-2].to -eq 'deferred') 'Transition history lost.'
# Cancellation remains terminal; dependent cannot treat it as success.
& $cli block -Id 1 -Session ses_one -Reason 'Дождаться №3' -DependsOn 3 | Out-Null
& $cli cancel -Id 3 -Session ses_three -Reason 'Отменено человеком' | Out-Null
Check ((& $cli check-block -Id 1).state -eq 'Unknown') 'Cancelled dependency became ready.'
Check (Test-Path $three.Worktree) 'Cancel deleted worktree.'
Reject { & $cli resume -Id 3 -Session ses_three } 'Cancelled task resumed.'
# New pwsh process reads persisted state: no in-memory dependency/ownership registry.
$json=& pwsh -NoProfile -File $cli list -Id 1 -Json
Check ($LASTEXITCODE -eq 0 -and ($json | ConvertFrom-Json)[0].Block.dependsOn[0] -eq 3) 'Restart lost durable block.'
$view=& $cli status -Json | ConvertFrom-Json
Check ($view.counts.blocked -eq 1 -and $view.counts.cancelled -eq 1 -and ($view.tasks | Where-Object id -eq 1).block.reason -eq 'Дождаться №3') 'Public projection omitted block.'
# Exercise another own CLI process rather than editing runtime fixture JSON.
$same=& $cli add -Title 'Fixture 1'
Check ($same.Id -eq 1) 'Blocked add duplicated existing task.'
# Actual dispatcher entry point, only fixture queues + an in-process native adapter.
$five=& $cli claim -Id 5 -Session ses_five -Agent pool-1
$six=& $cli claim -Id 6 -Session ses_six -Agent pool-2
$seven=& $cli claim -Id 7 -Session ses_seven -Agent pool-3
& $cli block -Id 5 -Session ses_five -Reason 'Интеграция №6' -DependsOn 6 | Out-Null
& $cli block -Id 7 -Session ses_seven -Reason 'Интеграция №2' -DependsOn 2 | Out-Null
& $cli finish -Id 6 -Session ses_six | Out-Null
$eight=& $cli claim -Id 8 -Session ses_eight -Agent pool-1
$natives=@{}
foreach ($job in @($five,$seven)) { $natives[$job.Session]=@{id=$job.Session;location=@{directory=$job.Worktree};time=@{idle=100;busy=1}} }
$natives['ses_eight']=@{id='ses_eight';location=@{directory=$eight.Worktree};time=@{idle=1;busy=200}}
$calls=[Collections.Generic.List[object]]::new()
$receipts=@{};$pendingForms=$true;$pendingSource='form';$nativeBusy=$false
function opencode($verb,$method,$route,$flag,$body) {
    $global:LASTEXITCODE=0
    $sid=$route.Split('/')[3]
    $data=$null
    if ($method -eq 'post' -and $route.EndsWith('/prompt')) {
        $payload=$body | ConvertFrom-Json
        $calls.Add(@{sid=$sid;id=$payload.id;text=$payload.text})
        $data=@{id=$payload.id;sessionID=$sid;type='user'}
        $receipts[$payload.id]=$data
        $natives[$sid].time.busy=200
        if ($sid -eq 'ses_seven') { $global:LASTEXITCODE=1; '{"error":"fixture lost response after durable acceptance"}'; return }
    } elseif ($route -eq '/api/session/active') { $data=if ($nativeBusy) { @{ses_five=$true;ses_seven=$true} } else { @{} } }
    elseif ($route -match '/message/(msg_.*)$') { $data=$receipts[$Matches[1]] }
    elseif ($route -match '/(form|permission|inbox)$') {
        $data=@()
        if ($pendingForms -and $route.EndsWith("/$pendingSource")) { $data=@(@{id='question';title='Human decision'}) }
    } elseif ($route.Contains('/message?')) { $data=@(@{type='idle';id="msg_idle_$sid";outcome='succeeded'}) }
    elseif ($route -eq "/api/session/$sid") { $data=$natives[$sid] }
    else { throw "Unexpected fixture native call: $method $route" }
    @{data=$data} | ConvertTo-Json -Depth 8 -Compress
}
$pool=Join-Path $repo 'scripts/wish-pool.ps1'
$nativeBusy=$true
& $pool -Once | Out-Null
Check ($calls.Count -eq 0 -and (& $cli list -Id 5).Agent -ceq 'pool-1') 'Busy native session transferred/delivered.'
$nativeBusy=$false
foreach ($pendingSource in @('form','permission','inbox')) {
    & $pool -Once | Out-Null
    Check ($calls.Count -eq 0 -and (& $cli list -Id 5).Status -eq 'blocked' -and (& $cli list -Id 5).Agent -ceq 'pool-1') "Native $pendingSource did not block automatic slot transfer/delivery."
}
$pendingForms=$false
Reject { & $pool -Once } 'Lost delivery response was ignored.'
Check ($calls.Count -eq 2) 'Dispatcher did not continue exactly two original sessions.'
Check ($calls[0].sid -ceq 'ses_five' -and $calls[0].text -match 'AGENTS.md' -and $calls[0].text -match 'не новое разрешение') 'Resume lost identity/instructions.'
Check ($calls[0].text -match 'LockApp' -and $calls[0].text -match 'продолжай остальные разрешённые шаги той же задачи' -and $calls[0].text -match 'без чужих поручений') 'Resume omitted locked-desktop continuation boundary.'
Check ($calls[0].text.Contains("'$repo/AGENTS.md'") -and $calls[0].text.Contains('QUEUE-UPDATE-01') -and $calls[0].text.Contains('запреты конкретной задачи и guards сохраняются')) 'Actual dependency prompt omitted canonical project approval or its limits.'
Check ((& $cli list -Id 5).ResumeDelivery.state -eq 'Sent') 'Confirmed admission not persisted.'
Check ((& $cli list -Id 5).Agent -ceq 'pool-2' -and (& $cli list -Id 8).Agent -ceq 'pool-1' -and $calls[0].text -match 'атомарно') 'Dependency continuation did not transfer to free slot before one original-session delivery.'
$uncertain=& $cli list -Id 7
Check ($uncertain.Status -eq 'active' -and $uncertain.ResumeDelivery.state -eq 'Unknown' -and $uncertain.ResumeDelivery.id -ceq $calls[1].id) 'Unknown delivery lost reservation or original ID.'
Reject { & $cli defer -Id 7 -Session ses_seven -Reason 'Unsafe slot release' } 'Uncertain delivery freed execution slot.'
& $pool -Once | Out-Null
& $pool -Once | Out-Null
Check ($calls.Count -eq 2 -and (& $cli list -Id 7).ResumeDelivery.state -eq 'Sent') 'Restart reconciliation duplicated prompt or lost accepted receipt.'
# A prepared-but-never-sent intent must also never be retried after restart.
& $cli wait -Id 7 -Session ses_seven | Out-Null
$newBlock=& $cli block -Id 7 -Session ses_seven -Reason 'Другая проверенная зависимость' -DependsOn 2
$neverSent=& $cli prepare-resume -Id 7 -Session ses_seven -ExpectedBlock $newBlock.Block.id -IdleMessage msg_fixture_before_crash
& $pool -Once | Out-Null
Check ($calls.Count -eq 2 -and (& $cli list -Id 7).ResumeDelivery.state -eq 'NotSent' -and (& $cli list -Id 7).Status -eq 'waiting') 'Changed pre-send state caused POST or lost human continuation.'
# A genuine pre-send crash can recover the first transmission using the same ID.
& $cli wait -Id 5 -Session ses_five | Out-Null
$recoverBlock=& $cli block -Id 5 -Session ses_five -Reason 'Recover own pre-send fixture' -DependsOn 2
$recover=& $cli prepare-resume -Id 5 -Session ses_five -ExpectedBlock $recoverBlock.Block.id -IdleMessage msg_idle_ses_five
$natives['ses_five'].time.busy=1
& $pool -Once | Out-Null
Check ($calls.Count -eq 3 -and $calls[2].id -ceq $recover.ResumeDelivery.id -and (& $cli list -Id 5).ResumeDelivery.state -eq 'Sent') 'Pre-send recovery lost original ID or duplicated transfer.'
Check ($calls[2].text.Contains("'$repo/AGENTS.md'") -and $calls[2].text.Contains('QUEUE-UPDATE-01')) 'Recovered Prepared delivery lost canonical approval instructions.'
# Sending is different: even a crash before actual transport cannot be retried.
& $cli resume -Id 7 -Session ses_seven | Out-Null
$unsafeBlock=& $cli block -Id 7 -Session ses_seven -Reason 'Sending crash fixture' -DependsOn 2
$unsafe=& $cli prepare-resume -Id 7 -Session ses_seven -ExpectedBlock $unsafeBlock.Block.id -IdleMessage msg_idle_ses_seven
& $cli delivery -Id 7 -Session ses_seven -ExpectedBlock $unsafeBlock.Block.id -DeliveryState Sending | Out-Null
Reject { & $pool -Once } 'Sending uncertainty was silently retried.'
Reject { & $pool -Once } 'Sending uncertainty was silently ignored.'
Check ($calls.Count -eq 3 -and (& $cli list -Id 7).ResumeDelivery.state -eq 'Unknown') 'Sending crash duplicated POST.'
Reject { & $cli delivery -Id 7 -Session ses_seven -ExpectedBlock $unsafeBlock.Block.id -DeliveryState NotSent } 'Unknown was falsely declared never sent.'
@{passed=$true;cyclesRejected=$true;slotAdmission=$true;identityPreserved=$true;actualIntegration=$true;restart=$true;deferCancel=$true;actualDispatcher=$true;questionGate=$true;lostResponseReconciled=$true;preSendCrashRecoveredWithOriginalId=$true;changedSessionNotSent=$true;sendingCrashNotRetried=$true;productionQueueTouched=$false} |
    ConvertTo-Json | Set-Content (Join-Path $proof 'result.json') -Encoding utf8
Write-Host "PASS blocked owner: $proof"
