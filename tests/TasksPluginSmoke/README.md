# Tasks plugin: actual private HTTP + visible Chrome

## Общая «Доска Jira»0.1.15 (ITR-030/031)

Текущий API/проверки/команды — [TasksBoardSmoke](../TasksBoardSmoke/README.md).
Общая доска больше не использует project selector и project-Jira mutations.
Ниже — исторические evidence прежних версий; старый comprehensive Program.cs
пока содержит project-Jira ожидания и не объявляется PASS на0.1.15.
Global/private/native/regression проверки прошли, пакет установлен. Installed
данные167tasks/settings/statuses/AInbox сохранены; полная visual Chrome проверка
заблокирована screenshot/navigation timeout, PNG новой версии пока нет.

## Понятное восстановление и разделённые настройки0.1.14 (ITR-028/029)

`monitor-recovery-state.mjs` загружает actual monitor/SDK classes с Lit doubles:
404сохраняет original/no auto POST, ручной replay exact ID, duplicate guard,
completion, superseded CAS revision сохраняет history без ложного успеха,
late-project/storage-failure. Один инцидент — одно пользовательское сообщение;
RequestId/квитанции/AInbox transport не выводятся. `setup-state.mjs` сохраняет
проверки initial wizard и добавляет целевые секции без потери ввода.

`recovery-settings-installed.mjs`: actual installed assets/GET и реальные снимки
задач и трёх секций настроек. Transport recovery тестируется отдельно browser-only
fixture404→exact replay, без server commands. Existing problem/решение реального
пользователя не меняется. Visible maximized Chrome/viewport:null, без narrow/resize.

Проверено ITR-028/029: actual recovery/setup units PASS; scoped Update
`4c45c349-7071-48f4-a5c9-938c34057b7b` Succeeded/Completed/Running0.1.14,
20managed SHA match с `artifacts/tasks-plugin/prepared-028-tasks-7d3e61bf-02/tasks`.
Backend/deps byte-identical0.1.13, только manifest/JS. После transient sharing
violation клиента использовался только исходный Status (known BSR-000468).
`artifacts/tasks-plugin/recovery-settings-installed-028-7d3e61bf-02/result.json`
PASS ordinary Chrome (`TASKS_CHROME_MODE=normal`),167real tasks/single incident,
tabs below project/three sections/draft preserved/targeted transitions и fixture
exact replay. PNG `installed-final.png` и `installed-settings-{connection,source,statuses}.png`
просмотрены/native shown. Real Jira retry/settings save не выполнялись. Browser01
automation navigation timeout сохранён как failure, не masked PASS.

```powershell
$env:PLAYWRIGHT_MODULE = 'C:\Users\denis.aktuganov\AppData\Local\Temp\opencode\workshop-images-browser-itr048-dc8cee\node_modules\playwright\index.mjs'
$env:TASKS_CHROME_MODE = 'automation'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-session-id>' -Command 'node tests/TasksPluginSmoke/monitor-recovery-state.mjs; if ($LASTEXITCODE -eq 0) { node tests/TasksPluginSmoke/setup-state.mjs }; if ($LASTEXITCODE -eq 0) { node tests/TasksPluginSmoke/recovery-settings-installed.mjs artifacts/tasks-plugin/recovery-settings-repeat-<new-id> 37db93da-0111-4b8f-ba22-db7b003d91bb }'
```

## Раз в час / ручное обновление0.1.13 (ITR-027)

