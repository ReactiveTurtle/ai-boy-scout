# Проектная панель приложения: сценарии и HTTP-проверки

Первый декларативный блок панели — именованный состав запуска над существующим managed application runtime. Пример: кнопки «Только API» и «API + Web» для разных явных наборов `startComponents` одного профиля. Команды, HTML/JavaScript и произвольные URL панель не содержит.

Установлен 20.11.2026 штатным полным обновлением, API/UI ready. Реальный запуск через редактор/кнопки проверен на isolated HTTP/SQLite/Windows Job fixture в visible Chrome wide/narrow: `artifacts/application-panel/db0308b4eafa4e25a400590e983cce5c/`. На установленном пользовательском проекте проверен только editor с несохранённым draft: `artifacts/application-panel/installed-20261120-presets/installed-result.json` — PASS, revision=0, writes/errors=[], panel/profile не изменены. Существующие проекты этой проверкой не перенастраивались и Service Management не запускался.

HTTP-readiness установлен следующим полным обновлением 20.11.2026: API/UI ready на `http://127.0.0.1:5207`, лог `artifacts/application-panel/c1621920f9444472a68c742a0b562c96/update.log`. Installed read-only editor check с несохранёнными preset/HTTP drafts — `artifacts/application-panel/installed-20261120-readiness/installed-result.json`: PASS, revision=0, writes/errors=[], panel/profile неизменны, без HTTP-probe или запуска пользовательского проекта. Полный operational запуск/probe/stop проверен на изолированном listener, не на Service Management.

## Настройка

**Проект → Настройки → Панель приложения**. До 16 сценариев, у каждого UUID, уникальное название до 120 символов и явно выбранные компоненты с зависимостями. У профиля без `startComponents` сценарий означает прежний полный запуск; отдельные services профиля — не альтернативные сценарии, они запускаются вместе.

Настройка сохраняется в `project_application_panels`, не меняет версию/файлы executable launch bundle и может редактироваться при работающем приложении. Ранее выбранный источник — TodoGraph editor. Существующие `.todograph/launch` scripts продолжают обслуживаться прежним reviewed-процессом; их данные/история не мигрируются этой доработкой.

Редактор сохраняет черновик при ошибке/CAS-конфликте и запрашивает явный отказ от него перед перечитыванием. Новый сценарий не выбирает компоненты и зависимости автоматически. Удаление/переименование metadata не останавливает процесс и не меняет уже запущенный состав.

## В задаче

- Без сценариев остаётся обычная кнопка и прежний ручной выбор компонентов.
- При настроенной панели видны кнопки с названием и составом; ручной выбор раскрывается отдельно. Запуск не требует дополнительного вопроса, но не заменяет согласование тестового сценария/прав.
- Клиент отправляет ID preset и точные ревизии; компоненты разрешаются **на сервере**, а не из свободного payload кнопки.
- Повтор того же сценария/версии идемпотентен. Другой сценарий или его новая версия не переключает живой экземпляр: сначала явно остановить свой запуск.
- Статус показывает фактическое исходное имя/версию панели и выбранный при запуске состав, даже если metadata после этого поменялись. Эта origin живёт вместе с существующим in-memory managed instance; restart API не восстанавливает/не повторяет процессы автоматически.
- Worktree, архив, занятые порты, владение Job/descendants и stop сохраняют прежние guards. Preset не запускается в main checkout вместо отсутствующего task worktree и не освобождает чужие порты.
- Неактуальные ссылки на компоненты дают явную причину недоступности всей панели. Вместо незаметного полного запуска требуется исправить metadata; ручной состав актуального профиля остаётся отдельной возможностью.
- `Running/Owned` — process/TCP evidence, **не HTTP-ready**, не успешный E2E и не приёмка человека. Результат настроенных HTTP-проверок показывается отдельно.

Host проверяет объявленный набор и передаёт его reviewed launcher в `TODOGRAPH_APPLICATION_COMPONENTS`. Само соблюдение выбора произвольным PowerShell остаётся обязанностью launcher: панель не является sandbox и не доказывает поведение скрипта по его тексту. Fixture проверяет настоящий процесс, получивший точный набор, а не реальный состав Service Management.

## API

`GET /api/projects/{projectId}/application-panel`:

```json
{
  "revision": 1,
  "profileVersion": "current executable profile fingerprint",
  "definition": { "launches": [
    { "id": "UUID", "title": "API и Web", "components": ["Api", "Web"] }
  ] },
  "unavailableReason": null
}
```

`components:null` разрешён только для legacy профиля без выбора компонентов. Для component profile нужен непустой явный набор, включая зависимости. Сохранение нормализует имена/порядок по текущему профилю, не расширяя выбор.

