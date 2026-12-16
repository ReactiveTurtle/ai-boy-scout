#requires -Version 7.5
param(
    [ValidateSet('list','status','add','claim','bind','wait','resume','finish','review')][string]$Action='list',
    [string]$Reservation,
    [int]$Id, [string]$Title, [string]$Description, [string]$Status,
    [string]$Agent, [string]$Session=$env:OPENCODE_SESSION_ID,
    [switch]$Json, [ValidateRange(1,100)][int]$Limit=20, [ValidateRange(0,100000)][int]$Offset=0
)
$ErrorActionPreference='Stop'
. "$PSScriptRoot/workspace-lock.ps1"
function GitAt($dir) {
    $result = & git -C $dir @args
    if ($LASTEXITCODE) { throw "Git failed: $args" }
    $result
}
$root = [IO.Path]::GetFullPath((Split-Path (GitAt $PSScriptRoot rev-parse --path-format=absolute --git-common-dir)))
$queue = Join-Path $root '.agent-work/wishes'
[void][IO.Directory]::CreateDirectory($queue)
if ($Json -and $Action -notin @('list','status')) { throw 'JSON projection supports only read-only list/status.' }
if ($Json) { [Console]::OutputEncoding=[Text.UTF8Encoding]::new($false) } # Stable CLI transport, independent of the inherited Windows console code page.
if ($Action -eq 'status') {
    # Release the existing registry lock before process/Task Scheduler reads.
    $snapshot=@(& $PSCommandPath list)
    . (Join-Path $PSScriptRoot 'wish-pool-status.ps1')
    $view=Get-WishPoolStatus -Root $root -Items $snapshot -Limit $Limit -Offset $Offset -Status $Status -Id $Id
    if ($Json) { ConvertTo-Json -InputObject $view -Depth 8 -Compress } else { $view }
    return
}
function SaveWish($item, $state) {
    $slug = ($item.Title -replace '[^\p{L}\p{Nd}]+','-').Trim('-')
    $name = '{0:D6}-{1}-{2}.json' -f $item.Id,$state,$slug.Substring(0,[Math]::Min(48,$slug.Length))
    $target = Join-Path $queue $name
    $temp = Join-Path $queue ([guid]::NewGuid().ToString()+'.tmp')
    # The filename alone owns state. Publish metadata before the atomic transition.
    [IO.File]::WriteAllText($temp,($item | Select-Object * -ExcludeProperty Status,File | ConvertTo-Json -Depth 6))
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
        if ($f.Name -cnotmatch '^(\d{6})-(new|active|waiting|review|done)-') { throw "Invalid name: $f" }
        $row = [IO.File]::ReadAllText($f.FullName) | ConvertFrom-Json -DateKind String
        if ($row.Id -ne [int]$Matches[1]) { throw "Invalid ID: $f" }
        $row | Add-Member Status $Matches[2] -PassThru | Add-Member File $f.FullName -PassThru
    })
    if ($items | Group-Object Id | Where-Object Count -gt 1) { throw 'Duplicate wish ID' }
    if ($Action -eq 'list') {
        $rows=@($items | Where-Object { (!$Status -or $_.Status -eq $Status) -and (!$Agent -or $_.Agent -eq $Agent) -and (!$Id -or $_.Id -eq $Id) } |
            Select-Object Id,Status,Agent,Title,Session,Description,Branch,Worktree,Commit,File)
        if ($Json) { ConvertTo-Json -InputObject $rows -Depth 6 -Compress } else { $rows }
        return
    }
    if ($Action -eq 'add') {
        if ($Title -notmatch '[\p{L}\p{Nd}]') { throw 'Укажите -Title' }
        $duplicate=$items | Where-Object { $_.Title -eq $Title -and $_.Description -eq $Description -and $_.Status -in 'new','active','waiting' } | Select-Object -First 1
        if ($duplicate) { return $duplicate }
        $next=1+[int]$items[0].Id
        if ($next -gt 999999) { throw 'ID limit' }
        SaveWish ([pscustomobject]@{Id=$next;Title=$Title;Description=$Description;Agent='';Session='';Branch='';Worktree='';Commit='';File='';Status=''}) new
        return
    }
    $task=$items | Where-Object Id -eq $Id
    if (!$task -or !$Session) { throw 'Укажите существующий -Id и -Session' }
    $key='wish-{0:D6}' -f $Id
    $tree=Join-Path (Split-Path $root) "$(Split-Path $root -Leaf)-$key"
    $branch="wishes/$key"
    $active=@($items | Where-Object Status -eq active)
    if ($Action -eq 'review' -and $task.Status -eq 'new') {
        $task.Agent=$Agent; $task.Session=$Session
        SaveWish $task review
        return
    }
    if ($Action -in 'claim','resume') {
        if ($active.Count -ge 3 -or $active.Session -ccontains $Session) { throw 'Нет свободного места или сессия занята' }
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
    if ($Action -eq 'resume' -and $task.Status -eq 'waiting' -and $active.Agent -notcontains $task.Agent) { SaveWish $task active; return }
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
