# Исследование удержания каталога Windows

Исходный `dotnet run --project tests/WorktreeLockingProcessesSpike` проверяет собственные
file/directory/CWD helpers и точность native owner-query; удаляет только их ресурсы.

Read-only CWD-диагностика выбранных PID без чтения command lines, изменения памяти,
закрытия чужих handles, stop/kill, debug privilege или повышения прав:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command '& tests/WorktreeLockingProcessesSpike/inspect-process-cwd.ps1 -ProcessIds 123,456'
```

PID должны быть актуальны. `CreationFileTime` — полная native identity, `StartedAt`
в JSON Windows PowerShell может быть округлён до миллисекунд. Недоступные процессы
возвращают ошибку, не ложный пустой CWD. PEB-layout — диагностическая зависимость
Windows x64/WOW64; это не production-контракт общего inspector.

Проверка установленного OpenCode2.2.7 на **новых собственных** locations:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command '& tests/WorktreeLockingProcessesSpike/location-release.ps1'
```

Этот профиль использует штатный CLI/API существующего shared service и его явно
настроенный `boy-scout` MCP. Создаёт два пустых каталога в approved Temp/opencode
вне Git, загружает только их location services, ждёт отдельные dotnet/CWD instances.
После воспроизведения sharing failure отключает `boy-scout` **только своей** target
location, проверяет штатный exit и возможность удаления при оставшемся watcher;
затем освобождает её services через debug.location.evict. Проверяет, что shared
service и MCP собственной соседней location сохранили PID/creation time.

Результаты — `artifacts/worktree-locking-processes/location-<UUID>/before.json` и
`result.json`; отсутствие result/PASS не означает успешную проверку. Cleanup не
рекурсивный, не убивает процессы и касается только созданных этим запуском locations.
Не создаёт sessions/prompts, не меняет глобальный конфиг, не использует реальный
worktree, не evict/reload другие locations. Это не тест активных сессий/клиентов,
повторной загрузки location или безопасности встроенной операции удаления.

## Регрессия исправленного BoyScout.Mcp

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command 'dotnet publish src/BoyScout.Mcp/BoyScout.Mcp.csproj --configuration Release --output artifacts/prepared-mcp-cwd-example; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; $env:BOY_SCOUT_MCP_DLL = (Join-Path (Get-Location) artifacts/prepared-mcp-cwd-example/BoyScout.Mcp.dll); node tests/mcp-worktree-release.mjs; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; node tests/dotnet-mcp-smoke-test.mjs'
```

Новая проверка использует существующий JS MCP SDK, собственные stdio процессы,
пустые каталоги и SQLite/config. Папка удаляется при живом MCP, после чего вызываются
Add без project, Add/List с относительными project, List всех проектов, invalid
project; второй MCP из заново созданного пути не должен восстановить CWD lock.
Проверяются абсолютные и относительные DB/config overrides вне удаляемой папки.
Артефакты сохраняются под `artifacts/worktree-locking-processes/mcp-release-*`;
базы — только тестовые, реальные отчёты не создаются. На прежнем установленном
пакете тест воспроизводит `EBUSY` на первом rmdir. Новый пакет не устанавливается
и global OpenCode config этими командами не меняется.

После отдельно согласованного продолжения исходного удаления34983 сохраняемая
read-only проверка (не отвечает AInbox и не запускает удаление):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command '& tests/WorktreeLockingProcessesSpike/verify-34983-removal.ps1'
```

Она использует сохранённый preflight ровно этой операции: queue Completed,
отсутствие папки/регистрации, прежний HEAD и hashes исходных ZIP, тот же shared
service PID/native creation. Если baseline или service больше не актуальны,
проверка не обходит это и не повторяет действий; требуется новая диагностика.

`inspect-delete-sharing.ps1 -Directory '<путь>'` — недеструктивный Windows probe:
открывает DELETE-access handle с share7 и сразу закрывает, **не** выставляет delete
disposition/DELETE_ON_CLOSE и ничего не удаляет. Win32Error0 подтверждает отсутствие
конфликтующего no-delete-sharing handle в момент открытия, не будущее отсутствие
гонок и не весь успешный workflow. Запускается также через invoke-verify.

Read-only UI-проверка завершённой исходной операции34983 в видимом Google Chrome
(начало — maximized/viewport:null; затем узкое настоящее окно):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command '$env:PLAYWRIGHT_MODULE = (Join-Path $env:LOCALAPPDATA Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs); node tests/WorktreeRemovalQueueSmoke/installed-completed-removal.mjs'
```

Требует уже Completed, не создаёт/не продолжает удаление, блокирует API writes.
Проверяет отсутствие старой worktree в репозитории, статус «Удалено» в прежней
очереди, наличие прежних archive IDs. Снимки/результат сохраняет в
`artifacts/worktree-locking-processes/completed-removal-ui-c47a8d`.
