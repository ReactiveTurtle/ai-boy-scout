# Штатная мастерская — чат с действиями

## Общее правило ограниченного параллелизма (worktree-size ITR-005)

`WorkshopPluginDiscovery.ConcurrencyGuide` передаётся новому исполнителю в
`approvedContext.pluginConcurrency`, а полный paginated `owner_rules` передаёт
правило до правок также при продолжении/восстановлении, без upgrade старой authority.
Канонический раздел — `docs/plugin-development-and-self-improvement.md`,
«Ограничение параллелизма». Правило относится к любому плагину, не только git-worktrees:
owner/resource-wide finite limit, общий API+workers budget, bounded очередь/backpressure,
поэлементные результаты, queued≠active, cancellation/lifecycle и конкурентные проверки.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'dotnet run --project tests/PluginWorkshopSmoke -- --discovery-tools; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/PluginWorkshopSmoke }'
```

Первый сценарий проверяет фактически выданные owner_rules до source write после
recovery; второй — реальный executor context до работы и его неизменность после
restart. Само наличие строки/документа не доказывает delivery или публикацию.
Фактические результаты и статус host update — `.agent-work/tasks/worktree-size/ITR-005-workshop-bounded-concurrency.md`.

## Проверка assignment-guard внутри мастерской (ITR-043)

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'dotnet run --project tests/PluginWorkshopSmoke -- --assignment-guard-verification'
```

Настоящие compilers и прежний offline непривилегированный Docker: source package с
единственным export `assignment-guard`, без dependencies. Декларативный профиль
`assignmentGuard` в `workshop.checks.json` вызывает настоящий host proxy, проверяет
Allowed/Rejected обеих фаз, ownership/disabled/ошибку адресации, неизменность контекста
вызывающего и шесть выгруженных поколений при удерживаемых proxy/tasks/errors.
Неверные ID/контракт/registration lifetime, всегда-разрешающий/отказывающий guard,
неверная фаза, неизвестный профиль/commands/budget/неполное покрытие не дают PASS.
Другие exports, зависимости и отсутствие профиля остаются compile-only Blocked без
ложного запроса AInbox. `result.json` и реальные отчёты — в напечатанном каталоге
`artifacts/plugin-workshop/assignment-guard-<id>/`. Это не настоящий rebase, сессия,
установка safe-rebase или business/UI E2E; состояние проверки/публикации — ITR-043.

Новые intents получают `approvedContext.assignmentGuardVerification` до первого
prompt; continuation/recovery сохраняют исходный текст. Старые intents/receipts не
переписываются; актуальный descriptor и owner_rules сообщают профиль до вызова.

После штатного полного host update, только чтение рабочего приложения и явно
подписанная browser-only GET-проекция настоящего отчёта из теста выше:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'node tests/PluginWorkshopSmoke/assignment-guard-installed.mjs artifacts/plugin-workshop/assignment-guard-<id>/result.json C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs'
```

Сверяет installed/Release module/UI identity и руководство, проверяет карточку/лог
в видимом Chrome wide/narrow, форму16px и отсутствие overflow/clipping. Запрещены
все API writes; реальные исходные сообщения перечитываются без изменений, после
снятия проекции снимается `actual-current-wide.png`. Остальные PNG подписаны как
fixture report, не production authoring. Новых UI компонентов/редизайна нет.

## Длинный разговор без нового чата (ITR-042)

Из корня репозитория, существующий Playwright module без установки зависимостей:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'dotnet run --project tests/PluginWorkshopSmoke -- --conversation-history --conversation-history-browser --playwright-module C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs'
```

Без Chrome — тот же `--conversation-history` без двух последующих флагов.
Owned реальные HTTP/SQLite/driver/receipt links: 24 сообщения, исходная история
>64КиБ, ограниченный фактический approvedContext, точное чтение старых русских
сообщений/emoji/отчётов через MCP pagination, restart/Continue/replay в том же
поручении. Foreign caller/address injection/future turn/invalid page/revocation
и legacy policy не расширяют доступ. Oversized durable write не заменяет старый
читаемый record. `--discovery-tools` проверяет actual native-policy reader для
нового history pin и прежних v1/v2 без автоматического обновления разрешений.

Chrome дополнительно нажимает «Отправить» в отдельном настоящем owned чате с23
предыдущими ходами и получает Completed в том же чате; original messages/draft,
wide/narrow/short/125% проверяются и сохраняются. Единственный разрешённый browser
POST — точный `/messages` своей fixture. Model/AInbox controlled; production
сообщения, пользовательские скрипты/Verify/rebase и установка не выполняются.
Evidence: `conversation-history-result.json`, browser result/output и PNG в
напечатанном каталоге `artifacts/plugin-workshop/<id>/`. Storage2МиБ остаётся
отдельным ресурсным guard, не обещанием бесконечного архива.

## Backend lifecycle cutover (plugin-scoped-deployment ITR-030/031)

Backend requires explicit isolated-v1; the root-DI startup loader and old startup-only
harness are removed. UI-only/default packages remain supported. Verify through
`--isolated-verification`, `--partial-verification`, `--verification`, `--security`
and `--autonomy-only` under invoke-verify. The actual offline Docker fixture runs
PluginCatalog/private DI/HTTP/workers and six collections. Only fixed framework
System.Text.Json generator from .NET10 reference pack is allowed; no project evaluation,
author analyzers/generators/hooks/restore. Dependencies/exports without their dedicated
capability fixtures remain compile-only Blocked, not native process/business E2E PASS.
Initial/continuation/recovery contexts must deliver these limits before work; pinned
historical intents are not rewritten. Runtime publication status is in ITR-030/031.

## Conversation-first UI (ITR-035) и metadata IsPackable (ITR-036)

Одна понятная текущая операция в шапке, реальные permission/setup requests в
переписке, неблокирующие «Лог проверки» / «Полный отчёт» / «История запроса» /
«Изменения». Никакого постоянного Inbox link или details/summary; Queued поручения
называется «Ожидает запуска», только compiler FIFO — «Проверка ждёт очереди».
Исходы/rights/платные prompts/host lifecycle не меняются.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'node tests/PluginWorkshopSmoke/conversation-state.mjs; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; npm.cmd run build:todo-graph; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet run --project tests/PluginWorkshopSmoke -- --browser --playwright-module C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs'
```

State suite проверяет launch/compiler queue, реальные decisions, отсутствие
presentation writes, draft и адресный inspector, late diff/navigation и late
permission response после Stop (не возвращает кнопку/время обновления).
Browser использует настоящий owned HTTP/SQLite host и controlled AInbox/agent,
проверяет согласие/отказ/Stop, loading/error/recovery, one-turn host wait,
inspector/keyboard focus, wide/narrow/short/125%. Скриншоты требуется просмотреть.

`--partial-verification` дополнен реальным IsPackable=false в csproj и отказом
MSBuild expression в property. Packaging/restore/targets/hooks не выполняются,
зависимый runtime по-прежнему не проверяется. Это не обещание поддержки arbitrary
project inputs или readiness ServiceManagement Verify/rebase.

После разрешённой static host UI публикации, без API restart и plugin asset edits:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'node tests/PluginWorkshopSmoke/conversation-installed.mjs C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs'
```