`--monitor` проверяет durable `NextAt = LastCycleAt + 1h`, что UI GET/idle ticks
не вызывают Jira, и что manual refresh до срока обновляет назначения. Сохраняет
`hourly-result.json` рядом с `result.json`. Часовой wall-clock soak не выполняется.
Прежние partial/delayed-page/pause/gate/disabled/receipts/AInbox/restart/6collections
сохраняются. Все HTTP идут только в собственный fixture, не production Jira.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-session-id>' -Command 'dotnet run --project tests/TasksPluginSmoke -- artifacts/tasks-plugin/prepared-027-tasks-7d3e61bf-01/tasks tests/TasksPluginSmoke/Fixture/bin/Release/net10.0 artifacts/tasks-plugin/hourly-runtime-repeat-<new-id> --monitor'
```

Установленный read-only повтор: actual assets/GET, no browser-only projection,
не отвечает на старое обращение, не запускает real Jira refresh за пользователя.

```powershell
$env:PLAYWRIGHT_MODULE = 'C:\Users\denis.aktuganov\AppData\Local\Temp\opencode\workshop-images-browser-itr048-dc8cee\node_modules\playwright\index.mjs'
$env:TASKS_CHROME_MODE = 'automation'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-session-id>' -Command 'node tests/TasksPluginSmoke/hourly-installed.mjs artifacts/tasks-plugin/hourly-installed-repeat-<new-id> 37db93da-0111-4b8f-ba22-db7b003d91bb'
```

Это visible Google Chrome `--start-maximized`/`viewport:null`, не headless и не
искусственное разрешение. Файл `hourly-installed.png`; узкие экраны не проверяются.

Evidence ITR-027: `artifacts/tasks-plugin/hourly-runtime-027-7d3e61bf-01/`
`hourly-result.json`/`result.json` PASS3600s/manual-before-due/idle-no-Jira,
restart/6collections. Scoped Update `f39b67da-4a3c-46c7-b495-1c20190d8f6c`
Completed/Running0.1.13; `update-027-7d3e61bf/after.json`20managed SHA match,
167tasks/0links/0creations. `hourly-installed-027-7d3e61bf-01/result.json` PASS,
PNG просмотрен/native shown; actual blocked monitor не возобновлялся, manual
refresh в installed UI не нажимался. Existing JiraTasksAccess/AInbox1183074 остаётся.

## Название/состояние спринта0.1.8 (ITR-022)

Проверенные артефакты:
- `artifacts/tasks-plugin/sprint-reader-022-7d3e61bf-01/result.json` — reader PASS.
- `artifacts/tasks-plugin/sprint-runtime-022-7d3e61bf-01/{result,sprints-result}.json`
  — private worker/reassignment/legacy/restart/6collections PASS; backend SHA совпал
  с финальным `artifacts/tasks-plugin/prepared-022-7d3e61bf-02/tasks`.
- `artifacts/tasks-plugin/sprint-live-022-7d3e61bf-01/result.json` — real Jira6known
  issues,2active memberships и4confirmed none; это не запись в registry/решение AInbox.
- `artifacts/tasks-plugin/sprint-browser-022-7d3e61bf-02/sprints-browser-result.json`
  PASS; `sprints-fixture-{wide,narrow,final}.png` просмотрены, native shown. Это
  тестовые данные, не подмена реальной Jira. Browser01 fonts-ready timeout не PASS;
  Retry02 с диагностикой ошибок прошёл без смены timeout/font/browser обходов.
- `artifacts/tasks-plugin/sprint-status-regression-022-7d3e61bf-01/statuses-result.json`
  — прежние order/colors/newfirst/CAS/receipts/6reloads/restart PASS.
- Scoped Update `72fb197f-add7-4adb-8c1f-4ba1499f9ff2` Completed/Running0.1.8,
  `artifacts/tasks-plugin/update-022-7d3e61bf/after.json` —17file hashes/167tasks,
  host99872/neighbors unchanged на09:52:08Z. После этой проверки host отдельно
  перезапустился (не агентом этой задачи), затем health=ok/tasks0.1.8/PID159276
  подтвердились; причина/инициатор restart не устанавливались.
- `artifacts/tasks-plugin/sprint-installed-022-7d3e61bf-03/result.json` — installed
  read-only Chrome PASS100rows/167total, все167legacyUnknown, noPOST/pageerror0,
  wide/narrow overflowfalse. В той же папке `installed-sprints-{wide,narrow,final}.png`
  — реальные просмотренные/native shown снимки. Actual known memberships пока не
  прочитаны worker из-за прежнего JiraTasksAccess/AInbox1183074, не подставлялись из
  live теста. Installed01 CDP timeout,02 navigation во время host outage не PASS;
 03после readiness, Playwright channelchrome/headlessfalse, а не другой браузер.

Установленный read-only повтор (новый output, existing Playwright, видимый Google Chrome):

```powershell
$env:PLAYWRIGHT_MODULE = 'C:\Users\denis.aktuganov\AppData\Local\Temp\opencode\workshop-images-browser-itr048-dc8cee\node_modules\playwright\index.mjs'
$env:TASKS_CHROME_MODE = 'automation' # штатный Playwright channel=chrome, НЕ headless
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-session-id>' -Command 'node tests/TasksPluginSmoke/sprints-installed.mjs artifacts/tasks-plugin/sprint-installed-repeat-my-id 37db93da-0111-4b8f-ba22-db7b003d91bb'
```

Скрипт запрещает POST и внешний origin, не отвечает на pending AInbox за пользователя,
не перезапускает наблюдение и не копирует live test sample в durable owner snapshot.
Существующий JiraTasksAccess/AInbox1183074 — отдельное прежнее ограничение. Старые
metadata до разрешённого чтения должны оставаться unknown, не ложным none.

Production reader tests: `tests/TasksJiraReaderSmoke/SprintTests.cs` и existing
reader suite: active/future/closed/multiple/empty/null, no field/no v2/omitted/string/
invalid state/id/name/duplicate/65memberships, legacy nullable metadata. Общие проверки
HTTP/auth/no-redirect/cancellation/bounded response/gate сохраняются. Runtime `--sprints`:
actual private worker→snapshot→reassignment closes sprint→pause→legacy field removal
в собственном fixture snapshot→6collections→restart; project isolation.

`sprints-browser.mjs` через `--sprints-browser`: visible ordinary maximized Chrome,
viewport:null; все6состояний/activefirst, long names/narrow/16px names/14px labels,
delayed GET keeps search/readAt, failed GET keeps shown memberships, reload. Legacy/
escaped HTML отдельно browser-only projection, не реальные Jira данные.

```powershell
$env:PLAYWRIGHT_MODULE = 'C:\Users\denis.aktuganov\AppData\Local\Temp\opencode\workshop-images-browser-itr048-dc8cee\node_modules\playwright\index.mjs'
$env:TASKS_CHROME_MODE = 'normal'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-session-id>' -Command 'node tests/TasksPluginSmoke/sprints-state.mjs; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/TasksJiraReaderSmoke -- artifacts/tasks-plugin/sprint-reader-repeat-my-id }; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/TasksPluginSmoke -- <готовый-пакет-tasks> tests/TasksPluginSmoke/Fixture/bin/Release/net10.0 artifacts/tasks-plugin/sprint-browser-repeat-my-id --sprints-browser }'
```

Read-only real production reader (не меняет worker/snapshot/AInbox/Jira) использует
только подтверждённую owner environment connection/pin и6already-known IDs. Секрет
не передаётся в argv/log/evidence. Повтор явно делает Jira GET, не решает прежнее
pending обращение за человека:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-session-id>' -Command 'dotnet run --project tests/TasksJiraReaderSmoke -- --live-sprints 37db93da-0111-4b8f-ba22-db7b003d91bb artifacts/tasks-plugin/sprint-live-repeat-my-id'
```

