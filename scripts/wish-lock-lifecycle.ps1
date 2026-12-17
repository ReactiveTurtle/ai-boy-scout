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
                        if ($tasks[0].Status -ne 'active') { throw 'Для новой команды задачи нужен active; нельзя обойти её блокировку.' }
                        $context.wish=$tasks[0];$context.cli=$cli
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
    try { Update-WorkspaceOperation $Context $(if ($ExitCode -eq 0) {'Completed'} else {'Failed'}) $null $ExitCode }
    finally { $Context.stream.Dispose() }
}