Installed сценарий read-only, запрещает все API writes; actual current/log UI и
layout, а также явно подписанные GET-only queue projections. Fixtures не создают
поручений/ответов в AInbox; перед финальным actual screenshot routes снимаются.
Результаты/публикация именно этой итерации — в ITR-035/036, прежние PASS не заменяют их.

Финальные evidence 2026-11-26: owned Chrome/HTTP
`artifacts/plugin-workshop/d3aa97ca708c426db064a3b3f7df3d5f/`, installed read-only UI
`artifacts/plugin-workshop/conversation-installed-3e04ec4b-e9ed-4793-97a0-c3f3e12799d2/`,
installed partial/timeout rendering
`artifacts/plugin-workshop/partial-installed-88d86f22-47c6-4028-9017-1ce9586998d9/`.
Actual screenshots — `actual-current-wide.png` и `actual-log-wide.png` внутри
conversation-installed каталога; queue/partial fixtures не являются production execution.

ITR-039 partial fixture также содержит `Reference Include="ModuleContracts"` с
точным `$(TodoGraphSdkDirectory)/ModuleContracts.dll`, `Private=false` и локальный
`None Update`/`CopyToPublishDirectory`. Проверяется реальная компиляция без MSBuild
evaluation и отказ foreign assembly/HintPath/conditions/expansion/traversal.
Актуальный `owner_rules` stream обязан передавать автору fixed-SDK boundary.
Это не arbitrary dependency resolver и не снятие Partial/Blocked runtime ограничения.

## Защита полной выкладки (ITR-041)

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'node tests/PluginWorkshopSmoke/conversation-state.mjs; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; npm.cmd run build:todo-graph; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet run --project tests/PluginWorkshopSmoke -- --deployment --deployment-browser --playwright-module C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs'
```

`--deployment` использует настоящий driver/HTTP/SQLite и C#/PowerShell FIFO на
собственных `deployment-workspace` locks. Full update — только marker-команда,
не настоящая остановка приложения. Проверяет human-wait/адресный ответ, доступный
build lock при ожидающей полной выкладке, Shared static path, приоритет writer,
отложенный Dispose/drain, единственный queued prompt после публикации, Stop до
native create, drained error/unknown fence без replay и запрет install/remove под
Shared. Копии install/remove не имеют administrator helper и не могут остановить
рабочее приложение даже при регрессии guard. Никаких пользовательских Git-операций,
установки пакетов или production-поручений.

`--deployment-browser` дополнительно запускает сохранённый `deployment-browser.mjs`
в видимом Chrome (maximized/viewport:null), пока real fixture Exclusive держит
очередь. Проверяются видимая причина/Stop, отсутствие phantom decision/дублирующей
ошибки, draft и wide/narrow/short/125%. В браузере запрещены все API writes.
Тот же operational сценарий останавливает первый owned host во время admission
до native create и поднимает второй на той же SQLite DB: исходные turn/assignment
сохраняются, prompt отправляется ровно один раз после допуска; unknown не replay.

После штатной полной host-выкладки — read-only проверка установленной версии:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'node tests/PluginWorkshopSmoke/conversation-installed.mjs C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs'
```

Сверяет SHA-256 AppHost/module/Plugins.Host и UI с Release publish, проходит реальный
чат/лог/focus/layout и отдельную browser-only проекцию admission reason/Stop без
дублирующей ошибки. Все API writes запрещены. Это не production authoring/update
под активной мастерской; защита активного lifecycle проверяется owned `--deployment`.

Мастерская принадлежит TodoGraph: `src/TodoGraph.Api/Workshop` + Angular `/workshop`. Не нужна собственная plugin DLL. Все чаты общие: нет проектной принадлежности, подписей и фильтров. Новый чат открывается без project picker; агент сам находит нужные пакеты разных владельцев через ограниченные host-инструменты. Нет анкеты ID/папка/New/Change, свободного shell или записи вне исходников плагинов.

Из `D:\Projects\boy-scout`, одна защищённая цепочка:

Общий список из всех прежних источников, без принадлежности чатов и без вызова живой модели:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'npm.cmd run build:todo-graph; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/PluginWorkshopSmoke -- --browser }'
```

Текущий live-сценарий разработки и ограниченной проверки:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'npm.cmd run build:todo-graph; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet run --project tests/PluginWorkshopSmoke -- --browser; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet run --project tests/PluginWorkshopSmoke -- --continuous-native'
```