## Порядок и цвета статусов0.1.7 (ITR-020)

`statuses-state.mjs`: immutable sort до пагинации, natural issue key, contrast>=4.5,
новые статусы prepend при rebase, input draft/lastgood не исчезают при GET error,
lost ACK восстанавливается чтением receipt без нового POST, late-project GET rejected.
`--statuses` добавляет actual private HTTP/worker fixture: custom order+colors,
new-first/old-order unchanged, disappearance/reappearance/rename sameID, CAS/replay/
invalid input/disabled/project isolation,6reloads и restart. Никаких real Jira writes.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-session-id>' -Command 'node tests/TasksPluginSmoke/statuses-state.mjs; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/TasksPluginSmoke -- <готовый-пакет-tasks> tests/TasksPluginSmoke/Fixture/bin/Release/net10.0 artifacts/tasks-plugin/status-replay-my-id --statuses }'
```

`--statuses-browser` запускает отдельный actual owner UI fixture с seeded observation,
сохраняемый сценарий `statuses-browser.mjs`. Fake Jira status generation меняется
через route только этой fixture, не production plugin. Visible ordinary maximized
Chrome/viewport:null: reorder/native color input event→save/controlled lost ACK→
reload receipt→actual sorted/color cards→новые статусы→CAS/rebase→GET error draft→
wide/narrow. Color input value+input event не выдаётся за automation OS picker dialog.
Артефакты и фактический PASS/FAIL фиксируются в ITR-020.

Final package: `artifacts/tasks-plugin/prepared-020-7d3e61bf-03/tasks`0.1.7.
`artifacts/tasks-plugin/status-runtime-020-7d3e61bf-03/{statuses-result,result}.json`
и `artifacts/tasks-plugin/status-browser-020-7d3e61bf-03/statuses-browser-result.json` PASS. Снимки
в `artifacts/tasks-plugin/status-browser-020-7d3e61bf-03/`: status-settings-new-first-wide,
status-settings-narrow-top/actions,status-tasks-final-wide.png — owned fixture, не real Jira.

Scoped update d5ca0c7e-b8ff-4ba4-bb59-f27a63110661 Completed;
`artifacts/tasks-plugin/update-020-7d3e61bf/after.json` —
17file match/core99872/neighbors unchanged,167observations и5statuses, old Jira/AInbox
state сохранён. Actual installed browser `artifacts/tasks-plugin/status-installed-020-7d3e61bf-01/result.json`
PASS: sorted first page, reorder/color local preview→Discard, no POST/user preference
changes, wide/narrow overflowfalse/input16px. Реальные PNG в той же папке:
installed-status-settings-final.png, installed-status-settings-narrow-top.png,
installed-status-settings-narrow-actions.png, installed-status-tasks-wide.png.
Снимки просмотрены и показаны native read; user choices не навязывались.

Installed read-only повтор (новый output, existing Playwright, видимый normal Chrome):

```powershell
$env:PLAYWRIGHT_MODULE = 'C:\Users\denis.aktuganov\AppData\Local\Temp\opencode\workshop-images-browser-itr048-dc8cee\node_modules\playwright\index.mjs'
$env:TASKS_CHROME_MODE = 'normal'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-session-id>' -Command 'node tests/TasksPluginSmoke/statuses-installed.mjs artifacts/tasks-plugin/status-installed-repeat-my-id 37db93da-0111-4b8f-ba22-db7b003d91bb'
```

Canonical ChatGPT generator/config check PASS; actual final PNG→one exact «Улучши UI»
job openai/gpt-image-2 создал `artifacts/tasks-plugin/status-concept-020-7d3e61bf.png`.
Это предложенный концепт, не runtime screenshot/установленный redesign. Editable HEX
и dirty indicator предложены отдельно, не применены. OS picker dialog/Drag-and-drop/
screen reader не проверялись (DnD не реализован).

На начало работы installed0.1.6 имеет pre-existing JiraTasksAccess/AInbox1183074pending;
last-good167tasks. Это не сбой новой сортировки: owner GET доступен, причина отдельно
BSR-612f578b3c30ee00cd42d0efcf22975e. Новая доработка не отвечает на это обращение,
не меняет credential/pin и не выдаёт stale tasks за подтверждённо свежие.

## Наблюдение0.1.6 (ITR-018/019)

`MonitoringFixture.cs` и флаг `--monitor` проверяют actual private hosted worker:
start/replay/partial page до delayed second page, worker/API JiraBusy, pause с
отбрасыванием late result,51issues, реальное60s background обновление после
reassignment/unassignment без refresh POST/браузера, недоступная задача сохраняет
last-good, account pin, AInbox outage→same-address publish/local retry/replay,
remote defer, disabled/project receipt isolation,6reloads и restart registry/pause.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-session-id>' -Command 'dotnet run --project tests/TasksPluginSmoke -- <готовый-пакет-tasks> tests/TasksPluginSmoke/Fixture/bin/Release/net10.0 artifacts/tasks-plugin/monitor-replay-my-check --monitor'
```

