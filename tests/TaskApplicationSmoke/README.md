# Windows runtime запуска TodoGraph

Проверяет существующий runner на временных проектах и собственных процессах: worktree, idempotent start, TCP/process ownership, конфликты, явное подтверждение остановки, защиту чужих процессов и shutdown.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId runtime-launch-manual-4b9d -Command 'dotnet run --project tests/TaskApplicationSmoke -- C:\Users\denis.aktuganov\AppData\Local\Temp\opencode'
```

Старый самостоятельный генератор и его UI-сценарии удалены. Подготовку через координатора, lifecycle проектной ручки и новый UI проверяет `../ProjectApplicationHandlesSmoke/README.md`. Публичная запись профиля заменена typed application-handle API; runtime suite использует его.

Сохранены отдельные read-only `--observe-preparation <preparation.json>` и `--replay-script-lock <disposable launch-dialogue-... directory>` для исследования исторических fixture-сессий/скриптов. Они не создают новую самостоятельную подготовку. Повтор fixture-lock исполняет только скрипты ранее созданного временного проекта, не бизнес-проекта.
