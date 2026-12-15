# Скрипты проекта на границах этапов

Каталог PowerShell-скриптов и привязки к конкретным `(проект, процесс, этап, Before/After)`. Источник настройки — редактор **Проект → Настройки → Скрипты этапов**. ITR-003 добавляет подготовку/проверку/публикацию через самоулучшение. Первый отдельный блок настраиваемой панели приложения (именованные сценарии) описан в `docs/project-application-panel.md`; он не меняет lifecycle hooks.

Установлен 19.11.2026 штатным полным обновлением. Изолированный worker/HTTP/SQLite/PowerShell сценарий, Chrome wide/narrow и workflow/migration регрессии прошли. На установленном 5207 отдельно проверены сохранение и перечитывание непривязанного скрипта с уборкой собственного элемента; пользовательские задачи и Service Management не запускались. Evidence: `artifacts/stage-automation/97594df2120b41f4bf350ad8833673e9/` и `artifacts/stage-automation/installed-20261119-stage-hooks/`.

ITR-003 также установлен 19.11.2026: полный update прошёл HTTP-ready API/UI. Coordinator/MCP/adapter/scheduler/Chrome и runtime/tool/migration проверки прошли; итоговые evidence — `artifacts/stage-scripts-coordinator/38f9566a27d5448fbafd46c178e54094/`. На установленном хосте visible Chrome проверил проектный вход в форму без отправки, feedback GET=200 и неизменность настройки revision=2: `artifacts/stage-scripts-coordinator/installed-20261119-stage-hooks/`. Это не прогон новой authoring-цепочки с реальной моделью на пользовательском проекте.

## Поведение

- Сохранение включает привязки для новых исполнений этапов без подтверждения каждого запуска. Скрипты исполняются с правами процесса TodoGraph; Windows Job — управление потомками, не security sandbox.
- `Before` выполняется перед первой работой данного execution. `After` — после проверки результата и workflow, до сохранения перехода. Запрос ответа человека, отдельный native turn и работа bounded artifact executor не являются завершением этапа.
- Порядок — порядок привязок в сохранённом массиве. Один скрипт может иметь разные привязки, в том числе Before и After одного этапа; одинаковые привязки запрещены.
- При первом host-входе до dispatch закрепляются версия настройки, команды обоих моментов, рабочая папка и fingerprint. Правка настройки не подменяет этот план. Если execution уже имеет native chat/tool turn, но ещё не имеет плана, он получает historical пустой план: новые команды не добавляются задним числом.
- `Succeeded` переиспользуется при продолжении и восстановлении. Durable `Running` записывается до внешнего эффекта. После потери владельца получается `Unknown`, не автоматический replay. Другой живой владелец удерживает исполнение. SQLite и внешний процесс не образуют распределённую транзакцию; exactly-once внешних эффектов не обещается.
- Ошибка, timeout, cancellation, неизвестный исход или повреждение плана не позволяют объявить переход успешным. Нативный путь сохраняет блокировку на **исходном**, не следующем этапе. Tool-driven путь проверяет candidate вне action transaction, выполняет after scripts без открытой транзакции SQLite, затем повторно проверяет условия в обычном атомарном действии.
- После устранения причины явный штатный **повтор этапа** создаёт новый execution и выбирает исправленную настройку. Перед повтором Unknown сначала проверить реальные внешние эффекты. Stop/resume сам по себе не разрешает повтор старого скрипта.
- Скрипты конечные. Их дочерние процессы входят в Windows Job и не переживают закрытие runner, в том числе отмену. Для приложения использовать отдельный управляемый application API; не оставлять неучтённые фоновые процессы.

## Контекст команды

Рабочая папка — `run.DirectoryForExecution`, то есть папка данного этапа, без угадывания другого checkout. Переменные:

- `TODOGRAPH_PROJECT_ID`, `TODOGRAPH_TASK_ID`, `TODOGRAPH_RUN_ID`;
- `TODOGRAPH_STAGE_EXECUTION_ID`, `TODOGRAPH_STAGE_DIRECTORY`;
- `TODOGRAPH_SCRIPT_PHASE`, `TODOGRAPH_SCRIPT_ATTEMPT_ID` (стабильный ID попытки, пригоден для проектной идемпотентности).

Команда PowerShell может вызывать разрешённые проектные scripts/CLI. Лимиты: 32 скрипта, 256 привязок, название 200 символов, команда 8000 UTF-16 символов, timeout 0–86400 секунд (0 — без ограничения). Более длинные реализации размещать в проектном файле и вызывать короткой командой; версия **внешнего файла** не закрепляется этим первым срезом, поэтому сохранение команды не доказывает неизменность всего вызываемого кода.