Новый отдельный `--monitor-browser` поднимает только owned fixture/actual plugin,
запускает `monitor-browser.mjs` в normal visible maximized Chrome/viewport:null:
actual start→51issues→pause→reload, затем явно browser-only projections error/
reassigned/blocked layouts, wide/narrow через изменение настоящего окна. Это не
контролируемое переназначение реальной Jira. Установленный экземпляр эта команда
не меняет. PLAYWRIGHT_MODULE/TASKS_CHROME_MODE задавать как в примерах ниже.

`verify-live-monitor.ps1 -ProjectId <id> -Output <new-path> -Start` предназначен только
после отдельно разрешённой установки и включения наблюдения: version0.1.6 preflight,
stable command RequestId/receipt, порционные nonsensitive summaries из owner GET,
первая complete cycle без изменения Jira settings. Ни token, ни полные Jira ответы
не извлекаются. При потерянном ACK `-Resume` с прежним output проверяет только
исходную квитанцию, не POST. Без Start не включается несуществующее наблюдение.

Backend-only evidence018-01/02: monitor-runtime018-* result.json monitoring=true,
real60s hosted cycle,6collections/restart/MaximumActive1/Writes0 PASS. Первый Chrome
019-01 теперь открыл app (CDP blocker не воспроизвёлся), actual start/pause/reload
и wide snapshots получены. Он остановился на неверном тестовом getByRole(heading):
shared tg-alert использует p.heading. Исправлен selector по actual accessible text,
shared component/production semantics не менялись ради теста. Это ещё не полный
browser PASS; итоговый результат фиксируется в ITR-019.

Итог: runtime018-03 PASS, final prepared018-04 имеет тот же DLL SHA и только UI
доводку открытия local create form ниже Jira cards. Browser019-02 navigation timeout,
019-03 CDP timeout; narrow/errors/installed screenshot не проверены. Отдельно
разрешены установка и включение0.1.6 с этим ограничением, без дальнейшего Chrome.
Scoped update6bd25771-4da2-4b15-b5e0-2499c32be0b4 Completed; installed17file match,
host PID99872 и соседи прежние. Real owner worker Starte675969b-7b6b-4f50-9412-254a0105724d
Completed:166tasks/denis.aktuganov, full cycle15:16:32Z, errors0/settings unchanged.
Live evidence: artifacts/tasks-plugin/live-monitor-018-7d3e61bf-01/result.json.

Показанные и просмотренные wide screenshots owned fixture:
`artifacts/tasks-plugin/monitor-browser-019-7d3e61bf-01/monitor-initial-wide.png` и
`monitor-active-wide.png` в той же папке. Это тестовые51tasks, не real166tasks.
Final installed PNG/ChatGPT UI-concept отсутствуют из-за согласованного Chrome
blocker, не подменены этими fixture снимками. Сценарий будущего installed read-only
повтора — `tests/TasksPluginSmoke/installed-monitor.mjs`; после выбора пользователя
он не запускался. Нужен новый output, PLAYWRIGHT_MODULE/TASKS_CHROME_MODE=normal и
invoke-verify с командой `node tests/TasksPluginSmoke/installed-monitor.mjs <new-output> 37db93da-0111-4b8f-ba22-db7b003d91bb`.