- `PUT` того же URL: `{expectedRevision, expectedProfileVersion, definition}`. Metadata CAS и проверка актуального profile fingerprint; stale → 409, неверный состав/дубли/лишние command fields → 400.
- `POST /api/projects/{projectId}/tasks/{taskId}/application/launch-preset`: `{presetId, expectedRevision, expectedProfileVersion}`. Точный preset этой панели, привязка task/project и текущий executable fingerprint проверяются до запуска. В runtime профиль перепроверяется под его lock. SQLite transaction не пересекает запуск процесса.
- `GET/POST` обычных task application status/start/stop сохраняют прежний контракт и дополнительно возвращают `panel` и `launchPreset`, когда capability доступна. `selectedComponents` — фактически выбранный при запуске состав, не автозаполнение чекбоксов и не отчёт о готовности всех компонентов.
- Редактирование и preset-start доступны только loopback, с same-origin / cross-site guards; partial hosts без registered panel store не обещают capability и возвращают 404 на panel endpoints, старый запуск остаётся рабочим.
- Принятая ревизия панели — snapshot запуска. Последующая concurrent metadata-правка не меняет принятый состав/origin; stale запрос, который прочитал новую ревизию, отклоняется. Панель не является исполняемой конфигурацией.

## Агенты

`TaskApplicationAgentAccess` содержит правила named preset до первого рабочего запроса и при продолжении: сначала читать status.panel, выбирать только согласованный состав, передавать offered ID + обе ревизии, проверять unavailableReason и не менять живую composition. Discovery `/api/projects/{projectId}/application` передаёт те же инструкции. У task-агентов нет разрешения редактировать панель или executable profile.

Feedback coordinator различает `prepareApplication` (executable bundle) и отдельную подготовку metadata панели. Интеграция `prepareApplicationPanel`/`applyApplicationPanel` установлена и проверена в ITR-013, подробности ниже. Read-only/checker/tool-driven и task-агентам права редактирования live панели не добавляются.

### Внутренний кандидат панели (ITR-010)

Статус20.11.2026: candidate/MCP/adapter, прежние runtime регрессии, миграции и Release build прошли; BSR-000351/353/354 закрыты. После разрешённого восстановления вспомогательных файлов повторные проверки и штатное полное обновление завершены: API/UI ready на `http://127.0.0.1:5207`. Логи: `artifacts/process-feedback-draft-mcp/e09594a091914a4d908d6d8b22c81838/{verification,update}.log`. Installed visible Chrome editor/schema check — `artifacts/application-panel/installed-20261120-panel-candidate/installed-result.json`: PASS, revision=0, panel/profile неизменны, writes/errors=[], миграция/scope columns/unique indexes подтверждены read-only; candidate rows не создавались. Сам ITR-010 предоставляет только внутренний слой; coordinator-функция подключена последующим ITR-013 ниже.

Подготовительный слой хранит отдельную `application_panel_preparations`, не live панель и не candidate исполняемых скриптов. Host может привязать существующий scoped draft MCP к одному panel candidate. `draft_read/find/edit` показывают `documentKind=ApplicationPanel`; запись проверяет current panel/profile/process/generation, назначенную сессию и состояние Editing. Сохраняется полный валидный JSON с явными `launches` и `checks`, текущим каталогом сервисов/компонентов и сохранением UUID. Невалидная правка, чужой caller или устаревшая база не меняют ни candidate, ни live configuration.

Исполнитель получает правила до tools: профиль и metadata — данные, неизвестные endpoints не угадываются, JSON/источники не исполняются. По явному выбору пользователя 20.11.2026 этому новому режиму разрешён широкий native read/glob/grep, включая external_directory. Это **не** sandbox проекта или защита секретов: native junction/search ограничения подтверждены экспериментом (`BSR-000349/350`) и не объявлены исправленными. Избегать секретов/не относящихся к заданию файлов — обязательная инструкция, а не обещание OS-изоляции. Native edit/shell/execute/web/остальные MCP actions остаются denied; запись разрешена только в назначенный candidate. После рабочего turn/отмены и при completed recovery native доступ отзывается, completed work не повторяется.

ITR-010 предоставляет только внутренний candidate foundation. Последующий ITR-013 подключает coordinator prepare/report/apply и установлен отдельным обновлением. Обычные task-агенты не получают live PUT, а coordinator `prepareApplication` по-прежнему не создаёт preset/check. Ни подготовка, ни правка JSON не запускает процессы/probes, не возобновляет задачи и не доказывает HTTP-ready.

