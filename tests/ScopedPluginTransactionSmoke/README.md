# Durable scoped package file transaction

Из корня репозитория:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'dotnet run --project tests/ScopedPluginTransactionSmoke; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; node tests/ScopedPluginTransactionSmoke/queue-interop.mjs; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/PluginPackageUpdateSmoke/filesystem.ps1'
```

Сохраняемый сценарий: `Program.cs`. Evidence: `artifacts/scoped-plugin-transaction/<id>/result.json`.
Только собственные файловые fixtures; `.dll` содержит заведомо неисполняемый текст.
Никакие пакеты не устанавливаются в пользовательский TodoGraph, DLL/JS не загружаются.

Проверки:

- Настоящий дочерний .NET-процесс убивается после Ready, PreviousMoved, Published,
  ExecutionPossible и Completed; новый экземпляр читает сохранённый журнал.
- Восстановление до исполнения сохраняет последнюю запись старого worker,
  original code, пустые каталоги; повтор recovery идемпотентен.
- Отдельные **смоделированные** окна между rename и записью следующей фазы:
  MovePreviousIntent, MoveNextIntent и RestoreIntent. Это не kill внутри syscalls.
- Кодовые snapshots неизменны; неизвестные данные копируются после quiesce, а не
  во время раннего preflight. Ownership/disabled сохраняют точные байты;
  устаревшие managed-файлы не переносятся.
- Отказы: altered managed/baseline/new snapshot, stale ownership/disabled,
  коллизия новых файлов с данными, startup/downgrade/wrong expected version,
  stale данные после Ready, новые данные перед recovery, чужая установка в журнале,
  store внутри каталога, junction, повтор operation ID и stale recovery object.
- После ExecutionPossible даже неизменные package-файлы не разрешают rollback:
  новый код мог изменить внешние данные. Здесь такой recovery **не реализован**.

Это host-internal filesystem primitive, ещё не external update команда. Его caller
обязан держать per-ID и Shared deployment locks, остановить/выгрузить прежний код,
записать ExecutionPossible до загрузки новой DLL и подтвердить новую readiness.
IPC, host-owned lock lifetime, startup fence и полная runtime-интеграция пока вне
этого среза; без них нельзя подключать utility к внешнему каналу. Новая worker,
CLI/AInbox/UI-возможность или безопасный возврат схемы не заявляются.

Journal content записывается с WriteThrough + Flush(true), затем заменяется через
File.Replace на том же volume. Проверяется crash процесса; физическое отключение
питания/гарантии конкретного накопителя отдельно не доказаны.

Journal readers допускают atomic replacement (`FileShare.Read | FileShare.Delete`):
открытая версия остаётся целой, а publisher может записать следующую фазу. Отдельный
сценарий держит старый journal открытым во время публикации новой Ready-фазы.

`RestartRecoveryChecks.cs` adds14read-only proof cases for the separately approved
offline restart repair. It uses actual authoritative scoped journals/receipts and
tree validators, not a mocked allow flag: recovered abandoned pre-publication
success; refused unrecovered receipt, wrong version/identity, changed original,
snapshot, installed managed bytes or binding, contract/downgrade, queued operation,
another nonterminal journal, Prepared and ExecutionPossible. Every case verifies
proof itself changes no bytes. The standard updater still owns actual stop/replace/
restart; this fixture neither starts it nor installs its fake DLLs.

`queue-interop.mjs` запускает собственные C# children и копии прежних PS wrappers,
проверяет independent latches, per-ID FIFO/разные ID параллельно, обе стороны
Shared/Exclusive, writer fairness и cleanup killed C# waiter/owner. Результат:
`artifacts/scoped-queue-interop-*/result.json`. C# child только держит fixture handles,
не запускает сборки, публикации или установленный TodoGraph.