- `Program.cs`: настоящий host/SQLite/Git/assignment worker, без загруженных пакетов; создание чата без package metadata, known rejection/corrected request, replay/Stop/restart, совместимость legacy origin с bounded-контрактом и отдельный настоящий старый queued intent без authoring.version (читается, но не создаёт широкую сессию и не исполняется). Обсуждение без правок. HTTP от чужого Origin/проекта отвергается, старый plugin endpoint отсутствует.
- Общий каталог: два проекта, отдельная основная Git-копия TodoGraph и недоступный источник. Просмотр не создаёт регистрацию TodoGraph; явный create/replay закрепляет один source project. Для списка/истории тест запрещает вызовы полного Git inventory; попытка действия в этом режиме по-прежнему отклоняется guard. `catalog-performance.json` сохраняет время чтения пяти чатов и число full-inventory вызовов. Controlled executor проверяет фактически полученные owner/source/docs инструкции, не только наличие строк в исходниках.
- `approvedContext.pluginAutonomy`: controlled executor проверяет правило до любого действия на каждом initial/continuation/recovery prompt, включая владение UI/API/данными/workers, публичные capabilities, shutdown/ресурсы, отсутствие обещания hot reload и неизменные SessionManagement/AInbox/ownership/permissions. Restart сохраняет точный pinned ContextJson без повторного prompt; result.json содержит фактически переданное руководство и число проверенных контекстов. Старые guard-контракты не меняются. Это проверка доставки инструкции, не доказательство архитектурного качества произвольного сгенерированного плагина.
- После штатного обновления: `powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'node tests/PluginWorkshopSmoke/autonomy-installed.mjs'`. Read-only smoke проверяет наличие руководства в опубликованном TodoGraph.Module.dll, JSON health и реальный каталог мастерской без создания чата/платного prompt/ответов на permissions; evidence — `artifacts/plugin-workshop/autonomy-installed-<id>/result.json`. Это не подмена controlled проверки фактически переданных инструкций одним поиском текста в DLL.
- `browser.mjs`: видимый Google Chrome `--start-maximized`, `viewport:null`. Штатная навигация/список/обычный composer, отсутствие технической формы, Markdown/Diff, lost reply и replay после reload, draft/model/variant, loading/error/recovery, wide/narrow. Сценарий сохраняет screenshots/JSON в `artifacts/plugin-workshop/<fixture-id>/`; screenshots требуется просмотреть, не только создать.
- Browser дополнительно задерживает ответ models: все общие чаты должны появиться до него, без выбора репозитория. Проверяются отсутствие проектного фильтра/checkbox/подписей/«Контекст определяет агент» и reload без выбора проекта; выбранные исходники отображаются только в Diff.
- `--security` / `WorkshopSecurity.cs`: реальные multi-owner файловые fixtures, версии/точный replay/restart, запреты core/traversal/junction/служебных/секретных путей/чужого caller/revoked authority, hardlink-safe replacement, Optional source без подключения, обязательное полное чтение paginated инструкций.
- `ControlledWorkshopAuthoring.cs`: controlled transport использует настоящие host file tools, но не доказывает live MCP/permissions. `browser.mjs` дополнительно проверяет no-picker, немедленный outgoing/очистку composer, следующий черновик во время delayed POST, отсутствие ложной неизвестности и поздний read после receipt.
- `WorkshopNative.cs`: lifecycle настоящей настроенной модели без подмены профиля, собственные БД/основные Git-копии, failure evidence и native cleanup. Старый `--native` README/scaffold-only сценарий — исторический baseline до fresh-snapshot completion gate, не текущий успешный end-to-end сценарий: создание пустого пакета больше не должно завершаться Completed. Для нынешней проверки используйте `--continuous-native`; прежние native результаты доказывают только прежний ограниченный README/read-back срез.
- Read-permission срез: `ControlledReadPermissions.cs`/`browser.mjs` проверяют карточки once/reject, область, reload/следующий draft, unavailable/unknown без автоматического ответа и Stop/stale. Это contract fixtures, не доказательство native enforcement. `WorkshopReadNative.cs` (`--read-native`) запускается только отдельным AInbox test router с временным ключом: реальный ask/once/read marker, reject/no marker и фактически переданные native instructions. Команда и согласия — `C:/Users/denis.aktuganov/Desktop/AInbox/docs/native-permissions-api.md`; статус результатов — ITR-016. Не запускать напрямую с рабочим consumer key.

## Непрерывная разработка и ограниченные проверки

Host-owned ожидание ITR-032, без живой модели/production сообщений:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'dotnet run --project tests/PluginWorkshopSmoke -- --host-wait'
```

SDK boundary ITR-033 и Chrome-сценарии host wait / stale setup ITR-034:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'node tests/PluginWorkshopSmoke/ui-sdk-boundary.mjs; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; npm.cmd run build:todo-graph; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet run --project tests/PluginWorkshopSmoke -- --browser --playwright-module C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs'
```

SDK test действительно компилирует штатный picker и immutable UI-копию safe-rebase,
но не исполняет backend/rebase. Negative checks запрещают unrelated host, traversal,
URL. Host stale setup test проверяет foreign ExternalId, close/replay без self-reply,
raw journal preservation. Chrome проверяет stale close + потерю ответа + reload,
сохранение draft, wide/narrow; отдельной живой модели в этом controlled тесте нет.

`close-stale-installed.mjs <existing-playwright-index.mjs>` — **не read-only**:
сохраняемый адресный operational сценарий для согласованного исправления110260.
Он допускает максимум один POST `close-stale` только assignment39/check3ec8c08a…
и проверяет отмену исходного AInbox110260, отсутствие новых/переписанных execution
и user turns, reload/wide/narrow. Другие write API запрещены. Это не запуск Verify,
не установка/permission reply. Не запускать для произвольной уборки обращений.

`--host-wait` проверяет быстрый durable Pending ACK при задержанном runner, точный
replay/отказ key mismatch, независимость от MCP caller cancellation, доступность
чтения/защиту source writes, host-await без model polling, terminal replay и
отсутствие повторного feedback loop. `WorkshopMcpHostWaitSmoke.cs` использует
настоящий owned WebSocket peer: initialize/tools/list/call/ping проходят, пока
runner ждёт. Dispose отменяет и DRAINS runner, uncertain receipt остаётся fenced.
Recovery не запускает старый Queued; известный Waiting выдаёт исходные UUID/key
и требует owner_rules перед exact replay. Это controlled runner, не real compiler.

Основной HTTP/SQLite host smoke дополнительно проверяет async fail→fix→pass с
одним user turn и3 model calls (никакого polling), concrete Blocked с1 model call
и Stop во время ожидания без нового prompt. Новый guide проверяется в реально
переданных initial/continuation/recovery contexts. `--browser` добавляет visible
Chrome host-wait running/completed wide/narrow, reload и сохранение draft; один
POST сообщения пользователя на весь цикл. `--continuous-native` остаётся отдельной
живой проверкой модели/MCP/настоящих компиляторов/Docker на owned HTTP-only plugin,
без production Verify/rebase или установки.

ITR-032–034 final source PASS: host+Chrome `239de41d75d64ac8b85b6dc5f689d88d`,
host-wait `host-wait-9f0e0d30ee444bf684b5871c82e8cac1`, SDK
`ui-sdk-1e99c19b-1096-4a5a-9fa0-337bc3dfeb79`, partial
`partial-2ed77a270ef5447d963e3e2fcd01b638`, verifier
`verification-2b2e7ab5232f412d9a4fcd2544c9139c`, security
`security-cb0c673037d34d629cd28f8dd091bbd5`. Key screenshots inspected.

Live PASS `native-f8c92de0cc32481f925d4a4dbb5e57ea`: configured model
openai/gpt-6.1-sol/high, one user turn/assignment/native chat, real compiler
failure→fix→Docker/2 HTTP assertions PASS→README→fresh PASS. Transcript confirms
3 Pending acknowledgements +3 Completed exact-ID replay reads, not6 executions.
Source manifest/assertions/protected user work preserved. Product plugin runtime,
Verify/rebase, installation and arbitrary UI are not exercised by this HTTP fixture.