Соблюдение проектных build/test locks остаётся ответственностью команды; host не создаёт второй конкурирующий протокол блокировки. Вывод stdout/stderr объединён, последние строки ограничены runner; сохранённый текст дополнительно ограничен 16000 символами с явным указанием сокращения. Не выводить секреты. Успешный exit code не доказывает HTTP-ready или прохождение тестов.

## API и UI

- `GET /api/projects/{projectId}/stage-automation` → `{revision, definition:{scripts,bindings}}`.
- `PUT` того же URL → `{expectedRevision,definition}`. Проверяются IDs, фазы, принадлежность этапа процессу, дубли и лимиты. Stale revision → 409 без перезаписи сохранённой настройки. UI сохраняет черновик при ошибке и требует явного отказа от него перед перечитыванием.
- `GET /api/projects/{projectId}/tasks/{taskId}/stage-automation` → закреплённые планы и попытки **этой** задачи с версией, title, фазой, состоянием, временем, кодом завершения, ошибкой и выводом. Привязка чужого task/project → 404. Изменение/повтор попытки через этот API не предоставляются.
- Маршруты loopback-only; чужой Origin/cross-site запрос отклоняется. Редактор явно предупреждает об автоматическом исполнении с правами TodoGraph.
- Краткое состояние и точка раскрытия диагностики видны над вкладками задачи, в том числе при блокировке; подробный вывод изначально свёрнут.

## Агенты

Обычный агент получает предупреждение и точный task-scoped Scripts URL вместе с `TaskApplicationAgentAccess` до рабочей команды, включая продолжение. Tool-driven coordinator получает правило в контракте, `work_state.hostScripts` и описаниях `work_state`/`stage_complete`; executor видит host-owned состояния через свой `work_state`, но не получает новых инструментов. Выполнение host hooks не даёт task-агенту shell/runtime, не заменяет согласование тестов и не является приёмкой человека. Не редактировать/регистрировать/повторять скрипты в обход host.

Прежняя подготовка кандидатов через фидбек-координатор удалена вместе с разделом
«Самоулучшение». Действующие настройки `project_stage_automation` и закреплённые
runtime-планы остаются. См. [границы удаления](self-improvement-removal.md).

## Проверка

Из корня репозитория, один общий SessionId:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<ID сессии>' -Command 'npm.cmd run build:todo-graph; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/StageAutomationSmoke -- --browser C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/repair-chain-browser-a91d/node_modules/playwright }; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/ToolWorkSmoke }; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/TodoGraphMigrationDriftSmoke }'
```

Fixture использует отдельную SQLite БД и временные проектные каталоги в `artifacts/stage-automation/<id>`, настоящий Windows Job/PowerShell и настоящий worker с controlled model adapter. Реальная модель и Service Management не запускаются. Проверяются порядок, human wait/continuation, pinned версия, late-result recovery, concurrent entry, Before/After failure, explicit retry, historical execution, Unknown, timeout/cancel, tool completion/idempotency/human gates, CAS/project isolation/origin и фактически передаваемые контракты.

Браузерный скрипт: `tests/StageAutomationSmoke/browser.cjs`. Видимый Google Chrome, `--start-maximized`, `viewport:null`; узкий экран проверяется изменением настоящего окна, не viewport. Сценарий сохраняет настройку через редактор, проверяет конфликт/сохранение черновика, выполняет сохранённые Before/After через тестовый host и показывает их настоящую диагностику в задаче. Размеры текста, отсутствие горизонтального переполнения, снимки и JSON-результат сохраняются рядом с fixture DB.

Короткая команда повтора всей цепочки:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .agent-work/tasks/project-stage-automation/verify.ps1 -SessionId stage-hooks-repeat-8a23c1f6
```

`tests/StageAutomationSmoke/installed.cjs` отдельно проверяет установленный редактор: сохраняет и перечитывает **непривязанный** тестовый скрипт, затем удаляет только собственный неизменённый элемент с CAS, сохраняя прочие настройки. Ни задача, ни приложение не запускаются/возобновляются; revision настройки увеличивается. Это операционная проверка UI/API на установленном host, не повтор исполнения скриптов в реальном Service Management.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId stage-hooks-installed-repeat-8a23c1f6 -Command 'node tests/StageAutomationSmoke/installed.cjs C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/repair-chain-browser-a91d/node_modules/playwright 37db93da-0111-4b8f-ba22-db7b003d91bb artifacts/stage-automation/installed-repeat'
```
