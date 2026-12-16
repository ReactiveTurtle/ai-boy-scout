# Завершающие статусы — wish6 / ITR-009

Владелец — `tasks`; host/API SDK, agent tools и права не меняются. Новые зависимости
не нужны: используются существующие `TaskStore`, JSON context, worker admission и
UI SDK. Фильтр показа в браузере не является политикой Jira-загрузки.

## Проверки

- `Program.cs`: 16 production-source checks с синтетическим HTTP transport:
  default false, legacy JSON/digest/receipt replay, CAS, сохранение terminal старым
  color-only клиентом, restart, numeric JQL/max128, ignored predicate rejection,
  refresh skip, active→terminal, сохранение истории и in-flight policy invalidation.
- `../TasksSearchSmoke`: 15 групп, включая generation-local ручное разрешение,
  pause старого queued search, restart/replay, новый Start/явный resume,
  in-flight run и задержанный каталог, old AInbox retry, неизменность prompt/chat.
- `browser.mjs`: actual bundle с controlled API в видимом maximized Google Chrome:
  checkbox Space/focus, lost ACK/receipt/reopen, conflict/rebase explicit false,
  новый статус, read failure/draft/cancel, typography/overflow, manual-resume hint.
- `../TasksWorktreeActionsSmoke --terminal-policy --status-selection --mr-recovery`:
  actual private hosts/DLL/HTTP, terminal save/replay, skipped terminal cycle,
  сохранение 51 задач/связей, restart и6collections. Jira/planner — fixtures,
  Git/worktree creator настоящий, только во временных репозиториях теста.
- `installed.mjs`: read-only installed0.1.29: открыть Настройки → Статусы и цвета,
  сравнить checkbox с API, reload, screenshot/geometry, проверить исходную связь
  TRAVELLINE-35160. Все browser POST запрещены. Live terminal values не выбираются.

## Повторение

Из корня worktree, PowerShell7; свой стабильный SessionId и **новые** output paths:

```powershell
$id = '<свой-session-id>'
$env:PLAYWRIGHT_MODULE = 'C:\Users\denis.aktuganov\AppData\Local\Temp\opencode\workshop-images-browser-itr048-dc8cee\node_modules\playwright\index.mjs'
./scripts/invoke-verify.ps1 -SessionId $id -Command 'dotnet run --project tests/TasksTerminalPolicySmoke/TasksTerminalPolicySmoke.csproj -- artifacts/terminal-policy-repeat-01'
./scripts/invoke-verify.ps1 -SessionId $id -Command 'node tests/TasksTerminalPolicySmoke/browser.mjs artifacts/wish6-tasks-0129-final/tasks artifacts/terminal-browser-repeat-01'
./scripts/invoke-verify.ps1 -SessionId $id -Command 'node tests/TasksTerminalPolicySmoke/installed.mjs artifacts/terminal-installed-repeat-01'
```

Последняя команда рассчитана на установленную0.1.29 и существующую исходную связь;
её отсутствие — отказ теста, не разрешение создать/удалить связь. Числовой viewport
и изменение размера окна не используются. Сохранение live политики и реальный LLM
не проверяются: без выбора пользователя политика остаётся пустой.