Повтор real read-only проверки, не включая/возобновляя наблюдение:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-session-id>' -Command '& ./tests/TasksPluginSmoke/verify-live-monitor.ps1 -ProjectId 37db93da-0111-4b8f-ba22-db7b003d91bb -Output artifacts/tasks-plugin/live-monitor-recheck-my-id'
```

Все команды — из корня через `scripts/invoke-verify.ps1`, с собственным стабильным
SessionId. Используйте новые output-каталоги. Fixture команды не меняют пользовательское
приложение; live helper со Start разрешён только для отдельно согласованного включения.

```powershell
$env:PLAYWRIGHT_MODULE = 'C:\Users\denis.aktuganov\AppData\Local\Temp\opencode\workshop-images-browser-itr048-dc8cee\node_modules\playwright\index.mjs'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-session-id>' -Command '& ./scripts/publish-plugins.ps1 -PluginId tasks -Output artifacts/tasks-plugin/prepared-my-check -Configuration Release; if ($LASTEXITCODE -eq 0) { dotnet build tests/TasksPluginSmoke/Fixture/CatalogFixture.csproj -c Release }; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/TasksPluginSmoke -- artifacts/tasks-plugin/prepared-my-check/tasks tests/TasksPluginSmoke/Fixture/bin/Release/net10.0 artifacts/tasks-plugin/runtime-my-check --browser }'
```

Без `--browser` — только HTTP/runtime. Требуются Windows (реальный DPAPI), .NET 10,
подготовленные host UI assets `src/TodoGraph.Api/wwwroot`, Google Chrome и Playwright.

Harness явно подключает только подготовленный `tasks` и owned worktree fixture в
собственном временном host/каталоге. Два fixture проекта, собственная loopback Jira,
фиктивный credential (никогда не настоящий Jira). Никаких внешних Jira-вызовов,
пользовательской БД, native сессий, установок, global env mutations или Git writes.

Проверки: create/replay/conflict, optional worktree/link/unlink, project/Origin/disabled,
независимость от отключённого источника, corrupt snapshot fail-closed, environment
fallback, DPAPI/key ring и отсутствие plaintext at rest/API/receipt, Bearer /myself,
401, redirect refusal, invalid JSON, restart и шесть collected generations после
активации framework caches. Runtime version changes относятся только к копии fixture.

`browser.mjs`: видимый Chrome `--start-maximized`, `viewport:null`; настоящий host menu
и plugin bundle, create/link, независимая задержка Jira, duplicate submit, ошибка
refresh с прежними данными/временем, late project response, потеря уже committed
Jira response и receipt recovery после reload, отсутствие token browser storage,
адресная недоступность worktree и ошибка авторизации Jira с повторной проверкой,
клавиатурный focus, wide/narrow через изменение настоящего окна и 125% root typography.
Скриншоты и `browser-result.json` находятся в выбранном runtime output.

## Evidence ITR-004

- `artifacts/tasks-plugin/runtime-004-7d3e61bf-03/result.json`: HTTP/runtime PASS,
  включая Windows DPAPI, host restart и 6 collected generations.
- `artifacts/tasks-plugin/browser-004-7d3e61bf-02/`: первый visible-Chrome PASS,
  затем screenshot self-review и минимальное исправление duplicate title/full path.
- `artifacts/tasks-plugin/browser-004-7d3e61bf-04/`: финальный actual HTTP/runtime
  и visible-Chrome PASS после screenshot self-review и исправления native selection;
  `final.png`, `wide-jira.png`, narrow detail/Jira, loading/error/recovery screenshots.
- Проверенный пакет: `artifacts/tasks-plugin/prepared-004-7d3e61bf-05/tasks`.
  Хеши, границы проверки и приёмка —
  `.agent-work/tasks/tasks-plugin/ITR-004-tasks-page-and-jira-settings.md`.

Это контролируемая интеграционная проверка, не проверка пользовательской Jira и не
подтверждение установленного пакета. Импорт/мониторинг/исследование не реализованы.

## Candidate 0.1.1: exact Jira source preview

Тот же harness теперь включает `SourceFixture.cs` и `source-browser.mjs` после
основной browser regression. Все внешние источники — owned loopback fixture;
реальный GreenHopper shape/права этим тестом **не подтверждаются**.

Проверяются exact filter JQL без currentUser substitution, same-origin/path/query
validation до сетевого обращения, schema/version/board/filter-ID guards,403,
redirect/HTML/oversized response, active sprint pagination/empty/error. Удерживаемый
config request вместе с другим project/source/Jira-check доказывает общий предел1
и явный429без очереди. Отмена HTTP-клиентом доходит до upstream fixture и освобождает
слот; последующий read и6collected generations проверяют lifecycle.

Visible Chrome: канонизация URL не оставляет spinner, filter появляется до задержанных
sprints, local error/retry сохраняет last-good/time, чужой origin не заменяет old link,
project switch отменяет/игнорирует late source response, memory draft восстанавливается,
wide/narrow/125%/keyboard и PNG. Source сценарий не выполняет non-GET.

`browser.mjs` вызывает source suite в отдельном context того же visible Chrome,
без повторного browser launch. Самостоятельная точка `source-browser.mjs` сохранена.
Обычный диагностический запуск без automation flags:
`$env:TASKS_CHROME_MODE = 'normal'` перед общей командой. Используется существующий
owned-profile/CDP helper, ни другой браузер, ни headless/force-click fallback.
`automation`/отсутствие переменной сохраняет прежний Playwright launch.
Known helper attach-failure cleanup: BSR-000511; не оставлять свой orphan browser
и не закрывать пользовательские окна по broad process-name.

ITR-008 candidate evidence:
`artifacts/tasks-plugin/runtime-008-7d3e61bf-02/result.json` — полный HTTP/runtime
PASS на `prepared-008-7d3e61bf-02/tasks`0.1.1. Browser/source suite пока blocked:
`browser-008-7d3e61bf-04` screenshot20sec после fonts loaded, до source UI. Нет
source-wide/narrow screenshot evidence; предыдущие ITR-004 UI проверки не заменяют его.

## Read-only проверка установленного приложения

После отдельно подтверждённой установки:

```powershell
$env:PLAYWRIGHT_MODULE = 'C:\Users\denis.aktuganov\AppData\Local\Temp\opencode\workshop-images-browser-itr048-dc8cee\node_modules\playwright\index.mjs'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-session-id>' -Command 'node tests/TasksPluginSmoke/installed-browser.mjs artifacts/tasks-plugin/installed-ui-my-check'
```

Используйте новый output. Сценарий открывает текущий TodoGraph на `127.0.0.1:5207`,
проверяет настоящее меню/список/два Jira поля в видимом развёрнутом Chrome и сохраняет
PNG/result. Блокирует все non-GET и внешние browser-запросы; не вводит токен, не
создаёт задач и не запускает Jira check. Project/worktree reads используют штатные
API; источник worktree может зарегистрировать свой обычный read context.

`installed-readonly.ps1` под invoke-verify сохраняет Before/After inventory и сверяет
после установки все файлы tasks с утверждённым original package, global binding,
неизменность identities/versions/ownership соседей, task/Jira GET первых двух проектов.
Не выводит значение Jira token/адреса в JSON evidence и не выполняет POST.

Если во время очереди другой штатный updater отдельно изменил соседний пакет,
исходный inventory guard должен это обнаружить. После проверки Status допускается
передать точный `-ConcurrentUpdateJournal <host update-state.json>`: проверяется
Completed/catalog/UUID и точное совпадение old/new versions с наблюдаемой дельтой.
Original Before не меняется, в результате отдельно записывается concurrentUpdates;
это не общий ignore-флаг и не разрешение на обновление. Все неучтённые изменения
и изменение ownership по-прежнему отклоняются.

Installed evidence ITR-005:
`artifacts/tasks-plugin/install-005-7d3e61bf-after-r3/result.json` и
`artifacts/tasks-plugin/install-005-7d3e61bf-ui/` — PASS file/API/Chrome checks;
`installed-tasks.png`, `installed-jira.png` просмотрены как visual self-review.
Настоящее Jira /myself и installed mutation сценарии намеренно не запускались.

## Scoped update evidence ITR-010

По прямому поручению пользователя установлен tasks0.1.1 без новой Chrome-диагностики.
`verify-scoped-preview.ps1` через invoke-verify проверил installed17file SHA, прежний
core PID, catalog/health/tasks/settings и сделал два read-only owner preview GET.
`artifacts/tasks-plugin/update-010-7d3e61bf/after.json`: deployment PASS, neighborChanges
пуст; реальный filter3451 HTTP422 `JiraSourceCompatibility` (ожидаемая fixture-модель
quickFilters не совпала), sprints HTTP200 (active4807 «TL_PI8 2026: Sprint 2»).
Последнее — независимый backend read спринтов доски58, не успешный UI-путь после
filter и не список задач фильтра. UI непроверен; импорт/research не выполнялись.
Скрипт сохраняет одноразовый after.json и отказывается перезаписывать его; повтор
требует нового evidence directory с соответствующим before.json, не нового Update.

## Диагностическая версия 0.1.2 (ITR-011)

`SourceFixture.cs` проверяет code-owned projection неизвестной editmodel-модели:
alternative quickFilterConfig, array/scalar/null и широкий allowlisted shape.
Fake token помещён также в имя неизвестного поля и известные name/jql/id/errorMessages:
ни одно значение/произвольное имя не должно попасть в API. Boolean→Boolean без
значения, unknown children не обходятся; большой output явно ограничен маркером
`[projection-limit]`, error<4096. Ответ остаётся422, success-parser не расширен.
Проверяется отказ disabled/unknown project до upstream diagnostics.

Для installed read-only проверки версия задаётся параметром
`verify-scoped-preview.ps1 -ExpectedVersion 0.1.2` (default0.1.1 сохранён для старого
сценария). Использовать новый evidence output, сохранённый before и original package;
никакого нового Update ради повтора чтения. Диагностический JSON не содержит raw Jira
config/token. Agent/support должен использовать owner error с маркером
`jira-editmodel-shape-v1`; прямой credential extraction не нужен и не разрешён.

Проверенный диагностический package:
`artifacts/tasks-plugin/prepared-011-7d3e61bf-01/tasks`0.1.2;
`artifacts/tasks-plugin/runtime-011-7d3e61bf-01/result.json` — PASS
ShapeDiagnosticsVerified, private HTTP, shared limit1, Writes0, restart/6collections.
Пример повтора только runtime на сохранённом неизменяемом пакете (новый output):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-session-id>' -Command 'dotnet run --project tests/TasksPluginSmoke -- artifacts/tasks-plugin/prepared-011-7d3e61bf-01/tasks tests/TasksPluginSmoke/Fixture/bin/Release/net10.0 artifacts/tasks-plugin/diagnostics-runtime-my-check'
```