После штатного полного обновления installed PASS32–34:
SDK `ui-sdk-a4822dcf-85c3-4d73-988e-6dd2737544ec`, реальный close110260
`stale-closed-installed-d3b802f2-9758-48a7-902f-300bc9a716d4`, read-only
module/UI identity + partial/timeout Chrome
`partial-installed-89ba9ae1-88e8-4e3b-b7a1-a34bc226bdcc`.
Key wide/narrow screenshots просмотрены. Реальное обращение110260 cancelled,
новых/переписанных execution/user turns нет. Сохраняемый адресный скрипт повторяется:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'node tests/PluginWorkshopSmoke/close-stale-installed.mjs C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs'
```

После уже подтверждённого закрытия он только читает этот результат, не создаёт новый
POST/поручение. `closed-actual-wide/narrow.png` — настоящий runtime без GET-подмены;
partial/timeout screenshots по-прежнему только fixture projection.

Адресная регрессия ITR-030 (реальные UI/Roslyn compilers, без Docker runtime):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'dotnet run --project tests/PluginWorkshopSmoke -- --partial-verification'
```

Пакет с `dependencies=[application-launch]` должен получить реальные успешные
UI/backend compile checks, но итог Blocked и явное runtime limitation, не PASS.
DLL зависимости/контейнер не запускаются, ложного setup request нет. Сломанный C#
даёт реальную compiler diagnostic до runtime blocker. Simulated AInbox HTTP timeout
при живом caller даёт Unknown, исходные ExternalId/текст и путь восстановления,
а не ложный Publishing/Waiting или новую попытку под другим ID. Evidence —
`artifacts/plugin-workshop/partial-<id>/result.json`. Pre-work/continuation/recovery
`approvedContext.pluginVerification` проверяется фактическим controlled executor
в основном host smoke; `plugin_verify` descriptor сообщает ту же границу до вызова.
Production Verify/rebase и установка этим сценарием не выполняются.

Source PASS ITR-029/030: `artifacts/plugin-workshop/partial-dd708b25773243f08aa8ef33ea4f4437/`;
полная прежняя verifier-регрессия `verification-873c19c56b264d12883b1a1fd931f5de`,
host continuity/recovery `669d90f70e454fc696928df8380b33ef`,
security `security-bc0f6512e72e4b618924d24f0c824e93`.

Установленный модуль и отображение реальных test reports без production writes:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'node tests/PluginWorkshopSmoke/partial-installed.mjs artifacts/plugin-workshop/partial-dd708b25773243f08aa8ef33ea4f4437/result.json C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs'
```

`partial-installed.mjs` проверяет Release/published module и UI identity, конкретные
instruction/feedback/timeout markers, HTTP готовность, visible Chrome wide/narrow.
Только GET-view своей временной вкладки заменяется явно подписанными fixture data
из настоящего compiler test evidence, без записи/ответов на разрешения/платных prompts.
После восстановления реального view сохраняется `installed-current-wide.png`;
`partial-fixture-wide/narrow.png` и `publication-timeout-fixture-wide.png` не надо
выдавать за production plugin run. Все screenshots требуют визуального просмотра.

Актуальный финальный PASS ITR-029/030/031:
`partial-4fb9a4391eb440f9beedb66cc65d36e5`, host `2b6b88a89a324c4fbc231f031f76e402`,
verifier `verification-a9094361dfce422db9d6befea9c5ec9d`, security
`security-e3a72eaebe9643bbae9e7fa79cbe985c`. После собственного штатного full update
installed Chrome PASS — `partial-installed-1eb624e6-b29c-43bf-9168-06761f29376f`.
Все ключевые wide/narrow/timeout/actual screenshots просмотрены, writes/pageerrors=[].
`installed-current-stale-check.png` — реальный старый Verify request110260 без
подмены view: Unknown вместо ожидания terminal executor, ID/история сохранены,
ложных composer/reply controls нет. Во внешнем повторе команды выше можно заменить
путь evidence на latest `partial-4fb9a4391eb440f9beedb66cc65d36e5/result.json`.
Native long-call timeout не считается исправленным этим PASS (ITR-032).

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'dotnet run --project tests/PluginWorkshopSmoke -- --verification'
```

Нужны Node/esbuild/Sass, .NET SDK с .NET10 reference packs и Docker с уже установленным `mcr.microsoft.com/dotnet/aspnet:10.0`. Новые зависимости и тестовые плагины не устанавливаются.

### Runtime discovery и динамический JSON-only public-read profile

