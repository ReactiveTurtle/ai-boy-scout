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
    $ticket='pool-'+[guid]::NewGuid().ToString('N')
    $job=& $cli claim -Id $task.Id -Agent $slot -Session $ticket
    $model=@{providerID='openai';id='gpt-6.1-sol'}
    $s=(Api '/api/session' @{agent='build';title="Wish $($job.Id): $($job.Title)";model=$model;location=@{directory=$job.Worktree}}).data
    if (!$s.id -or $s.location.directory -ne $job.Worktree -or $s.model.id -ne $model.id -or $s.model.providerID -ne 'openai') { throw 'Проверьте создание сессии' }
    $job=& $cli bind -Id $job.Id -Session $s.id -Reservation $ticket
    $text=@"
Ты исполнитель уже взятой задачи №$($job.Id), сессия $($s.id). Прочитай AGENTS.md. Работай только в $($job.Worktree). Проверь пересечения с активными задачами. Повторно add/claim не вызывай.
Перед вопросом (даже текстовым) выполни & '$cli' wait -Id $($job.Id) -Session $($s.id). После ответа вызови resume с теми же параметрами до продолжения. Если нет места, дождись его.
После проверок закоммить только свою работу и вызови из '$root' & '$cli' finish -Id $($job.Id) -Session $($s.id). Без push и force. Если main ушла вперёд, интегрируй её в своей ветке и повтори проверки. При блокировке перейди в wait. Только если нужно продолжить автоматически, заверши ход единственной строкой [WISH_CONTINUE].
Поручение: $($job.Title)
$($job.Description)
"@
    Api "/api/session/$($s.id)/prompt" @{text=$text} | Out-Null
}
function WatchWish($job) {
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
    if ($fresh.Status -ne 'active' -or $fresh.Session -cne $sid -or (Api "$path/message?limit=1&order=desc").data[0].id -cne $idle.id) { return }
    $receipt=Join-Path $dir "$sid.nudged"
    if (!$retry -or (Test-Path $receipt)) {
        & $cli wait -Id $job.Id -Session $sid | Out-Null
        return
    }
    [IO.File]::WriteAllText($receipt,$idle.id)
    Api "$path/prompt" @{text='Автоматическое напоминание. Проверь состояние задачи и продолжи незавершённую работу. Это не ответ на вопрос и не разрешение. Если нужно решение человека, перейди в wait.'} | Out-Null
}
$lock=$null
try { $lock=[IO.File]::Open("$dir/pool.lock",'OpenOrCreate','ReadWrite','None') }
catch [IO.IOException] {
    if (($_.Exception.HResult -band 0xffff) -in @(32,33)) { return } # Another canonical owner already runs.
    throw
}
try {
    if ((Test-Path -LiteralPath $pausedFile) -or (Test-Path -LiteralPath $stopFile)) { return }
    do {
        if ((Test-Path -LiteralPath $pausedFile) -or (Test-Path -LiteralPath $stopFile)) { break }
        $issues=@()
        try {
            foreach ($job in (& $cli list -Status active)) {
                if ($job.Agent -match '^pool-[123]$') {
                    try { WatchWish $job } catch { $issues+=$_.Exception.Message }
                }
            }
            $active=@(& $cli list -Status active)
            $free=@('pool-1','pool-2','pool-3' | Where-Object { $active.Agent -notcontains $_ })
            if ($active.Count -lt 3) {
                foreach ($job in (& $cli list -Status new | Sort-Object Id | Select-Object -First (3-$active.Count))) {
                    if (Test-Path $stopFile) { break }
                    StartWish $job $free[0]
                    $free=@($free | Select-Object -Skip 1)
                }
            }
        } catch { $issues+=$_.Exception.Message }
        $state=@{pid=$PID;updated=[DateTimeOffset]::UtcNow;issues=$issues} | ConvertTo-Json -Compress
        [IO.File]::WriteAllText("$dir/pool.status",$state)
        if ($Once) { $state; if ($issues) { throw $issues[0] }; break }
        Start-Sleep -Seconds 30
    } until (Test-Path $stopFile)
} finally { $lock.Dispose() }
