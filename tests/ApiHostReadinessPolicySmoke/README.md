# Ранняя готовность настоящего API-host

Из корня репозитория через общую блокировку (SessionId заменить на свой):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId <session-id> -Command 'dotnet run --project tests/ApiHostReadinessPolicySmoke; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/AgentApplicationLaunchSmoke }; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/LocalLayerCycleSmoke }'
```

`ApiHostReadinessPolicySmoke` проверяет:

- встроенные инструкции/критерии API/UI/UI-test и лимит размера;
- требование настоящего host/DI/HTTP, корректной принадлежности и входов, правил разрешённого запуска, повторного использования и адресной инвалидизации;
- настоящий domain run и SQLite: setup blocker сохраняет тот же execution; DI-дефект ведёт через coordinate к локальному согласованию; до исправления/коммита нужно действие пользователя; blocked/ready редакции Supporting ApiHostReadiness.md и неизменный UiTestPlan.md доходят до UI.

Решения readiness в policy smoke **scripted**. Host не получил семантический валидатор Markdown и не может определить достоверность произвольного passed:true по одному тексту. Smoke не доказывает, что живая LLM всегда исполнит новую инструкцию.

`AgentApplicationLaunchSmoke` отдельно запускает реальные изолированные дочерние процессы через saved application profile и supplied task-bound HTTP команды. Включает ASP.NET-host с DI-дефектом неразрешимого bool constructor argument и исправленной factory-регистрацией. Наблюдаются failed exit/output/свободный порт либо реальный HTTP-ответ с нужными worktree/task ID; готовый PID переиспользуется. Это **фикстура, не ServiceManagement**: его код, конфигурация, сервисы, рабочие задачи и браузер не затрагиваются.

`LocalLayerCycleSmoke` проверяет сохранность параллельно добавленных локальных approvals и маршрутов. Не передавать его `--apply`/`--capture` для этой проверки.