Новые проверки (наличие сценариев не означает, что они уже выполнены):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'dotnet run --project tests/PluginWorkshopSmoke -- --discovery-tools'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'dotnet run --project tests/PluginWorkshopSmoke -- --public-read-verification'
```

`--discovery-tools`: production MCP dispatch/authority и native policy reader с
controlled SDK/HTTP transport; точный старый набор инструментов и policy, v2 pin,
чужая сессия/остановка/transport injection, явный runtime target, отмена чтения и
actual paginated SDK/rules при восстановлении. Это не подмена host-guard runtime tests.
Обычный controlled workflow дополнительно проверяет фактически переданный v2 guide
в каждом initial/continuation/recovery prompt; paid native prompts не нужны.
Адресное дополнение SDK knowledge проверяет actual paginated `navigation.mjs` и
`PluginImportSnapshots.cs` в v2 owner_rules: navigation boolean означает compatible
handler, не успех маршрутизации; imports доступны caller-bound только по явному
updater assignment, без author provisioning/DB path/install grants. Обычный workflow
проверяет эту подсказку на каждом initial/continuation/recovery prompt; исторические
intents/guard/native policy не переписываются. `ui-sdk-boundary.mjs` отдельно компилирует
настоящий `todograph:ui/navigation.mjs` без расширения разрешённых import-границ.

`--public-read-verification`: настоящий bounded compiler и прежний offline Docker,
trusted generic JSON provider с декларациями из snapshot, реальный consumer с
`IPluginPublicApi`, catalogue/guarded HTTP и шесть выгрузок consumer generations.
ID/operation/version/path меняются только в fixture/source данных во втором PASS:
generic runner не знает имени конкретного плагина. Проверяются guarded call counts,
заявленные arguments и свежие случайные markers в consumer result каждого поколения;
статический ответ не даёт PASS. Ошибочные arguments/version/count/static result,
executable injection/traversal отклоняются; unknown native/process/export profiles
остаются Blocked без setup-consent запроса, обязательная
непокрытая dependency остаётся compile-only Blocked. Canonical API data parser тот же,
что runtime/install (включая aliases); project.tab/worktree.panel проверяют title.
Никаких production provider/data/установленных пакетов, интернета, restore/hooks,
произвольных fixtures или host execution исходников. Evidence — contract fixture,
**не реальная реализация provider, не business/browser/native E2E**.

Объявление в `workshop.checks.json` (consumer не объявляет mandatory dependency
только ради необязательного источника):

```json
{
  "requests": [{ "path": "/api/plugins/my-consumer/projects/11111111-1111-1111-1111-111111111111/items", "status": 200, "contains": "items" }],
  "publicApis": [{ "profile": "public-read-json-v1", "fixture": "fixtures/public-read.json" }]
}
```

`fixtures/public-read.json` содержит `{profile,provider,calls}`. Provider — inert manifest
с собственными ID/name/version/apiVersion/runtimeMode/API descriptor, без assembly,
непустых dependencies/exports/contributions. Каждый call описывает operationId,
точный contractVersion, explicit projectId (null для global), arguments, count,
statusCode и JSON response с буквальной строкой `$fixtureSentinel` внутри.
Все маршруты и primitive args проходят canonical parser/binder. Никаких executable
types/DLL/hooks/URL/headers; фиксированный trusted implementation монтирует GET routes
из проверенных данных только внутри контейнера. Синтетическая схема не доказывает
бизнес-контракт настоящего владельца.

Bounds: один JSON provider profile, 1–8 calls/operations, 1–8 вызовов каждого (32 всего),
32KiB/4096 nodes/depth16/256 array elements/128 object fields на response,
128KiB fixture, 64KiB checks плюс canonical SDK limits. Изолированный
project ID — `11111111-1111-1111-1111-111111111111`; scratch — `/tmp/workshop-project`.
Обязательные dependencies по-прежнему требуют отдельного покрытия ВСЕХ lifecycle
capabilities: этот JSON-only profile не разрешает их загрузку. Сохраняются snapshot/source
fences, phase permits, cancel/Stop, FIFO queue limits и exact old intents/native policy.

### Fixed UI SDK

Адресная проверка fixed UI SDK (без Docker/браузера):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'node tests/PluginWorkshopSmoke/ui-sdk-boundary.mjs'
```

`ui-sdk-boundary.mjs` проверяет настоящий esbuild/Sass: forward `code-syntax` через
`todograph:tokens` и вывод mixin, отказ существующему внешнему SCSS, отсутствие bundle
после отказа и сохранность read-only SDK. Evidence: `artifacts/workshop-ui-sdk-*/result.json`.
`--security` дополнительно проверяет передачу `_code-syntax.scss` агенту через
paginated owner_rules до записи и при восстановлении. Это не UI/E2E-проверка.

- `WorkshopVerificationSmoke.cs`: реальные Roslyn/esbuild/Lit и Docker HTTP, fail → source fix → pass, неисполнение project/npm hooks, offline/read-only/no-secret fixture, stale readiness, exact replay, junction/revocation, controlled AInbox setup/answer/refusal/Stop. Тест явно использует уже удерживаемую verification-блокировку; production всегда получает свою обычную очередь, даже если приложение унаследовало env updater.
- Controlled executor: `Continue`, потеря транспорта после сохранённого native ответа, восстановление наблюдением исходного message ID, преждевременный `Completed` после FAIL и host-продолжение до fix/PASS. Проверяются один user turn, submission fences и report DTO. Это workflow fixture, не доказательство самостоятельной работы живой модели.
- Browser: delayed check/fail/fix/pass, draft/navigation/reload и Stop во время проверки; screenshots `workshop-check-*.png`.
- ITR-020: тот же Chrome-сценарий проверяет компактную шапку и семантические значки: FAIL=`error`, PASS=`check_circle`, Stop=`pause_circle`, недоступный репозиторий=`warning`; текстовые подписи остаются. Новых меню/permissions этот UI не добавляет.

### Живая модель: непрерывное исправление и реальный verifier (ITR-021)

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'dotnet run --project tests/PluginWorkshopSmoke -- --continuous-native'
```

`WorkshopContinuousNative.cs` запускает production host authoring/MCP/worker с фактической настроенной моделью/variant, своей БД и основными Git-репозиториями. Один user turn просит сначала `Continue`, затем реальную проверку исходного ошибочного C# до исправления, исправление backend-плагина и повторный PASS текущего снимка с двумя Docker HTTP assertions. Manifest/assertions, user.txt и соседний плагин сохраняются. Native transcript и host-отчёты проверяются независимо от модельного evidence. Это небольшой HTTP-only пакет, не доказательство произвольной генерации, UI/E2E или установки.

Для отсутствия nested-lock deadlock harness через constructor-only factory authoring явно передаёт существующий `WorkshopVerification(... withinVerificationFixture:true)` с реальным доверенным корнем компиляторов. Тот проверяет фактическую удерживаемую внешнюю блокировку. Production не получает environment/config/API bypass и всегда использует свою FIFO-очередь. Все authoring/правовые/source проверки остаются реальными; модель/permissions не подменяются. AInbox preflight выполняется штатным consumer, ни на какие вопросы/permissions harness не отвечает. При блокировке сохраняются failure-transcript/instructions; установка пакета и production-поручения не выполняются. Бюджет live fixture12минут; исходная/итоговая evidence остаются в `artifacts/plugin-workshop/native-<id>/`.

### Junction настроенного каталога данных (ITR-022)

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'dotnet run --project tests/PluginWorkshopSmoke -- --journal'
```

`WorkshopJournalSmoke.cs` создаёт собственную SQLite через junction data root, воспроизводит старый DemandPlain-отказ и проверяет create_plugin/replay с canonical journal. БД/история не меняются; source junction и ссылка внутри journal по-прежнему отклоняются. Только настроенный host DB root разрешается стандартным ResolveLinkTarget, глобальный source guard не изменяется. `--continuous-native` также использует отдельный junction data root. Старые неизвестные операции и production safe-rebase этим тестом не запускаются повторно.

PASS 25.11.2026: `artifacts/plugin-workshop/journal-351a7bb28c11433e9516018dff61f8dd` и live `artifacts/plugin-workshop/native-c87c358108a94f7b96e466d51fef474c`. Live-модель `openai/gpt-6.1-sol/high` выполнила три настоящие проверки (CS1525 → исправленный PASS → актуальный PASS после README); текущий snapshot, два HTTP assertions, реальный transcript и сохранность manifest/assertions проверены независимо от её итогового ответа. Пакет не установлен.

