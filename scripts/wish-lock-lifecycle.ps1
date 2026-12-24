# Lifecycle receipts belong to the existing lock wrapper, not another dispatcher.
# Every probe opens existing files only; it never prunes tickets or removes locks.
function Get-WorkspaceLeaseState([string]$Path) {
    $probe=$null
    try {
        $probe=[IO.File]::Open($Path,'Open','ReadWrite','None')
        return 'Free'
    } catch [IO.IOException] {
        if (($_.Exception.HResult -band 0xffff) -in @(32,33)) { return 'Held' }
        return 'Unknown'
    } catch { return 'Unknown' }
    finally { if ($probe) { $probe.Dispose() } }
}
function Read-WorkspaceOperation([string]$Path) {
    $reader=$null
    try {
        $stream=[IO.File]::Open($Path,'Open','Read','ReadWrite')
        if ($stream.Length -gt 65536) { $stream.Dispose(); throw 'Lifecycle receipt превышает лимит.' }
        $reader=[IO.StreamReader]::new($stream,[Text.Encoding]::UTF8)
        $json=$reader.ReadToEnd()
        if ($PSVersionTable.PSVersion -ge [version]'7.5') { return ($json | ConvertFrom-Json -DateKind String) }
        return ($json | ConvertFrom-Json)
    } finally { if ($reader) { $reader.Dispose() } }
}
function Test-WorkspaceProcessIdentity($Record) {
    if ($Record.hostName -cne [Environment]::MachineName -or !$Record.processStartedAt) { return $false }
    $process=Get-Process -Id $Record.processId -ErrorAction SilentlyContinue
    try { return ($process -and $process.StartTime.ToUniversalTime().Ticks -eq [DateTimeOffset]::Parse($Record.processStartedAt).UtcDateTime.Ticks) }
    finally { if ($process) { $process.Dispose() } }
}
function Invoke-WorkspaceWishCli([string]$Cli,[hashtable]$Parameters) {
    if ($PSVersionTable.PSVersion -ge [version]'7.5') { $json=& $Cli @Parameters -Json }
    else {
        $arguments=@('-Json')
        foreach ($key in $Parameters.Keys) { $arguments+="-$key";$arguments+=[string]$Parameters[$key] }
        $encoding=[Console]::OutputEncoding
        try {
            [Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
            $json=& pwsh -NoLogo -NoProfile -File $Cli @arguments
            if ($LASTEXITCODE) { throw 'Владелец очереди не подтвердил lifecycle; восстановите CLI PowerShell 7.5+.' }
        } finally { [Console]::OutputEncoding=$encoding }
    }
    if ($PSVersionTable.PSVersion -ge [version]'7.5') { return ($json | ConvertFrom-Json -DateKind String) }
    return ($json | ConvertFrom-Json)
}
function Get-WorkspaceConfirmedOwner([string]$LockPath) {
    try {
        if ((Get-WorkspaceLeaseState $LockPath) -ne 'Held') { return @{state='Unconfirmed';message='Удержание блокировки не подтверждено.'} }
        $metadata=Read-WorkspaceOperation $LockPath
        if ($metadata.requestId -cnotmatch '^[a-f0-9]{32}$') { throw 'Прежний wrapper не публикует lifecycle исходной заявки.' }
        $path=Join-Path "$LockPath.operations" "$($metadata.requestId).json"
        $holder=Read-WorkspaceOperation $path
        if ((Get-WorkspaceLeaseState $path) -ne 'Held' -or !(Test-WorkspaceProcessIdentity $holder) -or $holder.requestId -cne $metadata.requestId -or $holder.phase -notin @('Acquired','Delegating','Executing') -or $holder.sessionId -cne $metadata.sessionId) { throw 'Исходный lease владельца не подтверждён.' }
        return @{state=$(if ($metadata.mode -eq 'Shared') {'LastSharedEntrant'} else {'Confirmed'});sessionId=$holder.sessionId;processId=$holder.processId;requestId=$holder.requestId;mode=$metadata.mode;observedAt=[DateTimeOffset]::UtcNow.ToString('o');message=$(if ($metadata.mode -eq 'Shared') {'Совместное владение; показан только последний подтверждённый участник.'} else {'Владелец подтверждён исходным lease.'})}
    } catch { return @{state='Unconfirmed';message=$_.Exception.Message} }
}
function Get-WorkspaceOperationObservation([string]$Path) {
    $now=[DateTimeOffset]::UtcNow.ToString('o')
    try {
        $operation=Read-WorkspaceOperation $Path
        $live=(Get-WorkspaceLeaseState $Path) -eq 'Held' -and (Test-WorkspaceProcessIdentity $operation)
        $terminal=$operation.phase -in @('Completed','Failed')
        $state=if ($terminal) { $operation.phase } elseif ($live -and $operation.phase -in @('Queued','Acquired','Delegating','Executing')) { $operation.phase } else { 'Unknown' }
        $next=switch ($state) {
            Queued {'Ожидать исходную заявку FIFO; не запускать команду повторно.'}
            Acquired {'Дождаться допуска прежнего исполнительского слота.'}
            Executing {'Исходная команда выполняется; дождаться её результата.'}
            Delegating {'Допуск обновления удерживается исходной операцией; дождаться её дочерней команды.'}
            Completed {'Проверить результат исходной команды в сессии.'}
            Failed {'Проверить ошибку исходной команды; повтор требует нового явного действия.'}
            default {'Сверить исходный процесс и результат; не считать заявку разблокированной и не повторять команду.'}
        }
        $owner=if ($state -eq 'Queued') { Get-WorkspaceConfirmedOwner $operation.lockPath } else { $null }
        return [pscustomobject]@{state=$state;checkedAt=$now;message=$(if ($state -eq 'Unknown') {'Lifecycle исходной заявки не подтверждён.'} else {"Исходная заявка: $state."});nextAction=$next;position=$operation.position;queuedCount=$operation.queuedCount;queueObservedAt=$operation.updatedAt;owner=$owner;requestId=$operation.requestId;phase=$operation.phase;live=$live}
    } catch { return [pscustomobject]@{state='Unknown';checkedAt=$now;message=$_.Exception.Message;nextAction='Восстановить чтение исходной заявки; не повторять команду.'} }
}
function Test-WorkspaceClosedWishBinding($Task,[string]$Root,[string]$Canonical) {
    # A completed historical assignment is not an everlasting reservation of the
    # human's chat. This does NOT admit another queue task or its worktree.
    if ($Task.Status -cne 'done' -or $Task.Commit -cnotmatch '^[a-f0-9]{40,64}$' -or $Task.Block -or $Task.WaitReturnState -or
        ($Task.ResumeDelivery -and $Task.ResumeDelivery.state -cne 'Sent') -or
        @($Task.LockOperations | Where-Object { $_ -and $_.phase -cnotin @('Completed','Failed') }).Count) { return $false }
    $current=[IO.Path]::GetFullPath($Root).TrimEnd([IO.Path]::DirectorySeparatorChar,[IO.Path]::AltDirectorySeparatorChar)
    if ([string]::IsNullOrWhiteSpace($Task.Worktree)) { return $false }
    $original=[IO.Path]::GetFullPath($Task.Worktree).TrimEnd([IO.Path]::DirectorySeparatorChar,[IO.Path]::AltDirectorySeparatorChar)
    if ($current.Equals($original,[StringComparison]::OrdinalIgnoreCase) -or $current.StartsWith($original+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) { return $false }
    $branch=& git -C $Root branch --show-current 2>$null
    if ($LASTEXITCODE -ne 0 -or !$branch -or $branch.StartsWith('wishes/',[StringComparison]::Ordinal)) { return $false }
    & git -C $Canonical merge-base --is-ancestor $Task.Commit main 2>$null
    if ($LASTEXITCODE -ne 0) { return $false }
    foreach ($operation in @($Task.LockOperations | Where-Object { $_ })) {
        $path=Join-Path "$($operation.lockPath).operations" "$($operation.requestId).json"
        try {
            $receipt=Read-WorkspaceOperation $path
            if ((Get-WorkspaceLeaseState $path) -cne 'Free' -or $receipt.phase -cne $operation.phase -or $receipt.exitCode -ne $operation.exitCode -or
                $receipt.requestId -cne $operation.requestId -or $receipt.sessionId -cne $Task.Session -or $receipt.command -cne $operation.command -or
                (Get-Process -Id $receipt.processId -ErrorAction SilentlyContinue)) { return $false }
        } catch { return $false }
    }
    return $true
}
function New-WorkspaceOperation([string]$Root,[string]$LockPath,[string]$SessionId,[string]$Command) {
    $id=[guid]::NewGuid().ToString('N')
    [void][IO.Directory]::CreateDirectory("$LockPath.operations")
    $path=Join-Path "$LockPath.operations" "$id.json"
    $stream=[IO.File]::Open($path,'CreateNew','ReadWrite','Read')
    $now=[DateTimeOffset]::UtcNow.ToString('o')
    $context=@{path=$path;stream=$stream;cli=$null;wish=$null;data=[ordered]@{contract='workspace-operation-v1';requestId=$id;sessionId=$SessionId;processId=$PID;processStartedAt=(Get-Process -Id $PID).StartTime.ToUniversalTime().ToString('o');hostName=[Environment]::MachineName;lockPath=$LockPath;command=$Command;parentRequestId=$env:BOY_SCOUT_LOCK_PARENT;phase='Created';createdAt=$now;updatedAt=$now;position=$null;queuedCount=$null;owner=$null;exitCode=$null}}
    try {
        Write-WorkspaceLockMetadata -Stream $stream -Metadata $context.data
        $common=& git -C $Root rev-parse --path-format=absolute --git-common-dir 2>$null
        if ($LASTEXITCODE -eq 0) {
            $canonical=Split-Path $common
            $cli=Join-Path $canonical 'scripts/wishes.ps1'
            if ([IO.File]::Exists($cli)) {
                # Negotiate with the canonical owner. Old main must never receive
                # new states while only a task worktree has the new wrapper.
                $capability=Invoke-WorkspaceWishCli $cli @{Action='status';Limit=1}
                if ($capability.capabilities.lockLifecycle -eq 'workspace-operation-v1') {
                    $tasks=@((Invoke-WorkspaceWishCli $cli @{Action='list'}) | Where-Object Session -CEQ $SessionId)
                    if ($tasks.Count -gt 1) { throw 'Дублирующий владелец сессии очереди.' }
                    if ($tasks.Count) {
                        if ($tasks[0].Status -ceq 'active') { $context.wish=$tasks[0];$context.cli=$cli }
                        elseif (Test-WorkspaceClosedWishBinding $tasks[0] $Root $canonical) {
                            Write-Host "Historical wish $($tasks[0].Id) is done/in main; manual operation outside its worktree retains session '$SessionId' without changing the old assignment."
                        } else { throw 'Для новой команды задачи нужен active; нельзя обойти её блокировку.' }
                    }
                }
            }
        }
        return $context
    } catch { $stream.Dispose(); throw }
}
function Update-WorkspaceOperation($Context,[string]$Phase,$Event,[Nullable[int]]$ExitCode) {
    if ($Phase -eq 'Queued' -and $Context.lastQueuedAt -and $Context.data.position -eq $Event.position -and $Context.data.queuedCount -eq $Event.queuedCount -and [DateTimeOffset]::UtcNow -lt $Context.lastQueuedAt.AddSeconds(2)) { return }
    if ($Phase -eq 'Queued') { $Context.lastQueuedAt=[DateTimeOffset]::UtcNow }
    $Context.data.phase=$Phase
    $Context.data.updatedAt=[DateTimeOffset]::UtcNow.ToString('o')
    if ($Event) {
        $Context.data.position=$Event.position;$Context.data.queuedCount=$Event.queuedCount
        $Context.data.owner=Get-WorkspaceConfirmedOwner $Context.data.lockPath
    }
    if ($null -ne $ExitCode) { $Context.data.exitCode=$ExitCode }
    Write-WorkspaceLockMetadata -Stream $Context.stream -Metadata $Context.data
    if (!$Context.wish) { return }
    do {
        $decision=Invoke-WorkspaceWishCli $Context.cli @{Action='lock-state';Id=$Context.wish.Id;Session=$Context.data.sessionId;OperationPath=$Context.path}
        if ($decision.decision -eq 'Stop') { throw 'Команда задачи отложена или отменена; исполнение не начиналось.' }
        if ($decision.decision -eq 'Wait') { Start-Sleep -Milliseconds 500 }
    } while ($decision.decision -eq 'Wait')
}
function Close-WorkspaceOperation($Context,[int]$ExitCode) {
    if (!$Context) { return }
    try {
        # Retry ONLY idempotent terminal metadata, never the command/admission.
        # Keep the original receipt lease/identity until the final callback settles.
        for ($attempt=1; $attempt -le 3; $attempt++) {
            try {
                Update-WorkspaceOperation $Context $(if ($ExitCode -eq 0) {'Completed'} else {'Failed'}) $null $ExitCode
                break
            } catch {
                if ($attempt -eq 3) { throw }
                Start-Sleep -Milliseconds (250*$attempt)
            }
        }
    }
    finally { $Context.stream.Dispose() }
}

# Addressed reconciliation never edits a wrapper receipt or executes its command.
function Get-WorkspaceProofHash($Value) {
    $bytes=[Text.Encoding]::UTF8.GetBytes(($Value | ConvertTo-Json -Depth 12 -Compress))
    $hash=[Security.Cryptography.SHA256]::Create()
    try { return ([BitConverter]::ToString($hash.ComputeHash($bytes))).Replace('-','').ToLowerInvariant() }
    finally { $hash.Dispose() }
}
function Get-WorkspaceReconciliationSystemSnapshot {
    # One bounded OS inventory for an entire connected operation scope. Access
    # failure is not an empty process tree. No polling, cleanup or stop here.
    try {
        $processes=@(Get-CimInstance Win32_Process -OperationTimeoutSec 10 -ErrorAction Stop | Select-Object -First 32769 ProcessId,ParentProcessId,CreationDate)
        if (!$processes.Count -or $processes.Count -gt 32768) { throw 'Не подтверждён полный ограниченный снимок дерева процессов.' }
        $boot=(Get-CimInstance Win32_OperatingSystem -OperationTimeoutSec 10 -ErrorAction Stop).LastBootUpTime
        if (!$boot) { throw 'Не удалось подтвердить загрузку ОС.' }
        return [pscustomobject]@{state='Known';bootAt=([DateTimeOffset]$boot).ToUniversalTime().ToString('o');processes=$processes;message=''}
    } catch { return [pscustomobject]@{state='Unknown';bootAt=$null;processes=@();message=$_.Exception.Message} }
}
function Get-WorkspaceReconciliationProcess($Record,$Snapshot) {
    if ($Snapshot.state -ne 'Known') { return 'Unknown' }
    $found=@($Snapshot.processes | Where-Object ProcessId -EQ $Record.processId)
    if (!$found.Count) { return 'Absent' }
    if ($found.Count -ne 1 -or !$found[0].CreationDate) { return 'Unknown' }
    # CIM creation time has microsecond precision, receipt FILETIME has 100ns.
    $expected=[DateTimeOffset]::Parse($Record.processStartedAt).UtcDateTime.Ticks
    $actual=([DateTimeOffset]$found[0].CreationDate).UtcDateTime.Ticks
    if (($actual-($actual%10)) -ne ($expected-($expected%10))) { return 'Reused' }
    return 'Running'
}
function Get-WorkspaceReconciliationProof($Task,[string]$RequestId,[string]$Root,$Snapshot) {
    $now=[DateTimeOffset]::UtcNow.ToString('o')
    $scope=[Collections.Generic.List[object]]::new()
    $execution='Unknown';$outcome='Unknown';$reasonCode='UnknownEvidenceUnavailable';$message='';$next='Восстановить чтение исходной операции и повторить её сверку, не команду.'
    try {
        $operations=@($Task.LockOperations | Where-Object { $_ })
        if ($RequestId -cnotmatch '^[a-f0-9]{32}$' -or $operations.Count -gt 256) { throw 'Недопустимый ID или размер истории операций.' }
        if (@($operations | Group-Object requestId | Where-Object Count -GT 1).Count) { throw 'Неоднозначная история исходных операций.' }
        $target=@($operations | Where-Object requestId -CEQ $RequestId)
        if ($target.Count -ne 1) { throw 'Исходная операция не найдена у задачи.' }
        if ($Snapshot.state -eq 'Known' -and [DateTimeOffset]::Parse($Snapshot.bootAt) -gt [DateTimeOffset]::UtcNow.AddSeconds(5)) { throw 'Время загрузки ОС находится в будущем; восстановите достоверность проверки.' }
        foreach ($op in $operations) {
            $ancestors=[Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
            $ancestor=$op
            while ($ancestor) {
                if (!$ancestors.Add([string]$ancestor.requestId)) { throw 'Циклическая связь исходных операций.' }
                $ancestor=@($operations | Where-Object requestId -CEQ $ancestor.parentRequestId | Select-Object -First 1)[0]
            }
        }
        # Reconcile the entire connected parent/child component, never just a
        # dead root while one of its registered children is still executing.
        $ids=[Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        [void]$ids.Add($RequestId)
        do {
            $changed=$false
            foreach ($op in $operations) {
                if ($ids.Contains($op.requestId) -and $op.parentRequestId) {
                    if (!@($operations | Where-Object requestId -CEQ $op.parentRequestId).Count) { throw 'Не найдена исходная родительская операция.' }
                    if ($ids.Add($op.parentRequestId)) { $changed=$true }
                }
                if ($op.parentRequestId -and $ids.Contains($op.parentRequestId) -and $ids.Add($op.requestId)) { $changed=$true }
            }
        } while ($changed)
        $byParent=@{}
        foreach ($process in $Snapshot.processes) {
            $parent=[int]$process.ParentProcessId
            if (!$byParent.ContainsKey($parent)) { $byParent[$parent]=[Collections.Generic.List[object]]::new() }
            $byParent[$parent].Add($process)
        }
        foreach ($known in @($operations | Where-Object { $ids.Contains($_.requestId) } | Sort-Object requestId)) {
            if ($known.contract -cne 'workspace-operation-v1' -or $known.requestId -cnotmatch '^[a-f0-9]{32}$' -or $known.sessionId -cne $Task.Session -or $known.hostName -cne [Environment]::MachineName -or !$known.processStartedAt) { throw 'Не подтверждена исходная identity операции.' }
            $kind=Split-Path $known.lockPath -Leaf
            if ($kind -notin @('build-test.lock','todograph-update.lock')) { throw 'Неизвестный ресурс исходной операции.' }
            $allowed=@(foreach ($base in @($Root,$Task.Worktree)) { if ($base) { [IO.Path]::GetFullPath((Join-Path $base "artifacts/$kind")) } })
            if ([IO.Path]::GetFullPath($known.lockPath) -notin $allowed) { throw 'Ресурс находится вне исходной задачи.' }
            $path=Join-Path "$($known.lockPath).operations" "$($known.requestId).json"
            $receipt=Read-WorkspaceOperation $path
            foreach ($field in @('contract','requestId','sessionId','processId','processStartedAt','hostName','lockPath','command','parentRequestId','createdAt')) {
                if ([string]$receipt.$field -cne [string]$known.$field) { throw "Изменилась identity исходной операции ($field)." }
            }
            $started=[DateTimeOffset]::Parse($receipt.processStartedAt)
            $created=[DateTimeOffset]::Parse($receipt.createdAt)
            $updated=[DateTimeOffset]::Parse($receipt.updatedAt)
            if ($receipt.processId -le 0 -or $started -gt $created -or $created -gt $updated -or $updated -gt [DateTimeOffset]::UtcNow.AddSeconds(5)) { throw 'Не подтверждены PID/start-time или времена исходной receipt.' }
            if ($receipt.phase -notin @('Created','Queued','Acquired','Delegating','Executing','Completed','Failed')) { throw 'Недопустимая фаза исходной receipt.' }
            $rank=@{Created=0;Queued=1;Acquired=2;Delegating=3;Executing=3;Completed=4;Failed=4}
            if (!$rank.ContainsKey([string]$known.phase) -or $rank[$receipt.phase] -lt $rank[$known.phase] -or ($rank[$receipt.phase] -eq $rank[$known.phase] -and $receipt.phase -cne $known.phase) -or ($known.phase -in @('Completed','Failed') -and $receipt.exitCode -ne $known.exitCode)) { throw 'Исходный lifecycle изменился назад или потерял terminal result.' }
            if ($receipt.phase -in @('Completed','Failed') -and (($receipt.exitCode -isnot [int] -and $receipt.exitCode -isnot [long]) -or $receipt.exitCode -lt [int]::MinValue -or $receipt.exitCode -gt [int]::MaxValue -or ($receipt.phase -eq 'Completed' -and $receipt.exitCode -ne 0) -or ($receipt.phase -eq 'Failed' -and $receipt.exitCode -eq 0))) { throw 'Terminal receipt не подтверждает exitCode.' }
            $process=Get-WorkspaceReconciliationProcess $receipt $Snapshot
            $descendants=[Collections.Generic.List[object]]::new()
            $parents=[Collections.Generic.HashSet[int]]::new();[void]$parents.Add([int]$receipt.processId)
            $pending=[Collections.Generic.Queue[int]]::new();$pending.Enqueue([int]$receipt.processId)
            while ($pending.Count) {
                foreach ($child in $byParent[$pending.Dequeue()]) {
                    if ($child -and $parents.Add([int]$child.ProcessId)) {
                        if ($parents.Count -gt 4096) { throw 'Превышен лимит потомков исходного scope.' }
                        # A reused PID cannot lend its descendants to the old
                        # command. It is an ambiguity, never evidence of safety.
                        $descendants.Add([ordered]@{pid=$child.ProcessId;startedAt=([DateTimeOffset]$child.CreationDate).ToUniversalTime().ToString('o')})
                        $pending.Enqueue([int]$child.ProcessId)
                    }
                }
            }
            $entry=[ordered]@{requestId=$receipt.requestId;parentRequestId=$receipt.parentRequestId;receiptHash=(Get-WorkspaceProofHash $receipt);phase=$receipt.phase;exitCode=$receipt.exitCode;lease=(Get-WorkspaceLeaseState $path);process=$process;descendants=@($descendants.ToArray() | Sort-Object pid,startedAt);createdAt=$receipt.createdAt}
            if ($known.phase -cin @('Executing','Delegating') -and $receipt.phase -cin @('Completed','Failed')) { $entry.callbackPendingFrom=$known.phase }
            $scope.Add($entry)
        }
        if ($Snapshot.state -ne 'Known') { throw "Не удалось проверить процессы/ОС: $($Snapshot.message)" }
        if (@($scope | Where-Object { $_.lease -eq 'Unknown' -or $_.process -in @('Unknown','Reused') }).Count) { throw 'Lease или process identity не подтверждены; guard сохранён.' }
        $targetProof=@($scope | Where-Object requestId -CEQ $RequestId)[0]
        if ($targetProof.phase -in @('Completed','Failed')) { $outcome=$targetProof.phase }
        if (@($scope | Where-Object { $_.lease -eq 'Held' -or $_.process -eq 'Running' -or $_.descendants.Count }).Count) {
            $execution='Running';$reasonCode='LiveScope';$message='Живой owner, child или lease: дальнейшее выполнение возможно.'
            $next='Дождаться исходного выполнения и повторить сверку по тому же ID; переход не останавливает процессы.'
        } else {
            $boot=[DateTimeOffset]::Parse($Snapshot.bootAt)
            $afterBoot=@($scope | Where-Object { [DateTimeOffset]::Parse($_.createdAt) -ge $boot })
            $preEffect=@($scope | Where-Object { $_.phase -notin @('Created','Queued','Acquired') })
            if (!$afterBoot.Count -or !$preEffect.Count) {
                $execution='Quiescent';$reasonCode='LocalExecutionExcluded'
                if (!$preEffect.Count) { $outcome='InterruptedBeforeExecution' }
                $message='Дальнейшее локальное выполнение исходного scope исключено; это не подтверждает успех команды.'
                $next='Сохранить сверку; затем выполнить нужный штатный переход задачи. Не повторять исходную команду автоматически.'
            } else {
                $message='Wrapper/lease отсутствуют, но legacy receipt не учитывает всех потомков; полный scope не подтверждён.'
                $next='Нужно проверяемое свидетельство завершения всего исходного scope. Более поздняя загрузка ОС может исключить дальнейшее локальное выполнение, но не доказывает исход; перезагрузка автоматически не выполняется.'
                if (!@($scope | Where-Object { $_.phase -notin @('Executing','Delegating') }).Count -and !@($operations | Where-Object { $ids.Contains($_.requestId) -and [DateTimeOffset]::Parse($_.processStartedAt) -lt $boot }).Count) {
                    $reasonCode='LegacyScopeIncomplete'
                    $next='После inspect-operation владелец может явно выбрать resolve-interrupted с ExpectedRevision, Reason и AcceptUnknownScope; исход останется Unknown, автоматический повтор запрещён.'
                } elseif ($targetProof.callbackPendingFrom -and !@($scope | Where-Object { $_.phase -cnotin @('Completed','Failed') }).Count -and !@($operations | Where-Object { $ids.Contains($_.requestId) -and [DateTimeOffset]::Parse($_.processStartedAt) -lt $boot }).Count) {
                    $reasonCode='TerminalCallbackIncomplete'
                    $next='Потеряна завершающая запись очереди. Только адресное решение recover-terminal-callback с ExpectedRevision, Reason и AcceptUnknownScope; terminal outcome сохраняется, исторический scope не доказан, повтор команды запрещён.'
                }
            }
        }
    } catch { $execution='Unknown';$reasonCode='UnknownEvidenceUnavailable';$message=$_.Exception.Message }
    $proof=[ordered]@{taskId=$Task.Id;sessionId=$Task.Session;branch=$Task.Branch;worktree=$Task.Worktree;requestId=$RequestId;executionState=$execution;outcome=$outcome;scope=@($scope.ToArray());systemState=$Snapshot.state;bootAt=$Snapshot.bootAt;message=$message}
    $fingerprint=Get-WorkspaceProofHash $proof
    $revision=Get-WorkspaceProofHash ([ordered]@{proof=$fingerprint;status=$Task.Status})
    return [pscustomobject]@{contract='workspace-reconciliation-v1';requestId=$RequestId;revision=$revision;proofFingerprint=$fingerprint;checkedAt=$now;executionState=$execution;outcome=$outcome;reasonCode=$reasonCode;transitionEligible=($execution -eq 'Quiescent');message=$message;nextAction=$next;scope=@($scope.ToArray())}
}
function Get-WorkspaceOwnerResolution($Task,$Proof) {
    return @($Task.OperationResolutions | Where-Object {
        $_.contract -ceq 'workspace-interruption-resolution-v1' -and $_.requestId -ceq $Proof.requestId -and
        $_.ownerSession -ceq $Task.Session -and $_.decision -ceq 'InterruptedUnknown' -and $_.acceptUnknownScope -eq $true -and
        $_.reasonCode -ceq 'LegacyScopeIncomplete' -and $Proof.reasonCode -ceq 'LegacyScopeIncomplete' -and
        $_.sourceProofFingerprint -ceq $Proof.proofFingerprint
    } | Select-Object -Last 1)[0]
}
function Get-WorkspaceCallbackRecovery($Task,$Proof) {
    return @($Task.OperationCallbackRecoveries | Where-Object {
        $_.contract -ceq 'workspace-terminal-callback-recovery-v1' -and $_.requestId -ceq $Proof.requestId -and
        $_.ownerSession -ceq $Task.Session -and $_.decision -ceq 'AcceptTerminalCallback' -and $_.acceptUnknownScope -eq $true -and
        $_.reasonCode -ceq 'TerminalCallbackIncomplete' -and $Proof.reasonCode -ceq 'TerminalCallbackIncomplete' -and
        $_.outcome -ceq $Proof.outcome -and $_.sourceProofFingerprint -ceq $Proof.proofFingerprint
    } | Select-Object -Last 1)[0]
}
function Test-WorkspaceReconciledTransition($Task,$Operation,[string]$Root) {
    $saved=@($Task.OperationReconciliations | Where-Object { $_.transitionEligible -and @($_.scope | Where-Object requestId -CEQ $Operation.requestId).Count } | Select-Object -Last 1)
    $resolution=@($Task.OperationResolutions | Where-Object { $_.coveredRequestIds -ccontains $Operation.requestId } | Select-Object -Last 1)
    $callback=@($Task.OperationCallbackRecoveries | Where-Object { $_.coveredRequestIds -ccontains $Operation.requestId } | Select-Object -Last 1)
    if (!$saved.Count -and !$resolution.Count -and !$callback.Count) { return $false }
    $snapshot=Get-WorkspaceReconciliationSystemSnapshot
    if ($saved.Count) {
        $current=Get-WorkspaceReconciliationProof $Task $saved[0].requestId $Root $snapshot
        if ($current.transitionEligible -and $saved[0].proofFingerprint -ceq $current.proofFingerprint) { return $true }
    }
    if ($resolution.Count) {
        $current=Get-WorkspaceReconciliationProof $Task $resolution[0].requestId $Root $snapshot
        if ($null -ne (Get-WorkspaceOwnerResolution $Task $current)) { return $true }
    }
    if ($callback.Count) {
        $current=Get-WorkspaceReconciliationProof $Task $callback[0].requestId $Root $snapshot
        return $null -ne (Get-WorkspaceCallbackRecovery $Task $current)
    }
    return $false
}
