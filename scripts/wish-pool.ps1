#requires -Version 7.5
param([switch]$Once,[switch]$Stop)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot
$cli=Join-Path $PSScriptRoot 'wishes.ps1'
$dir=Join-Path $root '.agent-work/wishes'
if ([IO.Path]::GetFullPath((git -C $root rev-parse --path-format=absolute --git-common-dir)) -ne (Join-Path $root '.git')) { throw 'Запуск из основной копии' }
[void][IO.Directory]::CreateDirectory($dir)
$stopFile=Join-Path $dir 'pool.stop'
$pausedFile=Join-Path $dir 'pool.paused'
if ($Stop) { [IO.File]::WriteAllText($pausedFile,'explicit pause'); [IO.File]::WriteAllText($stopFile,'stop'); return }
if ((Test-Path -LiteralPath $pausedFile) -or (Test-Path -LiteralPath $stopFile)) { return } # Only explicit Start clears a pause.
function Api($route,$body) {
    $argsList=if ($body) { 'post',$route,'--data',($body | ConvertTo-Json -Compress -Depth 6) } else { 'get',$route }
    $raw=opencode api @argsList
    if ($LASTEXITCODE) { throw "Ошибка OpenCode: $route" }
    $r=$raw | ConvertFrom-Json -DateKind String
    if ($r.error) { throw "Ошибка OpenCode: $route" }
    return $r
}
function StartWish($task,$slot) {
    if (Test-WishPoolPaused) { return }
    $task=Get-WishPoolOrdinaryRecord $task @('new')
    if (!$task -or (Test-WishPoolPaused)) { return }
    $ticket='pool-'+[guid]::NewGuid().ToString('N')
    $job=& $cli claim -Id $task.Id -Agent $slot -Session $ticket
    $model=@{providerID='openai';id='gpt-6.1-sol'}
    $s=(Api '/api/session' @{agent='build';title="Wish $($job.Id): $($job.Title)";model=$model;location=@{directory=$job.Worktree}}).data
    if (!$s.id -or $s.location.directory -ne $job.Worktree -or $s.model.id -ne $model.id -or $s.model.providerID -ne 'openai') { throw 'Проверьте создание сессии' }
    $job=& $cli bind -Id $job.Id -Session $s.id -Reservation $ticket
    $text=@"
Ты исполнитель уже взятой задачи №$($job.Id), сессия $($s.id). Прочитай AGENTS.md. Работай только в $($job.Worktree). Проверь пересечения с активными задачами. Повторно add/claim не вызывай.
До установочных действий при старте, продолжении и восстановлении прочитай раздел QUEUE-UPDATE-01 из канонического '$root/AGENTS.md', даже если worktree содержит старые инструкции. Там сохранено постоянное разрешение владельца на штатное локальное обновление результата текущих и новых задач очереди boy-scout без повторного вопроса, с точными границами и исключениями. Это не новое разрешение; запреты конкретной задачи и guards сохраняются.
Перед вопросом (даже текстовым) выполни & '$cli' wait -Id $($job.Id) -Session $($s.id). После ответа вызови resume с теми же параметрами до продолжения. Если нет места, дождись его.
Если Windows заблокирована (LockApp), отложи только видимую UI-проверку/скриншот и продолжай остальные разрешённые шаги этой же задачи. Не простаивай при доступной независимой работе, не бери чужие задачи и не обходи lock screen/foreground guards; непроверенный UI не объявляй готовым.
Для зависимости от интеграции другой задачи используй & '$cli' block -Id $($job.Id) -Session $($s.id) -Reason '<понятная причина>' -DependsOn <номера>. Заверши ход без WISH_CONTINUE: диспетчер проверит зависимости и продолжит исходную сессию при свободном слоте. check-block -Id $($job.Id) -Json только читает состояние. Unknown, missing/cycle и ошибка проверки не разрешают продолжение. waiting — только ответ человека, не ожидание зависимости.
После проверок закоммить только свою работу и вызови из '$root' & '$cli' finish -Id $($job.Id) -Session $($s.id). Без push и force. Если main ушла вперёд, интегрируй её в своей ветке и повтори проверки. Отложить/отменить можно штатными defer/cancel с -Reason; это не удаляет worktree и не останавливает сессию. Только если нужно продолжить автоматически в active, заверши ход единственной строкой [WISH_CONTINUE]. Используй канонический '$cli', а не старую копию CLI в worktree.
Поручение: $($job.Title)
$($job.Description)
"@
    Api "/api/session/$($s.id)/prompt" @{text=$text} | Out-Null
}
function WatchWish($job) {
    $job=Get-WishPoolOrdinaryRecord $job @('active')
    if (!$job) { return }
    if ($job.ResumeDelivery.state -in @('Prepared','Sending','Unknown')) { ReconcileWishDelivery $job; return }
    $sid=$job.Session
    if ($sid -cnotmatch '^ses_[a-zA-Z0-9]+$') { throw "Незавершённое резервирование №$($job.Id): проверьте worktree и привязку bind" }
    $path="/api/session/$sid"
    $s=(Api $path).data
    if ($s.id -cne $sid -or $s.location.directory -ne $job.Worktree -or !$s.time.idle -or $s.time.busy -gt $s.time.idle) { return }
    $messages=(Api "$path/message?limit=3&order=desc").data
    if (!$messages -or $messages[0].type -ne 'idle') { return }
    $idle=$messages[0]; $last=$messages[1]
    $text=@($last.content | Where-Object type -eq text | ForEach-Object text) -join "`n"
    $retry=$last.type -eq 'assistant' -and (($idle.outcome -eq 'failed' -and !$text) -or ($idle.outcome -eq 'succeeded' -and $text.Trim() -ceq '[WISH_CONTINUE]'))
    if ($retry -and [DateTimeOffset]::UtcNow.ToUnixTimeMilliseconds()-$s.time.idle -lt 300000) { return }
    $running=(Api '/api/session/active').data
    if ($null -eq $running -or $running.$sid) { return }
    if ((Api "$path/form").data -or (Api "$path/permission").data -or (Api "$path/inbox").data) { return }
    $fresh=& $cli list -Id $job.Id
    if ($fresh.Status -ne 'active' -or $fresh.Session -cne $sid -or (Test-WishPoolCorrectionFence $fresh) -or (Api "$path/message?limit=1&order=desc").data[0].id -cne $idle.id) { return }
    $receipt=Join-Path $dir "$sid.nudged"
    if (!$retry -or (Test-Path $receipt)) {
        & $cli wait -Id $job.Id -Session $sid | Out-Null
        return
    }
    [IO.File]::WriteAllText($receipt,$idle.id)
    Api "$path/prompt" @{text="Автоматическое напоминание. Проверь состояние задачи и продолжи незавершённую работу. Это не ответ на вопрос и не разрешение. До установочных действий при продолжении и восстановлении прочитай QUEUE-UPDATE-01 из канонического '$root/AGENTS.md': прежнее постоянное разрешение на штатное локальное обновление результата задач очереди boy-scout без повторного вопроса, его границы и исключения; запреты конкретной задачи и guards сохраняются. Если нужно решение человека вне этих границ, перейди в wait."} | Out-Null
}
function GetDependencySession($job) {
    $sid=$job.Session
    if ($sid -cnotmatch '^ses_[a-zA-Z0-9]+$') { throw "У №$($job.Id) не подтверждена исходная сессия." }
    $path="/api/session/$sid"
    $native=(Api $path).data
    $running=(Api '/api/session/active').data
    if (!$native -or $native.id -cne $sid -or $native.location.directory -ne $job.Worktree -or $null -eq $running) { throw "Не подтверждена identity сессии №$($job.Id)." }
    if ($running.$sid -or !$native.time.idle -or $native.time.busy -gt $native.time.idle) { return }
    foreach ($source in @('form','permission','inbox')) {
        $pending=(Api "$path/$source").data
        if ($null -eq $pending) { throw "Не подтверждён источник $source сессии №$($job.Id)." }
        if (@($pending).Count) { return }
    }
    $last=(Api "$path/message?limit=1&order=desc").data
    if (!$last -or $last[0].type -ne 'idle' -or $last[0].id -cnotmatch '^msg_') { return }
    return $last[0].id
}
function ReconcileWishDelivery($job) {
    $job=Get-WishPoolOrdinaryRecord $job @('active','blocked')
    if (!$job) { return }
    # Never repeat a possibly entered POST. Prepared is separately recoverable:
    # the Sending transition is persisted before entering native transport.
    # Native supports caller-assigned msg_ IDs and reading that original message.
    $receipt=$null
    $native=(Api "/api/session/$($job.Session)").data
    if ($native.id -cne $job.Session -or $native.location.directory -ne $job.Worktree) { throw 'Не подтверждена исходная сессия для сверки доставки.' }
    try { $receipt=(Api "/api/session/$($job.Session)/message/$($job.ResumeDelivery.id)").data } catch { }
    if (!$receipt) {
        $inbox=(Api "/api/session/$($job.Session)/inbox").data
        if ($null -eq $inbox) { throw "Не подтверждена сверка доставки №$($job.Id)." }
        $receipt=@($inbox | Where-Object id -CEQ $job.ResumeDelivery.id | Select-Object -First 1)[0]
    }
    if ($receipt -and $receipt.id -ceq $job.ResumeDelivery.id -and $receipt.sessionID -ceq $job.Session -and $receipt.type -eq 'user') {
        & $cli delivery -Id $job.Id -Session $job.Session -ExpectedBlock $job.ResumeDelivery.blockId -DeliveryState Sent | Out-Null
        return
    }
    # Prepared proves that POST was never entered: Sending is persisted first.
    # A new singleton owner may perform that first transfer with the same ID.
    if ($job.ResumeDelivery.state -eq 'Prepared') { SendPreparedWish $job; return }
    if ($job.ResumeDelivery.state -ne 'Unknown') { & $cli delivery -Id $job.Id -Session $job.Session -ExpectedBlock $job.ResumeDelivery.blockId -DeliveryState Unknown | Out-Null }
    throw "№$($job.Id): сверить исходную доставку $($job.ResumeDelivery.id); новая отправка запрещена. Слот сохранён, поскольку выполнение не исключено."
}
function ResumeDependencyWish($job) {
    $job=Get-WishPoolOrdinaryRecord $job @('blocked')
    if (!$job) { return }
    if ($job.Block.kind -ne 'wish-dependency' -or ($job.ResumeDelivery -and $job.ResumeDelivery.blockId -ceq $job.Block.id)) { return }
    $observed=& $cli observe-block -Id $job.Id -Session $job.Session -ExpectedBlock $job.Block.id
    $check=$observed.Block.observation
    if ($check.state -ne 'Ready') { return }
    $active=@(& $cli list -Status active)
    if ($active.Count -ge 3) { return }
    $idle=GetDependencySession $job
    if (!$idle) { return }
    $fresh=& $cli list -Id $job.Id
    if ($fresh.Status -ne 'blocked' -or $fresh.Session -cne $job.Session -or $fresh.Block.id -cne $job.Block.id) { return }
    $prepared=& $cli prepare-resume -Id $job.Id -Session $job.Session -ExpectedBlock $job.Block.id -IdleMessage $idle
    SendPreparedWish $prepared
}
function SendPreparedWish($prepared) {
    $prepared=Get-WishPoolOrdinaryRecord $prepared @('active','blocked')
    if (!$prepared) { return }
    $job=$prepared;$attempted=$false
    try {
        if ((GetDependencySession $prepared) -cne $prepared.ResumeDelivery.idleMessage) {
            & $cli delivery -Id $job.Id -Session $job.Session -ExpectedBlock $job.Block.id -DeliveryState NotSent | Out-Null
            return
        }
        & $cli delivery -Id $job.Id -Session $job.Session -ExpectedBlock $job.Block.id -DeliveryState Sending | Out-Null
        $attempted=$true
        $text="Автоматическое продолжение №$($job.Id): интеграция зависимостей подтверждена, свободный слот $($job.Agent) атомарно закреплён за этой задачей; исходная сессия и worktree сохранены. Это не ответ человека и не новое разрешение. Прочитай AGENTS.md и docs/wishes-dependencies.md; повторно проверь ownership, main, пересечения и предусловия. Продолжи сохранённую работу в $($job.Worktree), без add/claim и повтора уже выполненных эффектов. CLI: '$cli'. Если Windows заблокирована (LockApp), отложи только UI-проверку/снимок и продолжай остальные разрешённые шаги той же задачи, без чужих поручений и обхода guards. Если нужен ответ человека, выполни wait; при новой зависимости — block."
        $text+=" До установочных действий при продолжении и восстановлении прочитай QUEUE-UPDATE-01 из канонического '$root/AGENTS.md': прежнее постоянное разрешение на штатное локальное обновление результата задач очереди boy-scout без повторного вопроса, его границы и исключения; запреты конкретной задачи и guards сохраняются."
        $receipt=(Api "/api/session/$($job.Session)/prompt" @{id=$prepared.ResumeDelivery.id;text=$text;delivery='queue'}).data
        if (!$receipt -or $receipt.id -cne $prepared.ResumeDelivery.id -or $receipt.sessionID -cne $job.Session -or $receipt.type -ne 'user') { throw 'Native не подтвердил исходную доставку.' }
        & $cli delivery -Id $job.Id -Session $job.Session -ExpectedBlock $job.Block.id -DeliveryState Sent | Out-Null
    } catch {
        if ($attempted) { & $cli delivery -Id $job.Id -Session $job.Session -ExpectedBlock $job.Block.id -DeliveryState Unknown | Out-Null }
        throw
    }
}
$lock=$null
try { $lock=[IO.File]::Open("$dir/pool.lock",'OpenOrCreate','ReadWrite','None') }
catch [IO.IOException] {
    if (($_.Exception.HResult -band 0xffff) -in @(32,33)) { return } # Another canonical owner already runs.
    throw
}
try {
    if ((Test-Path -LiteralPath $pausedFile) -or (Test-Path -LiteralPath $stopFile)) { return }
    . (Join-Path $PSScriptRoot 'wish-pool-corrections.ps1')
    $script:correctionCursor=Read-WishPoolCorrectionCursor
    $script:correctionPhase=$null
    do {
        if ((Test-Path -LiteralPath $pausedFile) -or (Test-Path -LiteralPath $stopFile)) { break }
        $issues=@()
        try {
            try { Invoke-WishPoolCorrectionPass } catch { $issues+=$_.Exception.Message }
            foreach ($job in (& $cli list -Status active)) {
                if (Test-WishPoolPaused) { break }
                if ($job.Agent -match '^pool-[123]$') {
                    try { WatchWish $job } catch { $issues+=$_.Exception.Message }
                }
            }
            # Older blocked work gets any free interchangeable slot before new claims.
            foreach ($job in (& $cli list -Status blocked | Sort-Object Id)) {
                if (Test-WishPoolPaused) { break }
                if ($job.Agent -match '^pool-[123]$') {
                    try { ResumeDependencyWish $job } catch { $issues+=$_.Exception.Message }
                }
            }
            $active=@(& $cli list -Status active)
            $free=@('pool-1','pool-2','pool-3' | Where-Object { $active.Agent -notcontains $_ })
            $resourceWaits=@(& $cli list -Status blocked | Where-Object { $_.Block.kind -in @('build-test.lock','todograph-update.lock') })
            $room=[Math]::Min(3-$active.Count,9-$active.Count-$resourceWaits.Count)
            if ($room -gt 0 -and !(Test-WishPoolPaused)) {
                foreach ($job in (& $cli list -Status new | Sort-Object Id | Select-Object -First $room)) {
                    if (Test-WishPoolPaused) { break }
                    StartWish $job $free[0]
                    $free=@($free | Select-Object -Skip 1)
                }
            }
        } catch { $issues+=$_.Exception.Message }
        Publish-WishPoolHeartbeat
        $state=[IO.File]::ReadAllText((Join-Path $dir 'pool.status'))
        if ($Once) { $state; if ($issues) { throw $issues[0] }; break }
        Start-Sleep -Seconds 30
    } until (Test-Path $stopFile)
} finally { $lock.Dispose() }