### Локальные запросы и attention (ITR-023/024)

`--text-client` проверяет настоящий HTTP Get/Reply адаптера на собственном loopback-сервере: exact id/body/channel, not-found/conflict без retry, без чтения production consumer key. Общий host fixture дополнительно проверяет setup GET/Reply, stale assignment/cross-origin/terminal denial. Browser проверяет native permission над transcript, badge вне workshop и в narrow-меню, переход к нужному чату, независимую медленную/неудачную attention загрузку, late permission reply при переходе в другой чат, setup content во время publication, локальный ответ/lost-reply/reload/GET reconciliation и отсрочку без повторного consent.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'dotnet run --project tests/PluginWorkshopSmoke -- --text-client; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; npm.cmd run build:todo-graph; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet run --project tests/PluginWorkshopSmoke -- --browser'
```

Новые screenshots: `workshop-attention-menu-wide.png`, `workshop-permission-pending-wide/narrow.png`, `workshop-setup-publishing.png`, `workshop-setup-pending-wide.png`, `workshop-attention-final-wide.png`. Setup/native backend транспорта здесь controlled; это не утверждение о production permissions/Telegram, и никакой тест за пользователя на его запрос не отвечает.

ITR-025 добавляет HTML/несогласованную версию и повреждённый attention DTO: причина/повтор видны без раскрытия, готовые чаты доступны, `items` не повреждается, последнее подтверждённое число сохраняется. Screenshots `workshop-attention-version-error-wide.png` и `workshop-attention-version-error-narrow.png`. Installed-проверка требует JSON (не HTTP200 с SPA fallback), отсутствие attention-ошибки и read-only наблюдение реального состояния. Недоступный репозиторий controlled fixture остаётся настоящей ошибкой источника после восстановления API, не маскируется нулём.

Регрессия актуализации: delayed attention после первого успеха не включает прелоадер и не меняет timestamp до ответа; неуспех и malformed JSON сохраняют время/данные. При недоступности native источника проверяется видимость последнего запроса и disabled ответа, а не удаление его контекста.

PASS 25.11.2026 (ITR-023–025): `artifacts/plugin-workshop/d33775397ce84e7eaa7a6b7eacf41078/`, verifier `verification-4e45c19e45554863b70920b420f9b113`, security `security-b374ac9381464746a2e108e2ba0321a7`, journal `journal-a2da979a45e24b31ab16fff7f2334dea`. Все пути относительно `artifacts/plugin-workshop/`. Browser errors пусты; explicit once/reject и3 setup решения подтверждены отдельно серверной fixture. Штатное обновление и installed-result не подменяются этим PASS.

Полная повторяемая цепочка текущего среза (из корня репозитория):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'dotnet run --project tests/PluginWorkshopSmoke -- --verification; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet run --project tests/PluginWorkshopSmoke -- --security; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet run --project tests/DevelopmentExecutionSmoke; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; npm.cmd run build:todo-graph; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet run --project tests/PluginWorkshopSmoke -- --browser; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/verify-chatgpt-image-config.ps1'
```

PASS 25.11.2026: verifier `verification-38d6d847d3994af08871ce19c0a4ff8a`, Chrome/host `38603223286047898ab01096cb017c7c` под `artifacts/plugin-workshop/`. Verifier дополнительно прерывает реальный зависший constructor и подтверждает удаление адресного контейнера. Полный автономный цикл живой моделью с новым MCP и произвольные UI/E2E-проверки создаваемых плагинов не заявляются проверенными.

## Миграция и установленный экземпляр

### Source build integration (service-management-launch-plugin ITR-026)

```powershell
$env:PLAYWRIGHT_MODULE = 'C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs'
if (-not (Test-Path -LiteralPath $env:PLAYWRIGHT_MODULE)) { throw 'Укажите существующий одобренный Playwright index.mjs через PLAYWRIGHT_MODULE; зависимости автоматически не устанавливаются.' }
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command '$ErrorActionPreference = "Continue"; npm.cmd run build:todo-graph; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet run --project tests/PluginWorkshopSmoke -- --integration-browser'
```

Для повторной проверки уже опубликованных UI-ассетов добавьте `--published-ui`:
`dotnet run --project tests/PluginWorkshopSmoke -- --integration-browser --published-ui`
внутри `invoke-verify.ps1` с тем же `PLAYWRIGHT_MODULE`. Fixture отдаёт только
`artifacts/todo-graph/wwwroot`, сверяя index с финальной source-сборкой. Это
доказательство опубликованного UI на собственном HTTP/AInbox-contract host, не
запись тестового обращения в рабочую историю и не live production consent.

`--integration` выполняет HTTP/SQLite/Git/actual host restart без Chrome;
`--integration-browser` добавляет видимый Chrome с `start-maximized` и
`viewport:null`. `WorkshopIntegrationHttpSmoke.cs` создаёт только собственные
source/DB/AInbox-contract fixtures: исходный `.csproj` отсутствует до согласия,
адресуется **старый**, не последний turn, проверяются origin/assignment guards,
реальная partial metadata write, остановка/новый host, observe-only reconcile,
отдельный AInbox ID/inline repair reply и настоящий trusted child для завершения.
Constructor/DI-only runner seam проверяет реальный outer verify lock и own-root
handle, не доступна из env/config/API и не доказывает production FIFO end-to-end.
Production использует обычный invoke-verify без inherited bypass.

`integration-browser.mjs <base> <projectId> <chatId> <writeId> <output>` сохраняет
wide/narrow/error/completed PNG и result.json в
`artifacts/plugin-workshop/<fixture-id>/integration-browser/`. Проверяет delayed
первое чтение без блокировки composer, quiet background refresh/достоверное время,
503/recovery, длинные русские данные/типографику, потерянный POST→reload/GET без
повторного ответа, draft, явный repair и focus. Никаких production prompts,
Telegram-ответов, установок/активаций/binding/SM. Model transport и AInbox здесь
controlled; live native permissions/доставка этим не доказываются.

Дополнительное kernel/tool/recovery evidence и команда —
`tests/WorkshopBuildIntegrationSpike/README.md`. Installed read-only сценарий ниже
подтверждает module/UI identity и реальную историю без создания тестового
project-write в пользовательском приложении; отсутствие реального pending
обращения не заменяется выдуманным запросом или самоодобрением.

Отказ OpenCode V2 прерывает шаг и отклоняет все pending permissions той native-сессии. ITR-017 проверяет host `AccessRejected` с `result=null`, `error=null`, без выдуманного отчёта/повторного prompt, включая reload. Отдельное техническое прерывание без адресного AInbox rejection receipt должно остаться ошибкой, а не отказом пользователя. Native helper ожидает host-завершение при reject; не требует несуществующего финального JSON от уже прерванной модели.

