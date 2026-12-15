# Явный worktree Jira-задачи — ITR-024

## Общая owner-owned форма (ITR-026)

Tasks больше не содержит своего composer/models создания. `creation.ui` описывает
объявленный contribution владельца, SDK selection монтирует только creator.
Private `creation-ui/track` вызывается собственным UI владельца и через его
caller-bound API регистрирует native RequestId в Tasks ДО native submit.
`creation.result`/worker подтверждают результат независимо от открытой страницы;
manual/AI/Question/CreatedUnlinked используют одну owner форму.

Расширенный actual runtime: прежняя команда с `--owner-ui` проверяет public UI
descriptor, tracking→original private AI/manual native→link, Question/continuation,
CAS/replay/direct spoof403. `owner-ui-result.json` не доказывает browser.
`tests/PluginDiscoverySmoke/contribution-scope.mjs` проверяет SDK selection с DOM
double: no siblings, missing/disabled, scope/late import/disposal.

Установленный `installed.mjs` открывает форму без серверных записей: только ответ
на Tasks `/creation/open` явно browser-only fixture. Сам component владельца,
его загрузка/ветки/AI profile — настоящие installed assets/GET. Submit не нажимается;
source event не выдаётся за серверную квитанцию. Нет user link/worktree/Jira writes.
Chrome только видимый/maximized/viewport:null, без размеров окна или narrow.

Подготовленные финальные пакеты: `artifacts/tasks-plugin/prepared-026-tasks-7d3e61bf-04/tasks`
и `artifacts/tasks-plugin/prepared-026-worktrees-7d3e61bf-04/git-worktrees`.
Повтор backend-проверки (отдельный новый output, без настоящего AI):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-session-id>' -Command 'node tests/PluginDiscoverySmoke/contribution-scope.mjs; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/TasksWorktreeActionsSmoke -- artifacts/tasks-plugin/prepared-026-tasks-7d3e61bf-03/tasks artifacts/tasks-plugin/prepared-026-worktrees-7d3e61bf-03/git-worktrees artifacts/tasks-plugin/owner-ui-repeat-<new-id> --owner-ui }'
```

Installed UI повтор после штатного обновления (обычный visible Chrome, без GPU flags):

```powershell
$env:PLAYWRIGHT_MODULE = 'C:\Users\denis.aktuganov\AppData\Local\Temp\opencode\workshop-images-browser-itr048-dc8cee\node_modules\playwright\index.mjs'
$env:TASKS_CHROME_MODE = 'automation'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-session-id>' -Command 'node tests/TasksWorktreeActionsSmoke/installed.mjs artifacts/tasks-plugin/owner-ui-installed-repeat-<new-id> 37db93da-0111-4b8f-ba22-db7b003d91bb'
```

Проверено ITR-026 на packages03: `owner-ui-runtime-026-7d3e61bf-03/{result,owner-ui-result}.json`
PASS, включая AInbox unavailable→restore/open-no-execute и restart/6collections;
`owner-ui-installed-026-7d3e61bf-03/result.json` PASS в видимом maximized Chrome без
GPU flags. PNG installed-create-wide/installed-worktree-final просмотрены/native shown.
Opening binding — browser-only fixture, остальная форма настоящего владельца.
Новый `owner-ui-state.mjs` загружает actual CreateWorktree с Lit/DOM doubles:
tracking перед native, rejected ACK не отправляет native, Unknown сохраняет ID,
bound close не отменяет/не повторяет, standalone unchanged, open не исполняет.
Он PASS, но не заменяет браузерную проверку.

`automation` здесь — штатный Playwright `channel: chrome`, `headless: false`,
`--start-maximized`, `viewport: null`; не Chromium/headless/искусственный viewport.
Обычный `normal` Chrome также открывался, но отдельные запуски зависали на CDP.

Финальные UI-only corrections packages04: owner2.2.5 (можно закрыть bound dialog
во время работы), tasks0.1.12 (видимые recovery/cancel actions прежних legacy intents
без отдельной формы). Backend байты сравниваются с packages03; installed.mjs теперь
проверяет эти версии и дополнительно ждёт готовые model pickers перед снимком.

Финальный installed04 PASS на0.1.12/2.2.5:
`artifacts/tasks-plugin/owner-ui-installed-026-7d3e61bf-04/result.json`.
Модели загружены, форма одна, inputs16px/overflowfalse/errors/forbidden=[], настоящее
maximized Chrome окно. Browser-only busy-close сохраняет original pending ID;
opening binding также browser-only fixture, native AI не запускался. PNG
`installed-create-wide.png`/`installed-worktree-final.png` просмотрены и native shown.
`owner-ui-state.mjs` дополнительно PASS actual Tasks template legacy recovery/cancel
и отсутствие duplicate composer. Штатные updates Completed/Running; hashes20/22
совпали с packages04 (`artifacts/tasks-plugin/update-026-7d3e61bf/after.json`).

Проверка двух настоящих isolated-пакетов через private HTTP/public API и настоящего
Git creator. Все репозитории и данные создаются в **новом** output. Planner — fixture,
не настоящая модель; платные/native ИИ-сессии не создаются. Связи пользовательских
задач и пользовательские worktree не изменяются.

```powershell
$env:PLAYWRIGHT_MODULE = 'C:\Users\denis.aktuganov\AppData\Local\Temp\opencode\workshop-images-browser-itr048-dc8cee\node_modules\playwright\index.mjs'
$env:TASKS_CHROME_MODE = 'normal'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-session-id>' -Command 'dotnet run --project tests/TasksWorktreeActionsSmoke -- <готовый-tasks-пакет> <готовый-git-worktrees-пакет> artifacts/tasks-plugin/worktree-repeat-<new-id> --browser'
```

Без `--browser` проверяются CAS/replay/project isolation, отсутствие автопривязки,
быстрый durable submit, один активный planner совместно с прежним API, 16 ожидающих,
отмена очереди, настоящий worktree без upstream, Question/ответ, CreatedUnlinked при
ручном изменении связи, AInbox unavailable→delivery→retry/defer/decline/resume,
сохранение связей после restart и шесть collection/reload каждого владельца.

`browser.mjs`: видимый maximized Google Chrome, viewport:null; явный выбор, потерянный
ACK связи→reload→receipt без повторного POST, создание/привязка, только реальное
maximized окно и типографика форм; narrow/resizing удалены по актуальному правилу.
HTTP недоступность не лечится увеличением таймаута;
navigation trace сохраняется при сбое. `before-browser.json` не доказывает browser,
restart или collections; финальный `result.json` записывается только после них.

Подтверждённый промежуточный runtime результат:
`artifacts/tasks-plugin/worktree-runtime-024-7d3e61bf-05/result.json` — PASS пакетов
`prepared-024[-worktrees]-7d3e61bf-04`. Последующие правки требуют нового результата.
Предыдущий run04 с timeout Chrome и compile failures не являются PASS.

Финальные пакеты: `artifacts/tasks-plugin/prepared-024-7d3e61bf-06/tasks` и
`artifacts/tasks-plugin/prepared-024-worktrees-7d3e61bf-06/git-worktrees`.
`artifacts/tasks-plugin/worktree-runtime-024-7d3e61bf-09/result.json` — PASS:
включая явный retry исходного durable ID после переполнения очереди и сохранение
прежнего private create-ai/replay. Maximum=1,7planner calls, restart/6collections.
Run08 не PASS: fixture посылал лишнее expectedRevision в strict private create-ai DTO;
после исправления fixture run09 прошёл на тех же неизменённых пакетах.

Исторический блокер10Dec (до установки): ordinary Chrome run06
остановился на CDP attach. Независимый минимальный probe без TodoGraph:
`artifacts/tasks-plugin/chrome-diagnostic-024-7d3e61bf-01/result.json` — Page.enable/
Network.enable timeout, requests=[]; причина не установлена. --disable-gpu требует
отдельного решения, автоматический headless/другой браузер/увеличение timeout запрещены.
Оставшийся собственный run06 Chrome закрыт адресным Browser.close; общий helper не
менялся (существующий BSR-000511, не новый дубль).

Точный runtime повтор без браузера (новый output):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-session-id>' -Command 'dotnet run --project tests/TasksWorktreeActionsSmoke -- artifacts/tasks-plugin/prepared-024-7d3e61bf-06/tasks artifacts/tasks-plugin/prepared-024-worktrees-7d3e61bf-06/git-worktrees artifacts/tasks-plugin/worktree-repeat-<new-id>'
```

