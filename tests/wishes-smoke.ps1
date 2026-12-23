$ErrorActionPreference='Stop'
$dir=Join-Path $env:TEMP "opencode/wishes-$([guid]::NewGuid())"
$repo="$dir/repo"
try {
    git init -q -b main $repo
    git -C $repo config user.email smoke@example.invalid
    git -C $repo config user.name smoke
    New-Item -Type Directory "$repo/scripts" | Out-Null
    Copy-Item "$PSScriptRoot/../scripts/wishes.ps1","$PSScriptRoot/../scripts/workspace-lock.ps1","$PSScriptRoot/../scripts/wish-lock-lifecycle.ps1","$PSScriptRoot/../scripts/wish-pool-status.ps1" "$repo/scripts"
    '/.agent-work/' | Set-Content "$repo/.gitignore"
    git -C $repo add .
    git -C $repo commit -qm base
    $cli="$repo/scripts/wishes.ps1"
    $ids=1..5 | ForEach-Object -Parallel { (& $using:cli add -Title "Заявка $_").Id }
    if (($ids | Sort-Object) -join ',' -ne '1,2,3,4,5') { throw 'ID race' }
    $winner=@(1..3 | ForEach-Object -Parallel {
        try { & $using:cli claim -Id 1 -Session "s$_" -Agent "a$_" }
        catch { if ($_ -notmatch 'недоступны') { throw } }
    })
    if ($winner.Count -ne 1) { throw 'Claim race' }
    $w=$winner[0]
    $other="$($w.Worktree)/scripts/wishes.ps1"
    & $other wait -Id 1 -Session $w.Session | Out-Null
    if ((& $cli list -Status waiting).Id -ne 1) { throw 'Worktree isolation' }
    & $cli resume -Id 1 -Session $w.Session | Out-Null
    4,5 | ForEach-Object { & $cli claim -Id $_ -Session "s$_" -Agent "a$_" | Out-Null }
    try { & $cli claim -Id 2 -Session s6 -Agent a6; throw 'Exceeded limit' } catch { if ($_ -notmatch 'Нет свободного') { throw } }
    git -C $w.Worktree commit --allow-empty -qm change
    $tip=git -C $w.Worktree rev-parse HEAD
    & $cli finish -Id 1 -Session $w.Session | Out-Null
    if ((Test-Path $w.Worktree) -or (git -C $repo branch --list $w.Branch) -or (& $cli list -Status done).Commit -ne $tip -or (git -C $repo rev-parse main) -ne $tip) { throw 'Integration' }
    $pool="$repo/scripts/wish-pool.ps1"
    Copy-Item "$PSScriptRoot/../scripts/wish-pool.ps1" $pool
    Copy-Item "$PSScriptRoot/../scripts/wish-pool-corrections.ps1" "$repo/scripts/wish-pool-corrections.ps1"
    git -C $repo add scripts
    git -C $repo commit -qm pool
    $calls=[Collections.Generic.List[string]]::new()
    $sessions=@{}
    function opencode($api,$method,$route,$flag,$body) {
        $global:LASTEXITCODE=0
        $payload=if ($body) { $body | ConvertFrom-Json }
        $sid=$route.Split('/')[3]
        $result=switch -Wildcard ($route) {
            '/api/session' {
                if ($payload.model.id -ne 'gpt-6.1-sol') { throw 'model' }
                $sid='ses_test'+$sessions.Count
                $sessions[$sid]=@{id=$sid;location=$payload.location;model=$payload.model;time=@{idle=100;busy=1}}
                $sessions[$sid]; break
            }
            '*/prompt' { $calls.Add($payload.text); break }
            '*/message*' {
                @{type='idle';id='end';outcome='succeeded'}
                $answer=if ($sid -eq 'ses_test0') { 'Подтвердите продолжение' } else { '[WISH_CONTINUE]' }
                @{type='assistant';content=@(@{type='text';text=$answer})}; break
            }
            '*/active' { @{}; break }
            default { if ($route -eq "/api/session/$sid") { $sessions[$sid] } }
        }
        @{data=$result} | ConvertTo-Json -Depth 7 -Compress
    }
    'local' | Set-Content "$repo/local.txt"
    & $pool -Once
    $assigned=& $cli list -Id 2
    if (Test-Path "$($assigned.Worktree)/local.txt") { throw 'Local change leaked' }
    try { & $cli finish -Id 2 -Session ses_test0; throw 'Unsafe merge' } catch { if ($_ -notmatch 'чистая основная') { throw } }
    if ($calls.Count -ne 1 -or $calls[0] -notmatch 'AGENTS.md' -or (& $cli list -Id 2).Session -ne 'ses_test0') { throw 'Dispatch' }
    if ($calls[0] -notmatch 'block -Id 2' -or $calls[0] -notmatch '-DependsOn' -or $calls[0] -notmatch 'waiting — только ответ человека') { throw 'Missing pre-use dependency instructions' }
    if ($calls[0] -notmatch 'LockApp' -or $calls[0] -notmatch 'продолжай остальные разрешённые шаги этой же задачи' -or $calls[0] -notmatch 'не бери чужие задачи') { throw 'Missing pre-use locked-desktop continuation instructions' }
    & $pool -Once
    if ($calls.Count -ne 2 -or (& $cli list -Id 2).Status -ne 'waiting' -or (& $cli list -Id 3).Session -ne 'ses_test1') { throw 'Text question / refill' }
    & $pool -Once
    & $pool -Once
    if ($calls.Count -ne 3 -or $calls[2] -notmatch 'напоминание') { throw 'Watchdog' }
    'PASS wishes'
} finally { if (Test-Path $dir) { Remove-Item -LiteralPath $dir -Recurse -Force } }