Проверки candidate MCP/SQLite/реального draft-agent adapter добавлены в `tests/ProcessFeedbackDraftMcpSmoke`; сохраняется изолированный `panel-candidate-result.json`. Управляемый ответ model fixture проверяет доставку контракта и сохранение через настоящие tools, а не качество выбора endpoints живой моделью.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .agent-work/tasks/project-stage-automation/verify-panel-candidate.ps1 -SessionId '<уникальный ID>'
```

Повтор installed read-only editor/schema проверки (не coordinator authoring E2E, без запуска/probe/сохранения):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<уникальный ID>' -Command 'node tests/ApplicationPanelSmoke/installed.cjs C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/repair-chain-browser-a91d/node_modules/playwright 37db93da-0111-4b8f-ba22-db7b003d91bb artifacts/application-panel/installed-repeat-panel-candidate --candidate-schema'
```

### Подготовка и активация координатором (ITR-013)

Один feedback executor готовит отдельный кандидат панели, а не редактирует live metadata от имени task-агента. `ApplicationPanelProjects` в snapshot координатора содержит только серверные eligible project IDs с читаемым managed launch profile, текущие panel revision/profileVersion, компоненты/зависимости и service name/directory/ports — без executable commands. При отсутствии такого проекта сначала требуется настроить запуск; неоднозначность выбора проекта не разрешается ID из агентского текста.

- `prepareApplicationPanel`: полное assignment до16000 символов, `applicationPanel={projectId,expectedRevision,expectedProfileVersion,preparationId:null,draftRevision:null}`, `application:null`, `stageScripts:null`, `followUps:[]`. Занятый definition/launch/scripts/repair slot не получает параллельного задания. Замена panel assignment останавливает прежнюю сессию и сохраняет ещё актуальный кандидат.
- Исполнитель использует прежние scoped `draft_find/read/edit` и принятый broad read-only native inspection. После рабочего turn native доступ отозван и writer закрыт; только затем отдельный `ApplicationPanelReport` запрашивает свободный отчёт с фактами/ограничениями. Ready не является публикацией.
- Ready snapshot содержит actual BaseSource/DraftSource/DraftRevision и Report. Координатор проверяет JSON по всем требованиям и фактам, не принимает один лишь отчёт. `applyApplicationPanel`: `assignment:null`, команда с точными offered project/revision/profileVersion/preparationId/draftRevision, остальные команды null и `followUps:[]`.
- Активация проверяет scope/generation/process revision/session/base/report/hash, повторно проверяет panel/profile CAS и сохраняет metadata + состояние Applied + decision receipt в общей SQLite transaction. Сбой истории откатывает панель. Повтор accepted decision сверяет hash до stop и не публикует второй раз. Прежние StageScripts fingerprints не меняются при отсутствии panel command.
- Ручная правка panel/profile, новый фидбек или версия процесса не затираются старым результатом; требуется новая постановка на актуальной базе. Неизвестный исход создания executor session не запускает автоматическое создание второй. Reporting recovery повторно использует durable report message без редактирования.
- `continue/status` относятся к текущей panel работе; Ready требует проверки, не continue. `pause` отзывает назначение, `work` явно переключает на definition работу; active panel нельзя скрыто закрыть через apply/dismiss или launch/scripts операцию.

UI переиспользует карточку единого исполнителя и историю, показывает «Панель приложения», статус, отчёт/ошибку и событие включения версии. Новый экран/компонент не добавлен. **Включение metadata не запускает приложение, HTTP-probes или задачи, не подтверждает HTTP-ready/E2E и не создаёт автоматическое продолжение задачи.**