Если runner остановился только на проверке уже сохранённых свидетельств, `dotnet run --project tests/PluginWorkshopSmoke -- --read-native-evidence artifacts/plugin-workshop/native-<owned-id>` (через `invoke-verify.ps1`) повторно проверяет собственные failed-native instructions/messages/test.db без сети, новой сессии или модели. Он создаёт отдельный `read-native-evidence-recheck.json`, не переписывает исходный failure и не доказывает незаписанные действия. Проверка инструкций всегда использует decoded `data[].value`, не serialized JSON с экранированными апострофами.

Standard updater после успешного publish и до старта переносит бывший installed `plugin-workshop` в уникальный `artifacts/workshop-migration/<id>/plugin-workshop`. Ничего не удаляется; host БД и JSON в Git common directory остаются на месте. Новые native messages имеют origin `WorkshopChat`; legacy receipt допускается только при точном совпадении с прежним сохранённым намерением. Старый browser route направляет на native страницу, pending tab intents сохраняют ID/аргументы.

Проверка установленного экземпляра без записей и новых поручений:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'node tests/PluginWorkshopSmoke/installed.mjs --expect-migration'
```

`--expect-migration` требует сохранённый backup прежнего explicitly installed package и проверяет его основные файлы по хешу. На установке, где optional-пакета никогда не было, флаг не нужен. Проверяются отсутствие старого ID/DLL в активном каталоге, native module/UI identity, меню, список чатов, loading/типографика wide/narrow и неизменность истории/settings. Production projects не получают тестовые сообщения.

ITR-023–025 опубликованы штатным полным update; installed read-only Chrome wide/narrow PASS: `artifacts/plugin-workshop/installed-native-1795614360823/`. Attention вернул application/json/errors=[] и2 реальных чата, numeric menu badge подтверждён; writes/errors пусты, история/settings не изменены. Скриншоты просмотрены; новая SDK-доработка ITR-027 этим installed-result не покрывается.

Завершающий ChatGPT UI-концепт в том же каталоге: `workshop-ui-concept.png`; предложения отдельно, не применены автоматически. После саморевью исправлен active-match меню при удалении одноразового attention query; `browser.mjs`/`installed.mjs` проверяют `.workshop-link.active` и прямой вход, и адресный переход. Этот малый follow-up требует нового publish/installed screenshot, старый PASS его не подменяет.

Финальный active-menu follow-up и SDK опубликованы. Актуальный installed read-only
Chrome wide/narrow PASS: `artifacts/plugin-workshop/installed-native-1795615594880/`.
Скриншоты просмотрены, версии совпадают, history/settings и permissions не изменялись.
Изображение-концепт остаётся в предыдущем installed-каталоге `installed-native-1795614360823/`;
повторной генерации нет, предложенный layout-redesign без выбора не внедрён.

## Согласованный редизайн мастерской (ITR-028)

`layout.mjs` расширяет controlled browser существующего `--browser`: healthy desktop
геометрия (только временное исключение намеренно missing fixture owner), narrow560x900,
short1280x620, root125%, точные16/20px поля, keyboard и сохранение локального draft.
После layout phase исходные source errors возвращаются; once/reject/setup/reload/late
response assertions продолжаются без ослабления. Никаких новых backend permission/SDK действий.
После визуального саморевью добавлена проверка читаемой высоты permission-area
при одновременных source errors и достижимости exact scope/once/reject без обрезания;
`workshop-permission-actions-wide.png` показывает реальные локальные действия.
Permission и transcript используют один desktop scroll container; на narrow запрос
не зажат во вложенную полосу прокрутки.

После UI-only deploy проверяется реальный установленный UI без подмены API:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session-id>' -Command 'node tests/PluginWorkshopSmoke/installed.mjs --expect-migration --layout'
```

Layout helper заполняет только draft своей временной Chrome-вкладки и восстанавливает
его; HTTP writes по-прежнему запрещены. Screenshots: `layout-desktop.png`,
`layout-narrow-composer.png`, `layout-narrow-heading.png`, `layout-short-composer.png`,
`layout-large-text.png`, `layout-final-desktop.png`. Все требуют визуального просмотра.
Концепт уже выбран пользователем; это продолжение одного завершающего цикла,
повторной генерации не требуется. Статус evidence/publication — ITR-028.

Актуальный source PASS ITR-028: `artifacts/plugin-workshop/9f86964870564676a058b05e896c72cd/`.
Полный native host/visible Chrome, включая readable permission area и обе кнопки,
прошёл; соответствующие wide/narrow screenshots просмотрены. Это controlled model
transport, не разрешение на новый live AI/Verify/rebase.

ITR-028 опубликован штатным UI-only deploy без собственного API restart. Installed
read-only Chrome `--expect-migration --layout` PASS:
`artifacts/plugin-workshop/installed-native-1795619860592/`. Desktop/narrow/short/125%
скриншоты просмотрены, финальный actual screenshot — `layout-final-desktop.png`.
Attention errors=[], writes/pageerrors=[], история 3 чатов/settings сохранены.
Ответы на production permissions не отправлялись; controlled evidence указан выше.

## Исторические evidence первого среза

До перехода optional-срез прошёл controlled Chrome (`e9f0ca6c9f3644cfb036c7f685e5dc9b`), bounded README native (`native-be424baadb5f4c62aacd7c58f2504036`), build/296tests/architecture и installed read-only (`installed-1795529797304`). Они не доказывают новый native chat-first путь: он проверяется отдельными свежими fixtures.
# Картинки и верхняя панель модели (ITR-047/048)

