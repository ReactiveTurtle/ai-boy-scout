# Private singleton dispatcher scheduling. Canonical Q2 CLI alone owns all proofs.
function Test-WishPoolPaused { return (Test-Path -LiteralPath $stopFile) -or (Test-Path -LiteralPath $pausedFile) }
function Test-WishPoolCorrectionFence($Job) {
    $hasData=$null -ne $Job.CorrectionIntent -or $null -ne $Job.CorrectionAdmission -or $null -ne $Job.CorrectionDelivery
    if (!$hasData -and $null -eq $Job.Correction) { return $false }
    return $Job.Correction.state -cnotin @('Closed','HandedOff')
}
function Get-WishPoolOrdinaryRecord($Job,[string[]]$States) {
    $fresh=& $cli list -Id $Job.Id
    if (!$fresh -or $fresh.Session -cne $Job.Session -or $fresh.Status -cnotin $States -or (Test-WishPoolCorrectionFence $fresh)) { return }
    return $fresh
}
function Publish-WishPoolHeartbeat {
    $state=[ordered]@{pid=$PID;updated=[DateTimeOffset]::UtcNow.ToString('o');issues=@($issues|Select-Object -First 32);correctionSchedulingSource='wish-correction-dispatcher-source-v1';correctionCursor=$script:correctionCursor;correctionPhase=$script:correctionPhase}
    [IO.File]::WriteAllText((Join-Path $dir 'pool.status'),($state|ConvertTo-Json -Depth 8 -Compress))
}
function Read-WishPoolCorrectionCursor {
    $path=Join-Path $dir 'pool.status'
    try {
        if (!(Test-Path $path) -or (Get-Item $path).Length -gt 65536) { return '' }
        $previous=[IO.File]::ReadAllText($path)|ConvertFrom-Json -DateKind String
        $key=$previous.correctionCursor;$id=[guid]::Empty
        if ($key -is [string] -and $key -cmatch '\A([0-9]{6}):([a-f0-9-]{36})\z' -and [int]$Matches[1] -gt 0 -and [guid]::TryParseExact($Matches[2],'D',[ref]$id) -and $id -ne [guid]::Empty -and $id.ToString('D') -ceq $Matches[2]) { return $key }
    } catch { } # Malformed optional cursor is not proof or readiness; deterministic restart.
    return ''
}
function Get-WishPoolCorrectionAction($Job) {
    if ($Job.Status -ceq 'waiting' -or $Job.WaitReturnState) { return }
    switch -CaseSensitive ($Job.Correction.state) {
        Requested { if ($Job.Status -ceq 'blocked') { return 'prepare-correction' } }
        PublicationInterrupted { return 'prepare-correction' }
        {$_ -cin @('Prepared','Sending','Unknown','RollbackInterrupted')} { return 'correction-delivery' }
    }
}
function Invoke-WishPoolCorrectionChild($Job,[string]$Action) {
    $s=[Diagnostics.ProcessStartInfo]::new('pwsh');$s.WorkingDirectory=$root;$s.UseShellExecute=$false;$s.RedirectStandardOutput=$true;$s.RedirectStandardError=$true
    $s.StandardOutputEncoding=[Text.UTF8Encoding]::new($false);$s.StandardErrorEncoding=$s.StandardOutputEncoding
    foreach ($arg in @('-NoProfile','-File',$cli,$Action,'-Id',[string]$Job.Id,'-Session',$Job.Session,'-ExpectedCorrection',$Job.CorrectionIntent.correctionId,'-ExpectedHistoryCount',[string]$Job.History.Count,'-ExpectedRevision',$Job.Correction.revision,'-Json')) { $s.ArgumentList.Add($arg) }
    $script:correctionPhase=[ordered]@{id=$Job.Id;session=$Job.Session;correctionId=$Job.CorrectionIntent.correctionId;requestId=$Job.CorrectionDelivery.requestId;action=$Action;state='Queued';sourceState=$Job.Correction.state;sourceCheckedAt=$Job.Correction.checkedAt;startedAt=[DateTimeOffset]::UtcNow.ToString('o');childPid=$null;exitCode=$null;finishedAt=$null;error=$null;stopObserved=$false}
    Publish-WishPoolHeartbeat
    if (Test-WishPoolPaused) { $script:correctionPhase.state='SkippedPaused';return }
    $p=[Diagnostics.Process]::new();$p.StartInfo=$s
    $started=$false;$streams=@();$captureFailed=$false;$heartbeatFailed=$false
    try {
        $started=$p.Start()
        $script:correctionPhase.childPid=$p.Id;$script:correctionPhase.state='Executing'
        foreach ($reader in @($p.StandardOutput,$p.StandardError)) {
            $buffer=[char[]]::new(2048)
            $streams+=@{reader=$reader;buffer=$buffer;pending=$reader.ReadAsync($buffer,0,$buffer.Length);text=[Text.StringBuilder]::new();closed=$false;overflow=$false}
        }
        $clock=[Diagnostics.Stopwatch]::StartNew();$last=-2.0
        # Drain both streams even after the bounded capture fills. Never kill,
        # detach or start another phase because output/heartbeat/stop changed.
        while (!$p.HasExited -or @($streams|Where-Object {!$_.closed}).Count) {
            foreach ($stream in $streams) {
                if (!$stream.closed -and $stream.pending.IsCompleted) {
                    try {
                        $n=$stream.pending.GetAwaiter().GetResult()
                        if ($n -eq 0) { $stream.closed=$true;continue }
                        $room=65536-$stream.text.Length
                        if ($room -lt $n) { $stream.overflow=$true }
                        if ($room -gt 0) { [void]$stream.text.Append($stream.buffer,0,[Math]::Min($room,$n)) }
                        $stream.pending=$stream.reader.ReadAsync($stream.buffer,0,$stream.buffer.Length)
                    } catch { $stream.closed=$true;$captureFailed=$true }
                }
            }
            if ($clock.Elapsed.TotalSeconds-$last -ge 1) {
                $script:correctionPhase.stopObserved=Test-WishPoolPaused
                try { Publish-WishPoolHeartbeat } catch { $heartbeatFailed=$true }
                $last=$clock.Elapsed.TotalSeconds
            }
            if (!$p.HasExited) { [void]$p.WaitForExit(200) }
            else {
                [Threading.Tasks.Task[]]$pending=@($streams|Where-Object {!$_.closed}|ForEach-Object {$_.pending})
                if ($pending.Count) { [void][Threading.Tasks.Task]::WaitAny($pending,200) }
            }
        }
        $p.WaitForExit();$script:correctionPhase.exitCode=$p.ExitCode
        $script:correctionPhase.finishedAt=[DateTimeOffset]::UtcNow.ToString('o')
        $script:correctionPhase.state='Unknown'
        if ($p.ExitCode -eq 0 -and !$captureFailed -and !@($streams|Where-Object overflow).Count) {
            try {
                $response=$streams[0].text.ToString()|ConvertFrom-Json -DateKind String
                if ($response.correctionId -cne $Job.CorrectionIntent.correctionId -or $response.state -isnot [string]) { throw 'Invalid owner response' }
                $script:correctionPhase.state='Completed'
            } catch { $script:correctionPhase.error='CorrectionOwnerResponseUnknown' }
        } else { $script:correctionPhase.error='CorrectionOwnerPhaseFailed' }
        # Re-read original canonical owner, never infer task/receipt outcome from
        # process text, exit/timeout, elapsed clock, or an LLM.
        $current=& $cli list -Id $Job.Id
        if ($current.Session -ceq $Job.Session -and $current.CorrectionIntent.correctionId -ceq $Job.CorrectionIntent.correctionId) {
            $script:correctionPhase.sourceState=$current.Correction.state
            $script:correctionPhase.sourceCheckedAt=$current.Correction.checkedAt
            $script:correctionPhase.requestId=$current.CorrectionDelivery.requestId
        } else { $script:correctionPhase.error='CorrectionOriginalIdentityChanged';$script:correctionPhase.state='Unknown' }
        $script:correctionPhase.stopObserved=Test-WishPoolPaused
        if ($heartbeatFailed) { throw 'CorrectionHeartbeatPublicationFailed' }
        if ($script:correctionPhase.error) { throw $script:correctionPhase.error }
    } finally {
        # If bookkeeping throws, retain ownership and await the ORIGINAL child;
        # no caller may turn a potentially submitted command into a new attempt.
        if ($started -and !$p.HasExited) {
            $lastDrain=[Diagnostics.Stopwatch]::StartNew();$lastPublish=-2.0
            while (!$p.HasExited) {
                # Exceptional bookkeeping failure: continue draining/discarding
                # the original pipes and heartbeat, never abandon/kill/repost.
                foreach ($stream in $streams) {
                    if (!$stream.closed -and $stream.pending.IsCompleted) {
                        try {
                            $n=$stream.pending.GetAwaiter().GetResult()
                            if (!$n) {$stream.closed=$true} else {$stream.pending=$stream.reader.ReadAsync($stream.buffer,0,$stream.buffer.Length)}
                        } catch {$stream.closed=$true}
                    }
                }
                if ($lastDrain.Elapsed.TotalSeconds-$lastPublish -ge 1) {
                    $script:correctionPhase.error='CorrectionPhaseObservationUnknown'
                    try {Publish-WishPoolHeartbeat}catch{}
                    $lastPublish=$lastDrain.Elapsed.TotalSeconds
                }
                [void]$p.WaitForExit(200)
            }
            $script:correctionPhase.state='Unknown';$script:correctionPhase.exitCode=$p.ExitCode
            $script:correctionPhase.finishedAt=[DateTimeOffset]::UtcNow.ToString('o')
        }
        $p.Dispose()
    }
}
function Invoke-WishPoolCorrectionPass {
    if (Test-WishPoolPaused) { return }
    $candidates=[Collections.Generic.SortedDictionary[string,object]]::new([StringComparer]::Ordinal)
    foreach ($job in @(& $cli list)) {
        if (!(Test-WishPoolCorrectionFence $job)) { continue }
        if ($job.Correction.state -cnotin @('Requested','PublicationInterrupted','Prepared','Sending','Unknown','RollbackInterrupted','Sent','ClosedNotSent','ClosedLocalNotStarted') -or !$job.Correction) {
            $script:correctionPhase=[ordered]@{id=$job.Id;state='Invalid';error='CorrectionOwnerDataInvalid'}
            if ($script:issues.Count -lt 32) { $script:issues+="Correction owner data invalid: #$($job.Id)" }
            continue
        }
        if (!(Get-WishPoolCorrectionAction $job)) {
            if (!$script:correctionPhase) { $script:correctionPhase=[ordered]@{id=$job.Id;state='Protected';sourceState=$job.Correction.state;requestId=$job.CorrectionDelivery.requestId;sourceCheckedAt=$job.Correction.checkedAt} }
            continue
        }
        $key=('{0:D6}:{1}' -f [int]$job.Id,$job.CorrectionIntent.correctionId)
        $candidates.Add($key,$job)
    }
    if (!$candidates.Count) { return }
    $key=@($candidates.Keys|Where-Object {[StringComparer]::Ordinal.Compare($_,$script:correctionCursor) -gt 0}|Select-Object -First 1)[0]
    if (!$key) { $key=@($candidates.Keys)[0] }
    $script:correctionCursor=$key # Advance even when this phase fails or becomes ineligible.
    $selected=$candidates[$key];$fresh=& $cli list -Id $selected.Id
    if (!$fresh -or $fresh.Session -cne $selected.Session -or $fresh.CorrectionIntent.correctionId -cne $selected.CorrectionIntent.correctionId) { return }
    $action=Get-WishPoolCorrectionAction $fresh
    if (!$action -or $fresh.Correction.state -ceq 'Invalid') { return }
    if ($fresh.History -isnot [array] -or !$fresh.History.Count -or $fresh.Correction.revision -cnotmatch '\A[a-f0-9]{64}\z' -or $fresh.Correction.correctionId -cne $fresh.CorrectionIntent.correctionId) { throw 'CorrectionOwnerCASUnavailable' }
    if (!(Test-WishPoolPaused)) {
        try { Invoke-WishPoolCorrectionChild $fresh $action }
        catch {
            if ($script:correctionPhase -and $script:correctionPhase.state -cin @('Queued','Executing')) { $script:correctionPhase.state='Unknown';$script:correctionPhase.error='CorrectionPhaseOperationUnknown' }
            throw 'Correction canonical phase failed/unknown; inspect original owner record, do not replay POST.'
        }
    }
}