Сохраняемый isolated runtime/scheduler/Chrome сценарий — `tests/ApplicationPanelCoordinatorSmoke/Program.cs` и `browser.cjs`. Проверяет реальные scoped writer/SQLite/HTTP/background scheduler и role projection wide/narrow; модель и editor replies управляемые. Реальный adapter/authenticated MCP отдельно покрывает прежний `ProcessFeedbackDraftMcpSmoke`. Качество выбора endpoints живой моделью не подтверждено.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .agent-work/tasks/project-stage-automation/verify-panel-coordinator.ps1 -SessionId '<уникальный ID>'
```

Полная команда объединяет UI build, coordinator browser/runtime, MCP/adapter, прежние draft/stage/readiness/context/migration регрессии и Release под одной общей блокировкой. Прогон20.11.2026 — PASS: `artifacts/application-panel-coordinator/64a7e954e5eb47df90553c3e42b5c475/verification.log`; финальный status/coordinator/Chrome/stage/context/Release — `artifacts/application-panel-coordinator/50dfa6cbc52440b5aa778142ce00bb65/verification.log`.

Штатное полное обновление завершено API/UI ready на5207; `update.log` в последней папке. После публикации та же цепочка prepare→closed report→exact activation, rollback/replay/fences/status и настоящий scheduler/Chrome проверены на **точных опубликованных DLL/UI в отдельной fixture**, а не на реальном Service Management: `artifacts/application-panel-coordinator/e176f9726f6b4f2ab00bcc69d25cb2d9/`. Result фиксирует загруженный `TodoGraph.Module.dll` с SHA256 `473CC1F15E5D32571A10CC8476FB622B508C6B8883117A0434BAE41D4E7DC198`, совпавшим с output updater. Chrome1920/584, controls14px, overflow/errors/writes отсутствуют. На живом5207 отдельно проверен только read-only editor/schema: `artifacts/application-panel/installed-20261120-panel-coordinator/installed-result.json`, revision0, panel/profile неизменны, preparationsSeeded=false. Живая модель и её выбор endpoints не проверялись.

Повтор проверки опубликованной сборки и живого read-only editor (тестовая БД/проекты изолированы, DLL live приложения не перезаписываются):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .agent-work/tasks/project-stage-automation/verify-published-panel-coordinator.ps1 -SessionId '<уникальный ID>'
```

## HTTP-готовность управляемого экземпляра

В том же редакторе можно сохранить до 8 HTTP-проверок. Каждая содержит UUID, уникальное название до 120 символов, имя сервиса профиля, необязательный компонент запуска, порт 1–65535, путь от `/` (до 512 символов, без query/fragment/backslash/control), ожидаемый статус 200–299 и timeout 1–10 секунд. `component:null` означает любой выбранный состав; иначе проверка применяется только при запуске указанного компонента. Сервис и компонент нормализуются по профилю.

```json
{
  "launches": [],
  "checks": [{
    "id": "UUID", "title": "Готовность API", "service": "Coordinator",
    "component": "Api", "port": 5301, "path": "/health",
    "expectedStatus": 200, "timeoutSeconds": 3
  }]
}
```

Это metadata, не executable scripts. Сохранение и GET статуса не выполняют HTTP-запросы. Старый writer с отсутствующим/null `checks` сохраняет уже настроенные проверки; `checks:[]` явно удаляет их. Устаревшая ссылка проверки на сервис/компонент возвращается в `readinessUnavailableReason`, независимо от доступности корректных launch presets.

Список и число проверок видны компактно; сохранённые поля свёрнуты до запроса, новая проверка раскрывается для заполнения. В задаче ошибка/блокировка остаётся видимой без раскрытия всех HTTP-результатов.

### Запрос и доказательства

Живой managed status содержит `instanceId`. `POST /api/projects/{projectId}/tasks/{taskId}/application/check-readiness` принимает **только**:

```json
{
  "expectedPanelRevision": 1,
  "expectedProfileVersion": "offered profile fingerprint",
  "expectedInstanceId": "offered instance UUID"
}
```

Клиент не передаёт URL. Сервис строит `http://127.0.0.1:{port}{path}`, подтверждает владение TCP listener процессами **выбранного сервиса** Windows Job до запроса, после ожидания лимита и после ответа. Новый запуск получает новый UUID. После всех ответов повторно проверяются instance/worktree/profile/panel fences; поздний ответ старому scope не становится текущим успехом. SQLite transaction и runtime lock не пересекают сетевое ожидание; stop не ждёт HTTP.

Стандартный .NET `HttpClient` выполняет GET с `ResponseHeadersRead`, без автоматических redirect, proxy, credentials, cookies, распаковки, переиспользования соединений или хранения тела ответа. Максимум четыре сетевых запроса одновременно на хост; timeout включает ожидание этого лимита, connect дополнительно ограничен 2 секундами. Несовпадение ожидаемого статуса, timeout и неподтверждённый порт не являются успехом. Даже HTTP 200 от Docker/nginx вне управляемого Job не подтверждает готовность этой задачи и не запрашивается намеренно.

Report содержит `instanceId`, `panelRevision`, `profileVersion`, `state`, `checks`, `error`, `observedAt`. В каждой check observation — ID/title, фиксированный URL, state, statusCode/error и время. Общие состояния: `Passed`, `Failed`, `NotConfigured`, `NotApplicable`, `Unavailable`, `Superseded`; отдельные проверки также возвращают `TimedOut` и `Unconfirmed`. `Passed` означает только прохождение всех **применимых настроенных** проверок, не E2E/приёмку и не покрытие остальных компонентов.

