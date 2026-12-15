# Создание длинных Windows-путей и explicit recovery

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command 'dotnet run --project tests/GitCreationRecoverySmoke'
```

Только собственный репозиторий/SQLite в `artifacts/git-creation-recovery/<uuid>`.
Проверяет checkout tracked пути >260 при core.longpaths=false без записи config;
original consumer/HEAD/path/occupied guards, исходные OperationId/RecordedAt и audit,
SHA/ветку/чистоту/no upstream, replay и заменивший ресурс, запрет повторения prepared
interrupted recovery marker, сохранность canonical config/index/HEAD.

HTTP/DLL/visible Chrome — `tests/PluginWorkflowSmoke -- --worktree-ai-only --browser`.
Успешная standalone проверка не заменяет эти проверки UI/API и не разрешает применение
к пользовательской операции без отдельного согласия.

После отдельно разрешённого восстановления установленный результат проверяет
`tests/PluginWorkflowSmoke/installed-recovered.mjs` (только GET/Chrome, API writes
блокируются). Пример повторения уже восстановленной операции:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command 'node tests/PluginWorkflowSmoke/installed-recovered.mjs 37db93da-0111-4b8f-ba22-db7b003d91bb 07be163b-360d-4940-81dd-91a6ed451bb2 C:\projects\service-management-worktrees\feature-TRAVELLINE-34760-refactor-step-init-request feature/TRAVELLINE-34760-refactor-step-init-request 0c52753bbfafd11dda764cdd8f16d8d6100360a4'
```

Это read-only повтор проверки, не разрешение на повтор native восстановления.
`recover-original.mjs` применяет только отдельно подтверждённое действие и до POST
пишет submission.json через CreateNew; неизвестное действие не повторяется.
