#requires -Version 7.5
param([ValidateSet('Info','Install','Start','Stop','Remove')][string]$Action='Info',
    [string]$RepositoryRoot, [switch]$NoStart)
$ErrorActionPreference='Stop'
if (!$IsWindows) { throw 'Планировщик пожеланий поддерживается только в Windows.' }
if (!$RepositoryRoot) {
    $common=& git -C $PSScriptRoot rev-parse --path-format=absolute --git-common-dir
    if ($LASTEXITCODE) { throw 'Не удалось определить основной репозиторий.' }
    $RepositoryRoot=Split-Path $common
}
$root=[IO.Path]::GetFullPath($RepositoryRoot).TrimEnd('\','/')
foreach ($name in @('wish-pool.ps1','wishes.ps1')) {
    if (![IO.File]::Exists((Join-Path $root ('scripts/'+$name)))) { throw 'Нужна основная копия с каноническими scripts/wish-pool.ps1 и wishes.ps1.' }
}
$digest=[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($root.ToUpperInvariant()))).Substring(0,12)
$name='TodoGraph.WishPool.'+$digest
$directory=Join-Path $root '.agent-work/wishes'
$paused=Join-Path $directory 'pool.paused'
$stop=Join-Path $directory 'pool.stop'
$lock=Join-Path $directory 'pool.lock'
function ExistingTask {
    try { Get-ScheduledTask -TaskName $name -ErrorAction Stop }
    catch {
        if ($_.FullyQualifiedErrorId -eq 'CmdletizationQuery_NotFound_TaskName,Get-ScheduledTask') { return $null }
        throw # Access/service failures are not proof that no task is installed.
    }
}
function WaitPoolStopped {
    $deadline=[DateTimeOffset]::UtcNow.AddSeconds(75)
    do {
        $held=$null
        try { $held=[IO.File]::Open($lock,'OpenOrCreate','ReadWrite','None'); return }
        catch [IO.IOException] { if (($_.Exception.HResult -band 0xffff) -notin @(32,33)) { throw } }
        finally { if ($held) { $held.Dispose() } }
        Start-Sleep -Milliseconds 250
    } while ([DateTimeOffset]::UtcNow -lt $deadline)
    throw 'Обработчик ещё завершает цикл. Его сессии не остановлены. Повторите проверку, не завершайте дерево процессов.'
}
if ($Action -eq 'Install') {
    $prior=ExistingTask
    $pwsh=(Get-Command pwsh.exe -ErrorAction Stop).Source
    if ($PSVersionTable.PSVersion -lt [version]'7.5') { throw 'Требуется PowerShell7.5+.' }
    $script=Join-Path $root 'scripts/wish-pool.ps1'
    $arguments='-NoLogo -NoProfile -NonInteractive -WindowStyle Hidden -File "'+$script+'"'
    if ($prior -and (@($prior.Actions).Count -ne 1 -or $prior.Actions[0].Execute -ine $pwsh -or $prior.Actions[0].Arguments -cne $arguments)) {
        throw 'Одноимённое задание имеет другой action. Оно не изменено; разберите владельца.'
    }
    $user=[Security.Principal.WindowsIdentity]::GetCurrent().Name
    $scheduledAction=New-ScheduledTaskAction -Execute $pwsh -Argument $arguments -WorkingDirectory $root
    $triggers=@(New-ScheduledTaskTrigger -AtLogOn -User $user
        New-ScheduledTaskTrigger -Once -At ([datetime]::Now.AddMinutes(2)) -RepetitionInterval (New-TimeSpan -Minutes 2))
    $principal=New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Limited
    $settings=New-ScheduledTaskSettingsSet -MultipleInstances IgnoreNew -RestartCount 999 -RestartInterval (New-TimeSpan -Minutes 1) `
        -ExecutionTimeLimit ([timespan]::Zero) -StartWhenAvailable -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
    Register-ScheduledTask -TaskName $name -Action $scheduledAction -Trigger $triggers -Principal $principal -Settings $settings `
        -Description ('Обработчик пожеланий '+$root+'. Перезапуск диспетчера не повторяет поручения и не останавливает сессии.') -Force | Out-Null
    if (!$NoStart) { & $PSCommandPath -Action Start -RepositoryRoot $root | Out-Null }
} elseif ($Action -eq 'Start') {
    if (!(ExistingTask)) { throw 'Автозапуск не установлен. Сначала выполните Install.' }
    [IO.Directory]::CreateDirectory($directory)|Out-Null
    # Resume only after the previous cycle released its real singleton lease.
    if ([IO.File]::Exists($paused) -or [IO.File]::Exists($stop)) { WaitPoolStopped }
    [IO.File]::Delete($paused);[IO.File]::Delete($stop)
    Enable-ScheduledTask -TaskName $name | Out-Null
    Start-ScheduledTask -TaskName $name
} elseif ($Action -in @('Stop','Remove')) {
    if (ExistingTask) { Disable-ScheduledTask -TaskName $name | Out-Null }
    [IO.Directory]::CreateDirectory($directory)|Out-Null
    [IO.File]::WriteAllText($paused,'explicit pause')
    [IO.File]::WriteAllText($stop,'stop dispatcher, not agent sessions')
    WaitPoolStopped
    if ($Action -eq 'Remove' -and (ExistingTask)) { Unregister-ScheduledTask -TaskName $name -Confirm:$false }
}
$task=ExistingTask
$info=if ($task) { Get-ScheduledTaskInfo -TaskName $name } else { $null }
[pscustomobject]@{taskName=$name;installed=[bool]$task;state=$(if ($task) {[string]$task.State} else {'NotInstalled'});
    paused=[IO.File]::Exists($paused);repository=$root;lastRunTime=$info.LastRunTime;lastResult=$info.LastTaskResult;
    restartOnFailure=[bool]($task -and $task.Settings.RestartCount -gt 0);periodicRecovery=[bool]($task -and @($task.Triggers|Where-Object {$_.Repetition.Interval}).Count)}