Это не installed check и не установка. Реальное диагностическое чтение использует
`verify-scoped-preview.ps1` с параметрами evidence/original candidate/project/source
и `-ExpectedVersion 0.1.2`. URL с `&` в передаваемом PowerShell Command необходимо
заключать в single quotes внутри строки (во внешних single quotes — удвоить их).

Installed evidence ITR-011:
`artifacts/tasks-plugin/update-011-7d3e61bf/after.json` — version0.1.2/17file SHA/core
PID unchanged/neighborChanges empty. Filter422 дал фактический container
`quickFilterConfig.quickFilters` из18элементов (не ранее ожидаемый
`quickFilters.quickFilters`), но не подтвердил ID3451/JQL или scalar field names.
Sprints200 — active4807. UI не проверялся; JS равен0.1.1. Updater client sharing
violation сверён только Status исходного UUID: Succeeded/Completed/Running0.1.2,
точный duplicate BSR-000468; ни повторного Update, ни Recovery не выполнялось.

## Parser/пошаговая настройка ITR-012/013

С0.1.3 fixture success shape следует подтверждённому контейнеру
quickFilterConfig.quickFilters, требует numeric root.id и model.rapidViewId, выбирает
query ровно одного ID (не первый элемент). Negative cases: обе board-привязки,
missing/duplicate/string ID, query missing/null/type/empty/oversized, old jql/path
не становятся fallback. Это ещё не proof real wire query8.20.

