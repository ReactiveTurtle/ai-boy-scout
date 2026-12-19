#requires -Version 7.5
param(
    [ValidateSet('list','status','add','claim','bind','wait','resume','finish','review','block','check-block','observe-block','defer','cancel','prepare-resume','delivery','lock-state','inspect-operation','reconcile-operation','resolve-interrupted')][string]$Action='list',
    [string]$Reservation,
    [int]$Id, [string]$Title, [string]$Description, [string]$Status,
    [string]$Agent, [string]$Session=$env:OPENCODE_SESSION_ID,
    [string]$Reason, [int[]]$DependsOn=@(), [string]$ExpectedBlock,
    [string]$IdleMessage, [ValidateSet('Sending','Sent','Unknown','NotSent')][string]$DeliveryState,
    [string]$OperationPath,
    [string]$RequestId, [string]$ExpectedRevision, [switch]$AcceptUnknownScope,
    [switch]$Json, [ValidateRange(1,100)][int]$Limit=20, [ValidateRange(0,100000)][int]$Offset=0
)
$ErrorActionPreference='Stop'
. "$PSScriptRoot/workspace-lock.ps1"
. "$PSScriptRoot/wish-lock-lifecycle.ps1"
function GitAt($dir) {
    $result = & git -C $dir @args
    if ($LASTEXITCODE) { throw "Git failed: $args" }
    $result
}
$root = [IO.Path]::GetFullPath((Split-Path (GitAt $PSScriptRoot rev-parse --path-format=absolute --git-common-dir)))
$queue = Join-Path $root '.agent-work/wishes'
[void][IO.Directory]::CreateDirectory($queue)
if ($Json -and $Action -notin @('list','status','check-block','lock-state','inspect-operation','reconcile-operation','resolve-interrupted')) { throw 'JSON supports list/status/check-block and typed operation responses.' }
if ($Json) { [Console]::OutputEncoding=[Text.UTF8Encoding]::new($false) } # Stable CLI transport, independent of the inherited Windows console code page.
if ($Action -eq 'status') {
    # Release the existing registry lock before process/Task Scheduler reads.
    $snapshot=@(& $PSCommandPath list)
    . (Join-Path $PSScriptRoot 'wish-pool-status.ps1')
    $view=Get-WishPoolStatus -Root $root -Items $snapshot -Limit $Limit -Offset $Offset -Status $Status -Id $Id
    if ($Json) { ConvertTo-Json -InputObject $view -Depth 8 -Compress } else { $view }
    return
}
function SaveWish($item, $state, [switch]$RecordEvent, [string]$PreviousAgent) {
    if ($item.Status -cne $state -or $RecordEvent) {
        $eventReason=if ($Reason) { $Reason } elseif ($state -eq 'blocked') { $item.Block.reason } else { '' }
        $event=[pscustomobject]@{at=[DateTimeOffset]::UtcNow.ToString('o');from=$item.Status;to=$state;session=$item.Session;reason=$eventReason;blockId=$item.Block.id;blockKind=$item.Block.kind;dependsOn=@($item.Block.dependsOn)}
        if ($PreviousAgent -and $PreviousAgent -cne $item.Agent) {
            $event | Add-Member NoteProperty slotTransfer ([pscustomobject]@{from=$PreviousAgent;to=$item.Agent;reason='Свободный слот существующего dispatcher';operation=$Action})
        }
        $previous=if ($item.History) { @($item.History) } else { @() }
        $item | Add-Member -Force NoteProperty History (@($previous)+$event)
        $item | Add-Member -Force NoteProperty StateReason $eventReason
    }
    $slug = ($item.Title -replace '[^\p{L}\p{Nd}]+','-').Trim('-')
    $name = '{0:D6}-{1}-{2}.json' -f $item.Id,$state,$slug.Substring(0,[Math]::Min(48,$slug.Length))
    $target = Join-Path $queue $name
    $temp = Join-Path $queue ([guid]::NewGuid().ToString()+'.tmp')
    # The filename alone owns state. Publish metadata before the atomic transition.
    [IO.File]::WriteAllText($temp,($item | Select-Object * -ExcludeProperty Status,File | ConvertTo-Json -Depth 12))
    if ($item.File) {
        [IO.File]::Move($temp,$item.File,$true)
        if ($target -cne $item.File) { [IO.File]::Move($item.File,$target) }
    } else { [IO.File]::Move($temp,$target) }
    $item.File=$target
    $item.Status=$state
    $item
}
function RequireMain {
    if ((GitAt $root branch --show-current) -cne 'main' -or (GitAt $root status --porcelain)) {
        throw 'Нужна чистая основная копия на main. Сохраните изменения перед продолжением.'
    }
}
$timer=[Diagnostics.Stopwatch]::StartNew()
do {
    $guard=Open-WorkspaceLockFile (Join-Path $queue 'registry.lock') None
    if (!$guard) {
        if ($timer.Elapsed.TotalSeconds -gt 30) { throw 'Реестр занят, повторите команду' }
        Start-Sleep -Milliseconds 80
    }
} until ($guard)
try {
    $items = @(foreach ($f in Get-ChildItem -LiteralPath $queue -Filter '*.json' -File | Sort-Object Name -Descending) {
        if ($f.Name -cnotmatch '^(\d{6})-(new|active|waiting|blocked|deferred|cancelled|review|done)-') { throw "Invalid name: $f" }
        $row = [IO.File]::ReadAllText($f.FullName) | ConvertFrom-Json -DateKind String
        if ($row.Id -ne [int]$Matches[1]) { throw "Invalid ID: $f" }
        $row | Add-Member Status $Matches[2] -PassThru | Add-Member File $f.FullName -PassThru
    })
    if ($items | Group-Object Id | Where-Object Count -gt 1) { throw 'Duplicate wish ID' }
    function TestWishDependencies($subject, [int[]]$dependencies) {
        $observed=[DateTimeOffset]::UtcNow.ToString('o')
        try {
            if (!$dependencies.Count -or $dependencies.Count -gt 32) { throw 'Укажите от 1 до 32 зависимостей.' }
            # Traverse only the reachable graph. A terminal/unknown edge is not success.
            $visiting=[Collections.Generic.HashSet[int]]::new()
            $visited=[Collections.Generic.HashSet[int]]::new()
            function Visit([int]$node, [int]$depth) {
                if ($depth -gt 64) { throw 'Граф зависимостей слишком глубокий; уточните зависимости.' }
                if ($visiting.Contains($node)) { throw "Циклическая зависимость с №$node." }
                if ($visited.Contains($node)) { return }
                [void]$visiting.Add($node)
                $row=$items | Where-Object Id -eq $node
                if (!$row) { throw "Зависимость №$node не найдена." }
                if ($node -ne $subject.Id -and $row.Status -in @('cancelled','review')) { throw "Зависимость №$node не может подтвердить интеграцию ($($row.Status))." }
                if ($node -ne $subject.Id -and $row.Status -eq 'done') {
                    if ($row.Commit -cnotmatch '^[a-f0-9]{40,64}$') { throw "У №$node нет проверяемого коммита интеграции." }
                    & git -C $root merge-base --is-ancestor $row.Commit refs/heads/main 2>$null
                    if ($LASTEXITCODE -ne 0) { throw "Коммит №$node не подтверждён в main." }
                }
                $edges=if ($node -eq $subject.Id) { $dependencies } elseif ($row.Status -in @('blocked','deferred') -or ($row.Status -eq 'waiting' -and $row.WaitReturnState -eq 'blocked')) { @($row.Block.dependsOn) } else { @() }
                foreach ($edge in $edges) { Visit ([int]$edge) ($depth+1) }
                [void]$visiting.Remove($node);[void]$visited.Add($node)
            }
            Visit ([int]$subject.Id) 0
            $pending=@(foreach ($dependency in $dependencies) { if (($items | Where-Object Id -eq $dependency).Status -ne 'done') { $dependency } })
            if ($pending.Count) { return [pscustomobject]@{state='Pending';checkedAt=$observed;message="Ожидается интеграция: $($pending -join ', ').";nextAction='Дождаться интеграции зависимостей в main.'} }
            return [pscustomobject]@{state='Ready';checkedAt=$observed;message='Интеграция зависимостей подтверждена.';nextAction='Проверить сессию, worktree и свободный слот перед продолжением.'}
        } catch { return [pscustomobject]@{state='Unknown';checkedAt=$observed;message=$_.Exception.Message;nextAction='Исправить зависимости или восстановить проверку; затем повторить.'} }
    }
    if ($Action -eq 'list') {
        $rows=@($items | Where-Object { (!$Status -or $_.Status -eq $Status) -and (!$Agent -or $_.Agent -eq $Agent) -and (!$Id -or $_.Id -eq $Id) } |
            Select-Object Id,Status,Agent,Title,Session,Description,Branch,Worktree,Commit,Block,ResumeDelivery,LockOperations,OperationReconciliations,OperationResolutions,StateReason,History,File)
        if ($Json) { ConvertTo-Json -InputObject $rows -Depth 12 -Compress } else { $rows }
        return
    }
    if ($Action -eq 'add') {
        if ($Title -notmatch '[\p{L}\p{Nd}]') { throw 'Укажите -Title' }
        $duplicate=$items | Where-Object { $_.Title -eq $Title -and $_.Description -eq $Description -and $_.Status -in 'new','active','waiting','blocked','deferred' } | Select-Object -First 1
        if ($duplicate) { return $duplicate }
        $next=1+[int]$items[0].Id
        if ($next -gt 999999) { throw 'ID limit' }
        SaveWish ([pscustomobject]@{Id=$next;Title=$Title;Description=$Description;Agent='';Session='';Branch='';Worktree='';Commit='';File='';Status=''}) new
        return
    }
    $task=$items | Where-Object Id -eq $Id
    if (!$task) { throw 'Укажите существующий -Id' }
    if ($Action -eq 'check-block') {
        if (!$task.Block -or $task.Status -notin @('blocked','deferred')) { throw 'У задачи нет действующей блокировки.' }
        $check=if ($task.Block.kind -eq 'wish-dependency') { TestWishDependencies $task @($task.Block.dependsOn) } else { Get-WorkspaceOperationObservation $task.Block.operationPath }
        if ($Json) { ConvertTo-Json -InputObject $check -Depth 6 -Compress } else { $check }
        return
    }
    if (!$Session) { throw 'Укажите -Session' }
    $key='wish-{0:D6}' -f $Id
    $tree=Join-Path (Split-Path $root) "$(Split-Path $root -Leaf)-$key"
    $branch="wishes/$key"
    $active=@($items | Where-Object Status -eq active)
    function GetWishAdmissionSlot {
        # registry.lock is held: selection and the following SaveWish are one
        # owner transaction. Agent is a slot, never the native session owner.
        if ($active.Count -ge 3 -or $active.Session -ccontains $Session) { return }
        if ($active.Agent -notcontains $task.Agent) { return $task.Agent }
        if ($task.Agent -cmatch '^pool-[123]$') {
            return @('pool-1','pool-2','pool-3' | Where-Object { $active.Agent -notcontains $_ } | Select-Object -First 1)[0]
        }
        # Historical non-pool assignments are not implicitly transferred.
    }
    function AssertWishTransition {
        # Called under registry.lock, including the early question-return path.
        # A historical task status cannot waive possible execution or delivery.
        if ($task.ResumeDelivery.state -in @('Prepared','Sending','Unknown')) { throw 'Сначала сверьте исходную доставку: выполнение ещё возможно, слот нельзя освободить вслепую.' }
        if ($task.OperationResolutions -and ($task.Worktree -ne $tree -or $task.Branch -cne $branch -or (GitAt $tree branch --show-current) -cne $branch)) { throw 'Не совпадает исходный worktree или ветка решения владельца.' }
        foreach ($operation in @($task.LockOperations | Where-Object { $_.phase -in @('Executing','Delegating') })) {
            if (!(Test-WorkspaceReconciledTransition $task $operation $root)) { throw "Исходная команда выполняется либо её исход неизвестен. Выполните inspect-operation -Id $Id -Session $Session -RequestId $($operation.requestId). Для Quiescent — reconcile-operation; только для LegacyScopeIncomplete — явное решение resolve-interrupted с ExpectedRevision, Reason и AcceptUnknownScope. Переход не останавливает процесс и не повторяет команду." }
        }
    }
    if ($Action -eq 'resume' -and $task.Status -eq 'waiting' -and $task.WaitReturnState -in @('blocked','deferred')) {
        if ($task.Session -cne $Session) { throw 'Не совпадает владелец' }
        AssertWishTransition
        $returnState=$task.WaitReturnState
        $task | Add-Member -Force NoteProperty WaitReturnState ''
        SaveWish $task $returnState
        return
    }
    if ($Action -eq 'review' -and $task.Status -eq 'new') {
        $task.Agent=$Agent; $task.Session=$Session
        SaveWish $task review
        return
    }
    if ($Action -in 'claim','resume','prepare-resume') {
        if ($active.Count -ge 3 -or $active.Session -ccontains $Session) { throw 'Нет свободного места или сессия занята' }
        # Releasing an executor slot must not turn a single contended resource
        # into unbounded native-session/process fan-out. A resource waiter keeps
        # an issued reservation; dependency-only idle sessions do not.
        $resourceWaits=@($items | Where-Object { $_.Status -eq 'blocked' -and $_.Block.kind -in @('build-test.lock','todograph-update.lock') })
        $alreadyIssued=$task.Status -eq 'blocked' -and $task.Block.kind -in @('build-test.lock','todograph-update.lock')
        if (!$alreadyIssued -and $active.Count+$resourceWaits.Count -ge 9) { throw 'Лимит выданных исполнений (9): дождитесь завершения исходной команды или явно отложите ещё ожидающую. Новая сессия/заявка не создавалась.' }
    }
    if ($Action -eq 'claim') {
        if ($task.Status -ne 'new' -or !$Agent -or $active.Agent -contains $Agent -or $items.Session -ccontains $Session) { throw 'Задача, агент или сессия недоступны' }
        # A linked checkout reads the committed tree, never the main working files.
        if ((GitAt $root branch --show-current) -cne 'main') { throw 'Основная копия должна быть на main' }
        GitAt $root -c branch.autoSetupMerge=false worktree add -q --no-track -b $branch $tree main | Out-Host
        if (GitAt $tree for-each-ref '--format=%(upstream)' "refs/heads/$branch") { throw 'Unexpected upstream' }
        $task.Agent=$Agent; $task.Session=$Session; $task.Branch=$branch; $task.Worktree=$tree
        SaveWish $task active
        return
    }
    if ($Action -eq 'bind' -and $task.Status -eq 'active' -and $Reservation -cmatch '^pool-[a-f0-9]{32}$' -and $task.Session -ceq $Reservation -and $Session -cmatch '^ses_[a-zA-Z0-9]+$' -and $items.Session -cnotcontains $Session) {
        $task.Session=$Session
        SaveWish $task active
        return
    }
    if ($task.Session -cne $Session) { throw 'Не совпадает владелец' }
    if ($Action -in @('inspect-operation','reconcile-operation','resolve-interrupted')) {
        if ($RequestId -cnotmatch '^[a-f0-9]{32}$') { throw 'Укажите исходный -RequestId из истории задачи.' }
        if ($task.Worktree -ne $tree -or $task.Branch -cne $branch -or (GitAt $tree branch --show-current) -cne $branch) { throw 'Не совпадает исходный worktree или ветка; восстановите identity перед сверкой.' }
        if (@($task.LockOperations | Where-Object requestId -CEQ $RequestId).Count -ne 1) { throw 'Исходная операция не найдена или неоднозначна.' }
        $snapshot=Get-WorkspaceReconciliationSystemSnapshot
        $proof=Get-WorkspaceReconciliationProof $task $RequestId $root $snapshot
        if ($Action -eq 'resolve-interrupted') {
            if (!$AcceptUnknownScope -or [string]::IsNullOrWhiteSpace($Reason) -or $Reason.Length -gt 2000) { throw 'Нужны явные -AcceptUnknownScope и -Reason (до 2000 символов): историческая полнота scope не доказана; исход Unknown.' }
            $resolutions=@($task.OperationResolutions | Where-Object { $_ })
            $existing=@($resolutions | Where-Object { $_.coveredRequestIds -ccontains $RequestId } | Select-Object -Last 1)
            if ($existing.Count) {
                if ($existing[0].requestId -cne $RequestId -or $existing[0].originalRevision -cne $ExpectedRevision -or $existing[0].reason -cne $Reason -or !(Get-WorkspaceOwnerResolution $task $proof)) { throw 'Решение уже существует либо свидетельства изменились; сверьте original inspect/list. Новое решение и повтор команды не создавались.' }
                $resolution=$existing[0]
            } else {
                if ($ExpectedRevision -cnotmatch '^[a-f0-9]{64}$' -or $ExpectedRevision -cne $proof.revision) { throw 'Наблюдение изменилось. Повторите inspect-operation по исходному ID; команда не повторялась.' }
                if ($proof.reasonCode -cne 'LegacyScopeIncomplete') { throw 'Разрешён только LegacyScopeIncomplete при подтверждённых Absent/Free; остальные guards не отменяются.' }
                if ($resolutions.Count -ge 1024) { throw 'Лимит истории решений; сохраните историю и согласуйте продолжение.' }
                $resolution=[pscustomobject][ordered]@{contract='workspace-interruption-resolution-v1';requestId=$RequestId;coveredRequestIds=@($proof.scope.requestId);ownerSession=$Session;sequence=($resolutions.Count+1);resolvedAt=[DateTimeOffset]::UtcNow.ToString('o');originalRevision=$ExpectedRevision;sourceProofFingerprint=$proof.proofFingerprint;reasonCode=$proof.reasonCode;reason=$Reason;acceptUnknownScope=$true;decision='InterruptedUnknown';outcome='Unknown';historicalScopeProven=$false;warning='Прервано; исход неизвестен; закрыто владельцем. Историческая полнота scope не доказана.'}
                $task | Add-Member -Force NoteProperty OperationResolutions (@($resolutions)+$resolution)
                SaveWish $task $task.Status | Out-Null
            }
            if ($Json) { ConvertTo-Json -InputObject $resolution -Depth 12 -Compress } else { $resolution }
            return
        }
        $history=@($task.OperationReconciliations | Where-Object { $_ })
        $previous=@($history | Where-Object { $_.requestId -ceq $RequestId -and $_.revision -ceq $proof.revision } | Select-Object -Last 1)
        $currentReasonCode=$proof.reasonCode
        if ($Action -eq 'reconcile-operation') {
            if ($ExpectedRevision -cnotmatch '^[a-f0-9]{64}$' -or $ExpectedRevision -cne $proof.revision) { throw 'Наблюдение изменилось. Повторите inspect-operation по исходному ID; команда не повторялась.' }
            if (!$previous.Count) {
                if ($history.Count -ge 1024) { throw 'Лимит истории сверок; сохраните историю и согласуйте продолжение.' }
                $proof | Add-Member NoteProperty sequence ($history.Count+1)
                $task | Add-Member -Force NoteProperty OperationReconciliations (@($history)+$proof)
                SaveWish $task $task.Status | Out-Null
            } else { $proof=$previous[0] }
        }
        $proof | Add-Member -Force NoteProperty persisted ($Action -eq 'reconcile-operation' -or $previous.Count -gt 0)
        $proof | Add-Member -Force NoteProperty reasonCode $currentReasonCode
        $resolution=Get-WorkspaceOwnerResolution $task $proof
        $lastResolution=@($task.OperationResolutions | Where-Object { $_.coveredRequestIds -ccontains $RequestId } | Select-Object -Last 1)[0]
        if (!$resolution -and $lastResolution -and $lastResolution.requestId -cne $RequestId) {
            $rootProof=Get-WorkspaceReconciliationProof $task $lastResolution.requestId $root $snapshot
            $resolution=Get-WorkspaceOwnerResolution $task $rootProof
        }
        $proof | Add-Member -Force NoteProperty lastResolution $lastResolution
        $proof | Add-Member -Force NoteProperty transitionAllowed ([bool]($proof.transitionEligible -or $resolution))
        $proof | Add-Member -Force NoteProperty transitionBasis $(if ($resolution) {'OwnerResolution'} elseif ($proof.transitionEligible) {'QuiescenceProof'} else {'None'})
        $proof | Add-Member -Force NoteProperty historicalScopeProven $(if ($resolution) {$false} else {$null})
        if ($Json) { ConvertTo-Json -InputObject $proof -Depth 12 -Compress } else { $proof }
        return
    }
    if ($Action -eq 'lock-state') {
        $op=Read-WorkspaceOperation $OperationPath
        if ($op.contract -cne 'workspace-operation-v1' -or $op.requestId -cnotmatch '^[a-f0-9]{32}$' -or $op.sessionId -cne $Session -or !(Test-WorkspaceProcessIdentity $op) -or (Get-WorkspaceLeaseState $OperationPath) -ne 'Held') { throw 'Не подтверждён исходный lifecycle команды.' }
        $kind=Split-Path $op.lockPath -Leaf
        if ($kind -notin @('build-test.lock','todograph-update.lock')) { throw 'Неизвестный ресурс блокировки.' }
        $allowed=@(foreach ($base in @($root,$task.Worktree)) { if ($base) { [IO.Path]::GetFullPath((Join-Path $base "artifacts/$kind")) } })
        if ([IO.Path]::GetFullPath($op.lockPath) -notin $allowed -or [IO.Path]::GetFullPath($OperationPath) -ne [IO.Path]::GetFullPath((Join-Path "$($op.lockPath).operations" "$($op.requestId).json"))) { throw 'Lifecycle находится вне ресурса задачи.' }
        if ($op.command.Length -gt 32768 -or $op.phase -notin @('Queued','Acquired','Delegating','Executing','Completed','Failed')) { throw 'Недопустимый lifecycle команды.' }
        $known=@($task.LockOperations | Where-Object requestId -CEQ $op.requestId | Select-Object -First 1)[0]
        foreach ($resolution in @($task.OperationResolutions | Where-Object { $_.decision -ceq 'InterruptedUnknown' -and $_.outcome -ceq 'Unknown' })) {
            $originals=@($task.LockOperations | Where-Object { $resolution.coveredRequestIds -ccontains $_.requestId })
            if ($resolution.coveredRequestIds -cnotcontains $op.requestId -and @($originals | Where-Object command -CEQ $op.command).Count) { throw 'Точный повтор исходной Unknown-команды под новым UUID запрещён. Решение владельца разрешает управление задачей, не retry; отдельный human retry contract не реализован.' }
        }
        if ($known -and ($known.command -cne $op.command -or $known.processId -ne $op.processId -or $known.processStartedAt -cne $op.processStartedAt -or $known.lockPath -cne $op.lockPath)) { throw 'Изменилась identity исходной команды.' }
        if (!$known -and @($task.LockOperations).Count -ge 256) { throw 'Лимит истории команд задачи; сохраните результат и согласуйте продолжение.' }
        $rest=@($task.LockOperations | Where-Object { $_ -and $_.requestId -cne $op.requestId })
        $task | Add-Member -Force NoteProperty LockOperations (@($rest)+$op)
        $observation=Get-WorkspaceOperationObservation $OperationPath
        $target=$task.Status;$decision='Continue';$previousAgent=''
        if ($op.phase -in @('Queued','Acquired','Delegating','Executing') -and $task.Status -in @('deferred','cancelled','waiting')) {
            if ($op.phase -in @('Delegating','Executing')) { throw 'Нельзя начать команду после ожидания/отмены.' }
            $decision='Stop'
        } elseif ($op.phase -eq 'Queued') {
            if ($task.Status -notin @('active','blocked') -or ($task.Status -eq 'blocked' -and $task.Block.id -cne $op.requestId)) { throw 'Новая команда не может обойти действующую блокировку.' }
            $task | Add-Member -Force NoteProperty Block ([pscustomobject]@{id=$op.requestId;kind=$kind;reason=$(if ($kind -eq 'build-test.lock') {'Ожидание очереди сборок и тестов.'} else {'Ожидание очереди обновления приложения.'});dependsOn=@();createdAt=$op.createdAt;operationPath=$OperationPath;observation=$observation})
            $otherExecuting=@(foreach ($other in @($rest | Where-Object phase -EQ 'Executing')) {
                if (!(Test-WorkspaceReconciledTransition $task $other $root)) { $other }
            })
            $target=if ($otherExecuting.Count) { 'active' } else { 'blocked' }
        } elseif ($op.phase -eq 'Acquired') {
            if ($task.Status -notin @('active','blocked') -or ($task.Status -eq 'blocked' -and $task.Block.id -cne $op.requestId)) { throw 'Действующая блокировка или назначение изменились.' }
            if ($task.Status -eq 'blocked') {
                if ($task.ResumeDelivery.state -in @('Prepared','Sending','Unknown')) { throw 'Сначала сверьте исходную доставку; смена слота не разрешает повторное исполнение.' }
                $slot=GetWishAdmissionSlot
                if (!$slot) {
                    $decision='Wait';$observation.nextAction='Ресурс получен; ожидать свободный слот исполнителя, не повторять команду.'
                } else {
                    if ($task.Worktree -ne $tree -or $task.Branch -cne $branch -or (GitAt $tree branch --show-current) -cne $branch) { throw 'Не совпадает worktree перед допуском команды.' }
                    $previousAgent=$task.Agent;$task.Agent=$slot
                    $target='active'
                }
            }
        } elseif ($op.phase -in @('Delegating','Executing') -and $task.Status -ne 'active') { throw 'Перед исполнением команды не получен слот.' }
        if ($task.Block.id -ceq $op.requestId) { $task.Block.observation=$observation }
        SaveWish $task $target -PreviousAgent $previousAgent | Out-Null
        $response=[pscustomobject]@{decision=$decision;requestId=$op.requestId;status=$target}
        if ($Json) { ConvertTo-Json -InputObject $response -Compress } else { $response }
        return
    }
    if ($Action -eq 'observe-block') {
        if ($task.Status -ne 'blocked' -or !$ExpectedBlock -or $task.Block.id -cne $ExpectedBlock -or $task.Block.kind -ne 'wish-dependency') { throw 'Блокировка изменилась.' }
        $task.Block.observation=TestWishDependencies $task @($task.Block.dependsOn)
        SaveWish $task blocked
        return
    }
    if ($Action -eq 'delivery') {
        if (!$ExpectedBlock -or $task.Block.id -cne $ExpectedBlock -or $task.ResumeDelivery.blockId -cne $ExpectedBlock -or !$DeliveryState) { throw 'Не совпадает исходная доставка.' }
        if ($task.Status -notin @('active','blocked') -or $task.ResumeDelivery.state -notin @('Prepared','Sending','Unknown','Sent')) { throw 'Доставка больше не ожидается.' }
        if ($DeliveryState -in @('Sending','NotSent') -and $task.ResumeDelivery.state -ne 'Prepared') { throw 'Повторная передача или отказ после возможной отправки запрещены.' }
        if ($task.ResumeDelivery.state -eq 'Sent' -and $DeliveryState -ne 'Sent') { throw 'Подтверждённую доставку нельзя сделать неопределённой.' }
        $task.ResumeDelivery.state=$DeliveryState
        $task.ResumeDelivery.updatedAt=[DateTimeOffset]::UtcNow.ToString('o')
        $target=$task.Status
        if ($DeliveryState -eq 'NotSent') {
            $Reason='Продолжение не отправлено: состояние сессии изменилось до передачи. Откройте исходную сессию для проверки.'
            $target='waiting'
        }
        if ($DeliveryState -eq 'Unknown') {
            $task.Block.observation=[pscustomobject]@{state='Unknown';checkedAt=$task.ResumeDelivery.updatedAt;message='Исходная доставка продолжения не подтверждена.';nextAction='Сверить исходный message ID в сессии; не повторять отправку и не освобождать слот до сверки.'}
            # Execution may already have been admitted by native. Keep the slot
            # reserved until read-only reconciliation; uncertainty is not idle.
        }
        SaveWish $task $target
        return
    }
    if ($task.Status -eq 'active' -or $Action -in @('wait','block','defer','cancel','resume','prepare-resume','finish')) {
        AssertWishTransition
    }
    if ($Action -eq 'wait' -and $task.Status -in @('blocked','deferred')) {
        if ($task.Block.kind -in @('build-test.lock','todograph-update.lock') -and (Get-WorkspaceOperationObservation $task.Block.operationPath).live) { throw 'Исходная команда ожидает ресурс; для отдельного решения сначала явно отложите её через defer и дождитесь завершения wrapper.' }
        $task | Add-Member -Force NoteProperty WaitReturnState $task.Status
        SaveWish $task waiting
        return
    }
    if ($Action -eq 'block') {
        if ($task.Status -notin @('active','waiting','blocked')) { throw 'Заблокировать можно назначенную задачу.' }
        if ([string]::IsNullOrWhiteSpace($Reason) -or $Reason.Length -gt 2000) { throw 'Укажите причину -Reason (до 2000 символов).' }
        $DependsOn=@($DependsOn | Sort-Object -Unique)
        $check=TestWishDependencies $task $DependsOn
        if ($check.state -eq 'Unknown') { throw $check.message }
        if ($task.Status -eq 'blocked' -and $task.Block.reason -ceq $Reason -and (@($task.Block.dependsOn) -join ',') -ceq ($DependsOn -join ',')) { return $task }
        $task | Add-Member -Force NoteProperty Block ([pscustomobject]@{id=[guid]::NewGuid().ToString('N');kind='wish-dependency';reason=$Reason;dependsOn=$DependsOn;createdAt=[DateTimeOffset]::UtcNow.ToString('o');observation=$check})
        SaveWish $task blocked -RecordEvent
        return
    }
    if ($Action -in @('defer','cancel')) {
        if ($task.Status -notin @('active','waiting','blocked','deferred')) { throw 'Недопустимый переход.' }
        if ([string]::IsNullOrWhiteSpace($Reason)) { throw 'Укажите причину -Reason.' }
        SaveWish $task $(if ($Action -eq 'defer') {'deferred'} else {'cancelled'}) -RecordEvent:($task.StateReason -cne $Reason)
        return
    }
    if ($Action -in @('resume','prepare-resume') -and $task.Status -in @('waiting','blocked','deferred')) {
        if ($Action -eq 'prepare-resume' -and ($task.Status -ne 'blocked' -or $task.Block.kind -ne 'wish-dependency' -or $IdleMessage -cnotmatch '^msg_' -or ($task.ResumeDelivery -and $task.ResumeDelivery.blockId -ceq $ExpectedBlock))) { throw 'Автоматическое продолжение не разрешено или доставка уже существует.' }
        if ($task.Block -and $task.Status -ne 'waiting') {
            if (!$ExpectedBlock -or $task.Block.id -cne $ExpectedBlock) { throw 'Укажите актуальный -ExpectedBlock из list.' }
            if ($task.Block.kind -eq 'wish-dependency') {
                $check=TestWishDependencies $task @($task.Block.dependsOn)
                if ($check.state -ne 'Ready') { throw $check.message }
            } else {
                $check=Get-WorkspaceOperationObservation $task.Block.operationPath
                $original=@($task.LockOperations | Where-Object requestId -CEQ $task.Block.id | Select-Object -First 1)[0]
                if (($check.state -notin @('Completed','Failed') -or $check.live) -and (!$original -or !(Test-WorkspaceReconciledTransition $task $original $root))) { throw 'Живую команду продолжает только исходный wrapper. Для ручного продолжения нужен terminal lifecycle либо сохранённая и заново подтверждённая адресная сверка quiescence.' }
            }
        }
        if ($task.Worktree -ne $tree -or $task.Branch -cne $branch -or (GitAt $tree branch --show-current) -cne $branch) { throw 'Не совпадает worktree или ветка.' }
        $slot=GetWishAdmissionSlot
        if (!$slot) { throw 'Нет свободного слота исполнителя; исходная сессия и операции сохранены.' }
        $previousAgent=$task.Agent;$task.Agent=$slot
        if ($Action -eq 'prepare-resume') {
            $now=[DateTimeOffset]::UtcNow.ToString('o')
            $task | Add-Member -Force NoteProperty ResumeDelivery ([pscustomobject]@{blockId=$ExpectedBlock;id='msg_wish_'+[guid]::NewGuid().ToString('N');idleMessage=$IdleMessage;state='Prepared';createdAt=$now;updatedAt=$now})
        }
        SaveWish $task active -PreviousAgent $previousAgent; return
    }
    if ($task.Status -ne 'active') { throw 'Задача не в работе' }
    if ($Action -eq 'wait') { SaveWish $task waiting; return }
    if ($Action -ne 'finish') { throw 'Недопустимый переход' }
    if ($task.Worktree -ne $tree -or $task.Branch -ne $branch) { throw 'Не совпадает worktree' }
    RequireMain
    if ((GitAt $tree branch --show-current) -cne $branch -or (GitAt $tree status --porcelain)) { throw 'Проверьте ветку и закоммитьте изменения задачи' }
    $task.Commit=GitAt $tree rev-parse HEAD
    GitAt $tree merge-base --is-ancestor main HEAD
    GitAt $root merge --ff-only --no-overwrite-ignore $task.Commit | Out-Host
    if ((GitAt $root rev-parse HEAD) -ne $task.Commit) { throw 'Проверьте результат слияния' }
    SaveWish $task done
    GitAt $root worktree remove $tree
    GitAt $root branch --delete $branch | Out-Host
} finally { $guard.Dispose() }