Регрессии на финальном tasks пакете PASS: `artifacts/tasks-plugin/`
`worktree-sprint-regression-024-7d3e61bf-01` и
`worktree-status-regression-024-7d3e61bf-01`; прежние actual HTTP/worker,
bearer/DPAPI/no redirect, isolation, restart/6collections сохранены.

Установленный read-only сценарий: `installed.mjs <NEW-output> <projectId>`; запрещает
не-GET запросы и внешние origins, не сохраняет связь/настройки и не создаёт worktree.

## Установка11Dec

По «Да установи сразу» tasks0.1.9 установлен штатным scoped Update
`b2bbd174-8e15-4f3e-b19c-901f03c0bb28` — Completed/Running. Git-worktrees уже был
отдельно обновлён до2.1.3 с нужным creation API;2.1.2 не устанавливался поверх него.
Read-only after-check: `artifacts/tasks-plugin/update-024-7d3e61bf/after.json`:
17managed files совпали,167tasks/0links, прежнее обращение Jira не разрешалось.

Installed Chrome01 с согласованным --disable-gpu снова остановился на CDP attach
до навигации. `artifacts/tasks-plugin/worktree-installed-024-7d3e61bf-01/failure.json`:
UI **не проверен**, скриншотов нет. Системные настройки не менялись. Узкие окна и
программный resize не выполняются, только --start-maximized/viewport:null.

```powershell
$env:PLAYWRIGHT_MODULE = 'C:\Users\denis.aktuganov\AppData\Local\Temp\opencode\workshop-images-browser-itr048-dc8cee\node_modules\playwright\index.mjs'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-session-id>' -Command 'node tests/TasksWorktreeActionsSmoke/installed.mjs artifacts/tasks-plugin/worktree-installed-repeat-<new-id> 37db93da-0111-4b8f-ba22-db7b003d91bb --disable-gpu'
```