С0.1.4 UI начинает с подключения. `setup-state.mjs` — самостоятельная state проверка
actual source methods в лёгком Widget double: save→check→source, env reuse без save,
failed/unknown result, duplicate continue, late project/navigation/edit и source draft.
Она не заменяет браузерную проверку Lit DOM/размеров/отступов.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-session-id>' -Command 'node tests/TasksPluginSmoke/setup-state.mjs'
```

Actual browser/source suites обновлены под явный переход к локальным задачам и
подтверждение подключения перед шагом источника. Source suite разрешает только GET
и внутренний POST jira/check (upstream GET, не запись Jira); другие browser mutations
запрещены. После retry filter автоматически читаются sprints, их last-good baseline
фиксируется после завершённого восстановления, не до него.

ITR-013 final candidate evidence:
`artifacts/tasks-plugin/prepared-013-7d3e61bf-02/tasks`0.1.4 и
`artifacts/tasks-plugin/browser-013-7d3e61bf-02/result.json` — PASS runtime/оба Chrome
suite, source-browser-result.json включает wide1920/narrow504/125% без overflow.
Setup/source PNG просмотрены, first-run empty и configured формы проверены.
Первый browser013-01 остановился на тестовом неверном доступе к вложенному shadow
node;013-02 использует actual nested root без force/таймаутных обходов.

Историческая команда ITR-013 на сохранённом0.1.4 (актуальные setup-тесты теперь
требуют0.1.5; для успешного повтора используйте команду ITR-015 ниже):

```powershell
$env:PLAYWRIGHT_MODULE = 'C:\Users\denis.aktuganov\AppData\Local\Temp\opencode\workshop-images-browser-itr048-dc8cee\node_modules\playwright\index.mjs'
$env:TASKS_CHROME_MODE = 'normal'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-session-id>' -Command 'dotnet run --project tests/TasksPluginSmoke -- artifacts/tasks-plugin/prepared-013-7d3e61bf-02/tasks tests/TasksPluginSmoke/Fixture/bin/Release/net10.0 artifacts/tasks-plugin/guided-replay-my-check --browser'
```

Подготовленный, но ещё НЕ выполненный installed сценарий:
`installed-setup.mjs <new-output> <exact-projectId> <exact-sourceUrl>` через invoke-verify.
Допускает только GET и POST jira/check выбранного проекта (upstream GET). Не сохраняет
credentials/settings и не создаёт tasks. Проверяет0.1.4, пошаговый переход, реальные
filter/sprints, back/next/local tasks, wide/narrow/125% и сохраняет actual PNG/result.
08.12.2026 deployment/installed stage заблокирован отсутствующим host/API5207;
пока не выдавать candidate fixture за установленный результат.

## ITR-014: реальное обновление и ограничение installed Chrome

После явного согласия пользователя установлен0.1.4 через scoped update.
`artifacts/tasks-plugin/update-014-7d3e61bf/after.json`: installed17file SHA/core PID/
neighbor inventory PASS; filter200 (board58/filter3451 «Денис Актуганов», query из
реального owner API), sprints200/active4807. Настройки не сохранялись, Jira writes0.

Запуск `installed-setup.mjs` НЕ прошёл: ordinary Chrome startup не дал CDP за20сек,
до открытия приложения. `artifacts/tasks-plugin/installed-ui-014-7d3e61bf/launch-result.json`
фиксирует blocker, не UI assertion. Поздний собственный browser закрыт через его
подтверждённый exact profile/port62025, никакого retry/force/headless/смены браузера.
Связан BSR-000511. Fixture013-02 PNG остаются тестовым, не installed screenshot proof.

Сохраняемая команда повторения installed UI (после отдельного решения о запуске,
новый output; не повторять вслепую при том же Chrome blocker):

```powershell
$env:PLAYWRIGHT_MODULE = 'C:\Users\denis.aktuganov\AppData\Local\Temp\opencode\workshop-images-browser-itr048-dc8cee\node_modules\playwright\index.mjs'
$env:TASKS_CHROME_MODE = 'normal'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-session-id>' -Command 'node tests/TasksPluginSmoke/installed-setup.mjs artifacts/tasks-plugin/installed-guided-replay-my-check 37db93da-0111-4b8f-ba22-db7b003d91bb ''https://jira.travelline.ru/secure/RapidBoard.jspa?rapidView=58&quickFilter=3451'''
```

## ITR-015: мастер один раз, затем Tasks/Settings

`SetupFixture.cs` проверяет private POST jira/setup через actual host: env не
означает completion; invalid/denied/CAS race не сохраняют его; успешный exact source
persist/replay/receipt без повторного network, project isolation, обычное редактирование
не сбрасывает completion, 6reloads и restart сохраняют URL/flag.
`setup-state.mjs`: initial state не угадывает completion при ошибке; configured GET
открывает Tasks, Settings отдельный view; потерянный ACK восстанавливается чтением
receipt без POST. Source save доступен только после current filter/sprint preview.

Source Chrome suite после прежних read/error/navigation проверок явно завершает
первую настройку owned проекта: сервер commit, controlled response abort, reload →
Tasks, тот же один POST, затем Settings с обеими формами/сохранённым source URL и без
stepper. Снимки configured-default-tasks/settings-wide/settings-narrow сохраняются
в новом runtime output. Это не разрешение сохранять настройки пользователя при
read-only installed проверке; для неё completion POST не выполняется автоматически.

ITR-015 evidence: `runtime-015-7d3e61bf-02/result.json` PASS на
`prepared-015-7d3e61bf-02/tasks`0.1.5, setupPersistence/legacySetupSnapshot=true,
restart/6collections/shared MaximumActive1/Writes0. Browser015-01 заблокирован CDP
attach до открытия страницы; новых UI PNG/visual proof нет. Повтор Chrome не
выполнялся. UI state и backend runtime не выдаются за DOM/E2E проверку.
Канонический first-run/Settings текст реально получен в owner_rules regression:
`artifacts/plugin-workshop/discovery-e8649d49826e464b99f6bfd087fa7b66` PASS.

Backend-only повтор сохранённого0.1.5 (новый output):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-session-id>' -Command 'node tests/TasksPluginSmoke/setup-state.mjs; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/TasksPluginSmoke -- artifacts/tasks-plugin/prepared-015-7d3e61bf-02/tasks tests/TasksPluginSmoke/Fixture/bin/Release/net10.0 artifacts/tasks-plugin/first-run-replay-my-check }'
```

`--browser` использует normal Chrome только при выставленных PLAYWRIGHT_MODULE и
TASKS_CHROME_MODE=normal как в предыдущих командах; при известном CDP blocker не
перезапускать без отдельного решения пользователя. `installed-setup.mjs` обновлён
под0.1.5: различает first-run и completed default Tasks/отдельный Settings, но сам
не сохраняет completion/source. Для post-update API check есть
`verify-scoped-preview.ps1 -ExpectedVersion 0.1.5 -RequireSetupState`: в after.json
попадают реальные setupCompleted/savedSourceUrl; это чтение, не auto-completion.

Installed0.1.5 evidence: `artifacts/tasks-plugin/update-015-7d3e61bf/after.json` —
17file match/core PID99872 unchanged/neighbors unchanged, health/tasks/jira GET PASS,
новые setup/source поля присутствуют. Real project пока incomplete (false/null),
настройки/token не менялись; пользователь завершает мастер явно. Exactfilter3451 и
sprints HTTP200. UI-unverified публикация отдельно разрешена пользователем; после
разрешения Chrome не перезапускался и новое UI screenshot proof не заявляется.
