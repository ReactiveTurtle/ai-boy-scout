#requires -Version 7.5
$ErrorActionPreference='Stop'
if (!$env:BOY_SCOUT_VERIFY_SESSION) { throw 'Use invoke-verify.ps1.' }
$source=Split-Path $PSScriptRoot
$agents=[IO.File]::ReadAllText((Join-Path $source 'AGENTS.md'))
$start=$agents.IndexOf('### Постоянное разрешение на локальное обновление результата очереди',[StringComparison]::Ordinal)
$end=$agents.IndexOf('- Q3 SOURCE',$start,[StringComparison]::Ordinal)
if ($start -lt 0 -or $end -le $start) { throw 'Project approval section missing.' }
$policy=$agents.Substring($start,$end-$start)
# Guard the approved scope and exclusions, not just a permission-like marker.
foreach ($required in @(
    'QUEUE-UPDATE-01','«Да, закрепить это правило»','«Именно в этом проекте»',
    'текущих и новых задач очереди boy-scout без повторного вопроса',
    'уже подключённых плагинов','включая необходимый перезапуск API TodoGraph',
    'только для этого проекта и его worktree','не является глобальной настройкой OpenCode',
    'Новый плагин/программа','Recover','восстановительный restart repair',
    'перезапуск OpenCode/dispatcher/workers и push требуют отдельного адресного решения',
    'отмена, отсрочка, запрет установки','Не отвечай автоматически на уже открытые вопросы/permissions',
    'точную версию и чистый original baseline','FIFO/build/deployment locks',
    'permissions, ownership/disabled, compatibility, Git и installer guards',
    'не подтверждай системные запросы доступа вместо человека',
    'При Unknown читай Status исходного operation ID',
    'проверь затронутый сценарий на работающем экземпляре',
    'основной копии boy-scout','git rev-parse --path-format=absolute --git-common-dir',
    'Недоступность канонического правила не означает согласия',
    'не продолжает waiting-задачи и не перезапускает процессы'
)) {
    if (!$policy.Contains($required)) { throw "Project approval boundary missing: $required" }
}
foreach ($file in @('wish-pool.ps1','wish-correction-lifecycle.ps1')) {
    $tokens=$null;$errors=$null
    $null=[Management.Automation.Language.Parser]::ParseFile((Join-Path $source "scripts/$file"),[ref]$tokens,[ref]$errors)
    if ($errors.Count) { throw "PowerShell parse errors: $file" }
}
$supervision=[IO.File]::ReadAllText((Join-Path $source 'docs/wishes-supervision.md'))
if (!$supervision.Contains('QUEUE-UPDATE-01') -or !$supervision.Contains('Живой dispatcher держит загруженные функции')) { throw 'Rollout limits missing.' }
Write-Host 'PASS project-only queue update approval: scope, exceptions, rollout limits and source parsing.'