Из корня `D:\Projects\boy-scout`:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'node tests/PluginWorkshopSmoke/image-state.mjs; if ($LASTEXITCODE -eq 0) { npm.cmd run build:todo-graph }; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/PluginWorkshopSmoke -- --images --images-browser --playwright-module C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/workshop-images-browser-itr048-dc8cee/node_modules/playwright/index.mjs }'
```

Последний параметр — путь к существующему Playwright. Текущая отдельная копия
1.65.2 подготовлена в разрешённом Temp через npm `--ignore-scripts`; это не новая
зависимость продукта и не гарантированный бессрочный адрес (известный BSR-000486).
Если её нет, требуется отдельная управляемая установка тестового инструмента,
не подстановка другого браузера. Только Google Chrome, headless:false,
start-maximized/viewport:null; narrow — размер настоящего окна через CDP.

`--images` без browser параметров проверяет actual HTTP/multipart/SQLite/worker,
image-only, порядок/байты/имена, signature rejection, foreign ownership, restart,
continuation, точный replay без нового input/assignment/blob. Исполнитель модели
контролируемый, не проверка зрения живой модели. Браузер создаёт только owned чат,
пишет в clipboard собственное тестовое PNG и вставляет Ctrl+V, удаляет второе
вложение, восстанавливает Blob/text/model/mode после reload, теряет уже принятый
HTTP-ответ и сверяет исходный request после второго reload. Проверяет wide/narrow,
размеры полей, overflow, расположение селекторов и отображение сохранённого PNG.
Не запускает production-сессии, реальные plugins/rebase или установку.

`image-state.mjs` отдельно проверяет отказ локального storage до HTTP и сохранение
pending fence при ошибке очистки уже принятого draft; это state test, не браузер.
Evidence — новый `artifacts/plugin-workshop/<UUID>/images-*.png` и result JSON.

После штатного обновления установленного host — отдельная проверка без отправки
production-сообщений (нужен существующий неактивный чат):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/PluginWorkshopSmoke/run-image-card-browser.ps1 -PlaywrightModule C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/workshop-images-browser-itr048-dc8cee/node_modules/playwright/index.mjs'
```

Она блокирует все API writes, меняет только собственный изолированный browser
draft/clipboard, проверяет actual Ctrl+V/reload/удаление и wide/narrow; история
сверяется до/после. Кадры — `artifacts/plugin-workshop/images-installed-<time>/`.

ITR-049 дополняет этот сценарий проверками горизонтальных карточек: размер1536Б
отображается как1,5КиБ,2048Б —2КиБ; длинное русское имя переносится целиком,
несколько файлов и keyboard Enter удаляют только выбранное вложение. Имя16px,
размер14px, одна подписанная кнопка удаления, без дублирующегоX. Форматирование
границ Б/КиБ/МиБ отдельно проверяет `image-card-state.mjs` через invoke-verify.
До публикации у browser script допустим `--candidate-ui`: только compiled
`src/TodoGraph.Api/wwwroot` подставляется в изолированном Chrome вместо установленного
UI, API остаётся реальным read-only. В result.json такой target явно обозначен,
это не installed PASS. После штатного deploy повторять без этого flag.

Штатный entry point — `run-image-card-browser.ps1`: общий предел150секунд,
stdout/stderr в `artifacts/plugin-workshop/card-browser-run-<UUID>/`, шаги внутри
каталога browser evidence — `steps.log`. При превышении предела runner завершает
только собственное дерево Node/Chrome, освобождая verify-очередь. Для candidate
runner принимает `-CandidateUi`; установленные проверки запускаются без него.

## Диагностика восстановления вложений (ITR-050)

`image-restore-state.mjs` проверяет сохранение Error.name/message (включая native
DOMException), read-only retry, сохранность текста и исходного pending UUID/fence.
`image-restore-browser.mjs` в собственном Chrome profile сохраняет реальный File в
native IndexedDB, однократно вызывает native DataError на чтении с некорректным
ключом, затем проверяет отображение причины, wide/narrow и восстановление прежних
байтов кнопкой повтора. Это контролируемая fault injection, не доказательство
причины ошибки в пользовательском profile. Все production API writes запрещены;
deleteDatabase/очистка хранилища/новая отправка не используются.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'node tests/PluginWorkshopSmoke/image-restore-state.mjs; if ($LASTEXITCODE -eq 0) { powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/PluginWorkshopSmoke/run-image-card-browser.ps1 -PlaywrightModule C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/workshop-images-browser-itr048-dc8cee/node_modules/playwright/index.mjs -RestoreFailure }'
```

До static deploy добавить `-CandidateUi` после `-RestoreFailure`; target в JSON
различается. Кадры/JSON — `artifacts/plugin-workshop/image-restore-<time>/`.

## Независимое хранение истории (ITR-052)

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'dotnet run --project tests/PluginWorkshopSmoke -- --history-storage --history-storage-browser --playwright-module C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/workshop-images-browser-itr048-dc8cee/node_modules/playwright/index.mjs'
```

Owned HTTP/SQLite/Git fixture сначала создаёт реальное изображение/assignment,
затем воспроизводит legacy layout, проверяет byte-for-byte JSON и SHA256 картинки,
одну исходную квитанцию при replay, отказ публикации повреждённого источника и
повтор после исправления. После остановки host переименовывает только собственный
fixture repository: новый host обязан прочитать history/image без source/Git,
но отказать новому исполнению и чужому project/chat. Старые source/staging файлы
сохраняются. Два явно ограниченных concurrent GET проверяют общий importer;
без unbounded fan-out. Chrome maximized/viewport:null/reload/wide/narrow использует
тот же owned host при действительно отсутствующем репозитории. Кадры/result —
`artifacts/plugin-workshop/<UUID>/history-*`. Это не live-model/plugin E2E.

Перед штатной host-публикацией сохранить installed API baseline, после — сверить
в том же каталоге (обе команды через invoke-verify):

```powershell
node tests/PluginWorkshopSmoke/history-storage-installed.mjs capture artifacts/plugin-workshop/history-installed-<своя-метка>
node tests/PluginWorkshopSmoke/history-storage-installed.mjs verify artifacts/plugin-workshop/history-installed-<та-же-метка>
```

Этот script использует только HTTP GET: сверяет все ранее доступные chat UUID,
input/request/assignment/rejection и точные image hashes. Новая версия host при
GET может выполнить согласованный copy-only legacy import; старые источники не
удаляются. Недоступные legacy-источники не означают пустую историю и учитываются
отдельно; наличие доступных чатов не доказывает полноту остальных источников.

Installed Chrome после update (тот же baseline, через invoke-verify):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/PluginWorkshopSmoke/run-image-card-browser.ps1 -PlaywrightModule C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/workshop-images-browser-itr048-dc8cee/node_modules/playwright/index.mjs -HistoryInstalledDirectory artifacts/plugin-workshop/history-installed-<та-же-метка>
```

Runner ограничивает свой Node/Chrome tree150секундами. Browser выбирает только
существующий неактивный original chat, сверяет текст старых turns, wide/narrow и
reload. Все API writes запрещены, production-модель не вызывается, пользовательские
черновики не читаются/не изменяются (изолированный profile). Кадры и JSON в baseline
directory. GET baseline script имеет45s deadline и durable capture/verify-steps.log;
timeout не считается подтверждением пустого результата или успешной миграции.
