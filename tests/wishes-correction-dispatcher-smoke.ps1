#requires -Version 7.5
param([Parameter(Mandatory=$true)][string]$Output)
$ErrorActionPreference='Stop'
if (!$env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
# Reuse the unchanged Q2 OWNED fixture setup/assertions/inert transport definitions,
# not its test execution. Owner/parser/guards/CAS/SaveWish remain actual source.
$definition=[IO.File]::ReadAllText("$PSScriptRoot/wishes-correction-lifecycle-smoke.ps1")
$boundary=$definition.IndexOf("`nNewScenario normal",[StringComparison]::Ordinal)
if($boundary -lt 0){throw 'Q2 fixture definition boundary missing'}
$fixtureRoot=(Split-Path $PSScriptRoot).Replace("'","''")
# Dynamic definition blocks have no file-backed PSScriptRoot. Bind only the
# fixture source root explicitly; retain the Q2 assertions/owner setup unchanged.
$prefix=$definition.Substring(0,$boundary).Replace('$source=Split-Path $PSScriptRoot',("`$source='$fixtureRoot'"))
. ([scriptblock]::Create($prefix)) -Output $Output
$script:ordinaryCalls=[Collections.Generic.List[string]]::new()
$script:ordinaryPrompts=[Collections.Generic.List[object]]::new()
$script:nudgeSession=$null
function opencode {
    $a=@($args);$verb=$a[1];$route=$a[2];$body=if($a.Count -ge 5){$a[4]|ConvertFrom-Json}
    # The mock runs from the copied pool's script scope. Resolve the parent
    # fixture collection dynamically; script: would refer to the pool instead.
    $ordinaryCalls.Add("$verb $route")
    if($route -like '/api/session/ses_q2owner*' -and (ReadOwn).Correction.state -cne 'HandedOff'){throw 'Legacy API touched fenced correction'}
    if($verb -eq 'post' -and $route -eq '/api/session'){
        $id=[int]($body.title -replace '^Wish (\d+):.*','$1')
        return (@{data=@{id="ses_ordinary$id";location=$body.location;model=$body.model}}|ConvertTo-Json -Depth 8 -Compress)
    }
    if($verb -eq 'post' -and $route -like '*/prompt'){
        $ordinaryPrompts.Add([pscustomobject]@{route=$route;text=$body.text})
        return (@{data=@{}}|ConvertTo-Json -Compress)
    }
    if($nudgeSession -and $verb -eq 'get') {
        if($route -eq '/api/session/active'){return '{"data":{}}'}
        if($route -eq "/api/session/$nudgeSession") {
            $row=@(& $script:cli list|Where-Object Session -CEQ $nudgeSession)[0]
            return (@{data=@{id=$nudgeSession;location=@{directory=$row.Worktree};time=@{busy=1;idle=[DateTimeOffset]::UtcNow.AddMinutes(-6).ToUnixTimeMilliseconds()}}}|ConvertTo-Json -Depth 6 -Compress)
        }
        if($route -like "/api/session/$nudgeSession/message?*") {
            return (@{data=@(@{type='idle';id='msg_nudgeIdle';outcome='succeeded'},@{type='assistant';content=@(@{type='text';text='[WISH_CONTINUE]'})})}|ConvertTo-Json -Depth 8 -Compress)
        }
        if($route -match ('^/api/session/'+[regex]::Escape($nudgeSession)+'/(form|permission|inbox)$')){return '{"data":[]}'}
    }
    if($verb -eq 'get' -and $route -match '^/api/session/(ses_[a-zA-Z0-9]+)$'){
        $sid=$Matches[1];$row=@(& $script:cli list|Where-Object Session -CEQ $sid)[0]
        return (@{data=@{id=$sid;location=@{directory=$row.Worktree};time=@{busy=2;idle=1}}}|ConvertTo-Json -Depth 6 -Compress)
    }
    throw "Unexpected inert ordinary route $route"
}
function SetupQ3([string]$Name,[switch]$Second) {
    NewScenario $Name
    foreach($name in 'wish-pool.ps1','wish-pool-corrections.ps1'){Copy-Item "$source/scripts/$name" "$script:repo/scripts/$name"}
    $script:pool="$script:repo/scripts/wish-pool.ps1"
    if($Second){
        & $script:cli claim -Id 3 -Session ses_secondCorrection -Agent pool-2|Out-Null
        $b=& $script:cli block -Id 3 -Session ses_secondCorrection -DependsOn 6 -Reason 'Own second pending edge'
        $p=$script:registration.Clone();$p.Id=3;$p.Session='ses_secondCorrection';$p.ExpectedBlock=$b.Block.id;$p.ExpectedHistoryCount=$b.History.Count;$p.CorrectionId=[guid]::NewGuid();$p.ExternalLinkId=[guid]::NewGuid()
        & $script:cli @p|Out-Null
    }
    foreach($n in 2..5){if($Second -and $n -eq 3){continue};& $script:cli review -Id $n -Session "ses_review$n" -Agent review|Out-Null}
    # Adapt ONLY copied synthetic transport selectors for multiple owned tasks.
    $path="$script:repo/scripts/wish-correction-remote.ps1"
    $text=[IO.File]::ReadAllText($path).Replace("'000001-*.json'","('{0:D6}-*.json' -f `$Address.taskId)").Replace("'^000001-active-'","('^{0:D6}-active-' -f `$Address.taskId)")
    $text=$text.Replace('function Invoke-WishCorrectionHttp(', 'function Invoke-Q3InertTransport(')
    [IO.File]::WriteAllText($path,$text)
    Add-Content $path @'
function Invoke-WishCorrectionHttp($Phase,$Address,$Operation,$Delivery) {
    $base=Split-Path $PSScriptRoot
    $cfg=Get-Content -Raw "$base/.agent-work/remote.json"|ConvertFrom-Json -DateKind String
    if($cfg.noisy -and $Operation -ceq 'Facts'){[Console]::Out.WriteLine(('x'*80000));[Console]::Error.WriteLine(('y'*80000))}
    if($cfg.slow -and $Operation -ceq 'Facts'){
        for($n=0;$n -lt 3;$n++){
            if($n -eq 0 -and $cfg.secondStart){& pwsh -NoProfile -File "$PSScriptRoot/wish-pool.ps1" -Once|Out-Null;if($LASTEXITCODE){throw 'Own singleton rejection failed'}}
            if($n -eq 0 -and $cfg.pause){& "$PSScriptRoot/wish-pool.ps1" -Stop}
            Start-Sleep -Milliseconds 1200
            $h=Get-Content -Raw "$base/.agent-work/wishes/pool.status"|ConvertFrom-Json -DateKind String
            @{updated=$h.updated;phase=$h.correctionPhase;cursor=$h.correctionCursor}|ConvertTo-Json -Depth 8 -Compress|Add-Content "$base/.agent-work/heartbeats.jsonl"
        }
    }
    Invoke-Q3InertTransport $Phase $Address $Operation $Delivery
}
'@ -Encoding utf8
    $script:ordinaryCalls.Clear()
    $script:ordinaryPrompts.Clear();$script:nudgeSession=$null
}
function Pass([switch]$AllowError){
    $failed=$false;try{& $script:pool -Once|Out-Null}catch{$failed=$true;if(!$AllowError){throw}}
    Get-Content -Raw "$script:repo/.agent-work/wishes/pool.status"|ConvertFrom-Json -DateKind String
}

SetupQ3 normal
$r=Pass
Check ((ReadOwn).Correction.state -ceq 'Prepared' -and $r.correctionPhase.action -ceq 'prepare-correction') 'one first pass prepares only'
Check (@(Calls|Where-Object operation -ceq Submit).Count -eq 0) 'no submit in preparation pass'
Check (@($script:ordinaryCalls|Where-Object {$_ -like 'post /api/session'}).Count -eq 1) 'ordinary independent new work still starts through private adapter'
Check ($script:ordinaryPrompts.Count -eq 1 -and $script:ordinaryPrompts[0].text.Contains("'$([IO.Path]::GetFullPath($script:repo))/AGENTS.md'") -and $script:ordinaryPrompts[0].text.Contains('QUEUE-UPDATE-01') -and $script:ordinaryPrompts[0].text.Contains('запреты конкретной задачи и guards сохраняются')) 'actual initial prompt points to canonical project approval, not worktree copy'
$script:nudgeSession=(& $script:cli list -Id 6).Session
$r=Pass
Check ((ReadOwn).Correction.state -ceq 'Sent' -and $r.correctionPhase.action -ceq 'correction-delivery') 'next pass delivers canonical prepared request'
Check ($script:ordinaryPrompts.Count -eq 2 -and $script:ordinaryPrompts[1].route -ceq "/api/session/$script:nudgeSession/prompt" -and $script:ordinaryPrompts[1].text.Contains("'$([IO.Path]::GetFullPath($script:repo))/AGENTS.md'") -and $script:ordinaryPrompts[1].text.Contains('QUEUE-UPDATE-01') -and $script:ordinaryPrompts[1].text.Contains('Это не ответ на вопрос и не разрешение')) 'actual recovery reminder retains existing approval reference and no-new-consent boundary'
$calls=@(Calls).Count;$r=Pass
Check ((ReadOwn).Correction.state -ceq 'Sent' -and @(Calls).Count -eq $calls) 'Sent protected, no legacy watch or repeated receipt phase'
Check ($script:ordinaryPrompts.Count -eq 2 -and (& $script:cli list -Id 6).Status -ceq 'waiting') 'approval instruction retains one-shot nudge receipt and human-wait fallback'
Check (@($script:ordinaryCalls|Where-Object {$_ -like '*ses_q2owner*'}).Count -eq 0) 'pending correction never touched legacy native API'
& $script:cli wait -Id 1 -Session ses_q2owner|Out-Null
& $script:cli resume -Id 1 -Session ses_q2owner|Out-Null
$r=Pass
Check ((ReadOwn).Correction.state -ceq 'HandedOff' -and @($script:ordinaryCalls|Where-Object {$_ -like '*ses_q2owner*'}).Count -gt 0) 'real handoff releases ordinary lifecycle fence'

SetupQ3 fairness -Second
InvokeCorrection prepare-correction|Out-Null
$row=ReadOwn;$data=[IO.File]::ReadAllText($row.File)|ConvertFrom-Json -DateKind String
$data.CorrectionDelivery.state='Sending';$data.CorrectionDelivery|Add-Member NoteProperty sendingAt ([DateTimeOffset]::UtcNow.ToString('o'))
[IO.File]::WriteAllText($row.File,($data|ConvertTo-Json -Depth 32))
$first=Pass;$second=Pass;$third=Pass
Check ($first.correctionPhase.id -eq 1 -and $second.correctionPhase.id -eq 3 -and $third.correctionPhase.id -eq 1) 'persisted round robin includes Unknown and Requested without active-first starvation'
Check ((& $script:cli list -Id 3).Correction.state -ceq 'Prepared') 'new Requested admitted despite older Unknown'
Check (@(Calls|Where-Object operation -ceq Submit).Count -eq 0) 'Sending-before-submit is GET-only; one phase per pass'

SetupQ3 waiting
& $script:cli wait -Id 1 -Session ses_q2owner|Out-Null
$r=Pass
Check ((ReadOwn).Status -ceq 'waiting' -and (ReadOwn).WaitReturnState -ceq 'blocked' -and @(Calls).Count -eq 0) 'real human question preserves wait return, no admission/forms/wait mutation'

SetupQ3 invalid
OwnMutation {param($r) $r.CorrectionAdmission.admitted='true'} {
    $r=Pass -AllowError
    Check ($r.correctionPhase.state -ceq 'Invalid' -and @(Calls).Count -eq 0 -and @($script:ordinaryCalls|Where-Object {$_ -like '*ses_q2owner*'}).Count -eq 0) 'invalid owner projection fails closed with explicit diagnostic'
}

SetupQ3 forward
InvokeCorrection prepare-correction|Out-Null
$row=ReadOwn;$request=$row.CorrectionDelivery.requestId;$history=$row.History.Count
[IO.File]::Move($row.File,$script:originalBlockedPath)
$r=Pass
Check ((ReadOwn).Status -ceq 'active' -and (ReadOwn).CorrectionDelivery.requestId -ceq $request -and (ReadOwn).History.Count -eq $history -and @(Calls|Where-Object operation -ceq Submit).Count -eq 0) 'dispatcher recovers same publication event/request without extra phase'

SetupQ3 reverse
InvokeCorrection prepare-correction|Out-Null;$script:config.submitState='NotSent';SaveConfig
InvokeCorrection correction-delivery|Out-Null
$row=ReadOwn;$request=$row.CorrectionDelivery.requestId;$history=$row.History.Count
[IO.File]::Move($row.File,($row.File -replace '000001-blocked-','000001-active-'))
$before=@(Calls).Count;$r=Pass
Check ((ReadOwn).Status -ceq 'blocked' -and (ReadOwn).CorrectionDelivery.requestId -ceq $request -and (ReadOwn).History.Count -eq $history -and @(Calls).Count -eq $before) 'dispatcher finishes original rollback without HTTP'
$r=Pass
Check ((ReadOwn).Correction.state -ceq 'ClosedNotSent' -and @(Calls).Count -eq $before) 'closed NotSent has no new attempt or ordinary resume'

SetupQ3 slowpause
$script:config|Add-Member NoteProperty slow $true;$script:config|Add-Member NoteProperty pause $true;$script:config|Add-Member NoteProperty secondStart $true;SaveConfig
$r=Pass
$heartbeats=@(Get-Content "$script:repo/.agent-work/heartbeats.jsonl"|ForEach-Object {$_|ConvertFrom-Json -DateKind String})
Check (@($heartbeats.updated|Select-Object -Unique).Count -ge 2 -and @($heartbeats.phase.childPid|Select-Object -Unique).Count -eq 1 -and @($heartbeats|Where-Object {$_.phase.state -cne 'Executing'}).Count -eq 0) 'truthful advancing heartbeat, one serial original CLI child during controlled slow phase'
Check ((ReadOwn).Correction.state -ceq 'Prepared' -and $r.correctionPhase.state -ceq 'Completed' -and $r.correctionPhase.stopObserved -and $r.correctionPhase.exitCode -eq 0) 'pause lets original bounded phase settle, no kill or synthetic NotSent'
Check (@($script:ordinaryCalls).Count -eq 0 -and @(& $script:cli list -Status active).Count -eq 1) 'stop during phase prevents all subsequent ordinary claims/native sessions'
Check (@(Calls).Count -eq 2) 'second singleton start added no phase'

SetupQ3 lostresponse
$r=Pass;$script:config.submitState='Missing';SaveConfig
$r=Pass;$original=(ReadOwn).CorrectionDelivery.requestId;$r=Pass
Check ((ReadOwn).Correction.state -ceq 'Unknown' -and (ReadOwn).CorrectionDelivery.requestId -ceq $original -and @(Calls|Where-Object operation -ceq Submit).Count -eq 1 -and @(Calls|Where-Object operation -ceq Receipt).Count -eq 1) 'lost submit response stays original Unknown, next pass pure GET, zero duplicate POST'
Check (@($script:ordinaryCalls|Where-Object {$_ -like '*ses_q2owner*'}).Count -eq 0) 'Unknown never reaches legacy wait/nudge/session API'

SetupQ3 outputbound
$script:config|Add-Member NoteProperty noisy $true;SaveConfig
$r=Pass -AllowError;$original=(ReadOwn).CorrectionDelivery.requestId
Check ($r.correctionPhase.state -ceq 'Unknown' -and $r.correctionPhase.exitCode -eq 0 -and (ReadOwn).Correction.state -ceq 'Prepared' -and (Get-Item "$script:repo/.agent-work/wishes/pool.status").Length -lt 10000) 'both oversized output pipes drained, bounded diagnostic, no inferred NotSent/release'
$script:config.noisy=$false;SaveConfig;$r=Pass
Check ((ReadOwn).Correction.state -ceq 'Sent' -and (ReadOwn).CorrectionDelivery.requestId -ceq $original -and @(Calls|Where-Object operation -ceq Submit).Count -eq 1) 'after capture error only canonical original phase decides continuation; same GUID'

@{passed=$true;assertions=$script:checks;scenarios=9;realNetworkCalls=0;nativeCalls=0;productionQueueTouched=$false;mechanism='actual singleton, canonical Q2 CLI child, bounded drained capture and heartbeat; owned copied inert transport'}|ConvertTo-Json|Set-Content "$Output/q3-result.json" -Encoding utf8
Write-Host "PASS Q3 dispatcher: $script:checks assertions/nine owned scenarios; no real queue/network/native."
$global:LASTEXITCODE=0