UI автоматически вызывает scoped POST при наблюдении живого настроенного экземпляра; явная кнопка повторяет проверку. Во время запроса показано ожидание, а ошибка/смена scope не сохраняет текущий успех. Время наблюдения показано отдельно; результат считается свежим не дольше 10 секунд. Нет фонового мониторинга закрытых задач, persisted readiness-cache, автозапуска или автоматического перезапуска.

Task-agent получает до первого рабочего запроса, при продолжении и в discovery точный task-scoped URL, поля scope, правила обработки недоступности/устаревания и ограничения доказательств. API-only агент явно вызывает POST: GET status/start не делает его за агента. Это не даёт агентам прав менять настройки либо обходить неподтверждённого владельца прямым probe.

### Ограничения

Native TCP ownership — снимок, а не абсолютная сетевая изоляция: между precheck и connect возможен rebind. Postcheck и fences исключают приписывание позднего/неподтверждённого успеха текущему экземпляру, но не обещают network sandbox. Безопасность GET endpoint остаётся частью выбранной пользователем конфигурации; не указывайте action endpoint или секреты в пути. HTTPS/auth и общий ownership-контракт внешних стендов в этот срез не входят.

## Проверка и повтор

`tests/ApplicationPanelSmoke` — отдельные HTTP/SQLite/managed Windows Job/Kestrel fixture. Сам listener получает точные env/components/CWD/task ID и отвечает HTTP; профиль/metadata публикация не являются доказательством успеха без этого запроса. Проверяются CAS, состав/зависимости, чужой проект/задача, лишние поля, stale profile, origin после metadata edit, live composition rejection, idempotency и legacy-поведение. Настоящие Service Management процессы/исходная задача не запускаются.

Сохраняемый UI-сценарий: `tests/ApplicationPanelSmoke/browser.cjs`. Видимый Google Chrome (`--start-maximized`, `viewport:null`), narrow через настоящее окно; редактор → save/reload/CAS → реальный preset-start в fixture → exact child HTTP evidence → stop. Широкие/узкие снимки, вычисленные размеры и результат хранятся рядом с fixture DB.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .agent-work/tasks/project-stage-automation/verify-panel.ps1 -SessionId '<уникальный ID>'
```

Скрипт берёт общую блокировку: UI build → новая Chrome/runtime fixture → stage runtime/фактические агентские prompts → scripts coordinator → прежний TaskApplicationSmoke (без браузерной части) → fresh/upgrade migration → Release AppHost build.

HTTP-сценарий — `tests/ApplicationPanelSmoke/readiness.cjs`: сохранение/reload/validation в редакторе → managed launch → автоматическое 503→200 независимо от process Running → redirect/timeout → stop во время удерживаемого probe. Снимки широкого/узкого реального окна Chrome, размеры полей/кнопок и отчёты API сохраняются в `artifacts/application-panel/<fixture UUID>/`. Серверный `--readiness` дополнительно проверяет чужой listener без сетевого запроса к нему, no-cookie/no-body, legacy writers и stop/restart/metadata fences.

Повтор HTTP-проверок вместе с предыдущими регрессиями:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .agent-work/tasks/project-stage-automation/verify-readiness.ps1 -SessionId '<уникальный ID>'
```

Итоговый isolated readiness прогон 20.11.2026: `artifacts/application-panel/c1621920f9444472a68c742a0b562c96/` — server/browser PASS; `verification.log` содержит также прежние preset/stage/coordinator/runtime/migration регрессии и Release AppHost build. `readiness-browser-result.json` фиксирует реальные 503/200/302, timeout и Superseded после stop; errors/serverErrors пусты. Focused wide/narrow снимки осмотрены, поля 16px и кнопки 14px, без overflow/наложений.

Установленная версия проверяется **без записей и запуска** через `tests/ApplicationPanelSmoke/installed.cjs`: открывает editor и несохранённый draft, блокирует browser writes, сверяет panel/profile до/после.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<уникальный ID>' -Command 'node tests/ApplicationPanelSmoke/installed.cjs C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/repair-chain-browser-a91d/node_modules/playwright 37db93da-0111-4b8f-ba22-db7b003d91bb artifacts/application-panel/installed-repeat'
```

## Намеренно не добавлено

Новые исполняемые действия, одновременно работающие presets одной задачи, автоматический restart/смена состава, внешние неподтверждённые endpoints, визуальный HTML/JS builder и новая библиотека форм/мониторинга. Angular Forms/Button/semantic tokens и стандартный .NET HttpClient достаточны; JSON Forms оценён в ITR-004, URL health-check библиотека — в ITR-006, но они не решают task ownership/freshness и не добавлены.
