# Проверка очереди удаления worktree

## Локальная ошибка удаления и Unknown — wish17

Текущая адресная регрессия нового workflow:

```powershell
# Внутри одного scripts/invoke-verify.ps1 с собственным SessionId:
dotnet run --project tests/LaunchProviderRuntimeSmoke -- --local-removal-failures <git-worktrees-package> <mutation-owner-fixture-package>
node tests/WorktreeRemovalQueueSmoke/local-failure-browser.mjs <git-worktrees-package> <новый-browser-output>
node tests/WorktreeRemovalQueueSmoke/local-failure-installed.mjs <новый-installed-output> <точный-установленный-пакет>
```

Native проверяет настоящий private пакет/host admission/SQLite/Git без зарегистрированного
AInbox: pre-delete repair, неполный ZIP/явное новое согласие, известный архивный partial,
local retry/dedup, disabled, Unknown repair, legacy late reply/history, changed snapshot
и ровно одно связанное guarded продолжение. Все данные/удаления — свои fixtures.

Browser runner перехватывает все API до сети; установленный runner разрешает только
GET/HEAD/OPTIONS и **не нажимает** retry/check/decision пользовательской операции.
Оба требуют видимый maximized Chrome/viewport:null и доступный input desktop.
PNG fixture не является installed proof. Результаты/границы: `docs/worktree-local-failure.md`.

Исторические команды ниже, ожидающие публикацию/ответ AInbox для partial/Unknown
(`--recovery-only`, старые archive-inline сценарии), описывают прежние версии,
а не актуальный regression нового локального workflow. Они не возвращают старые
правила в production и не дают разрешения отправлять реальные обращения ради теста.
Новый native entry использует actual host mutation admission, не устаревшие root-DI
предположения прежнего общего harness. ZIP retention/process-stop suites не заменяются.

## Known partial retry и быстрый ACK (2.3.10, ITR-023/024)

Все команды — из корня репозитория, свой стабильный SessionId и **новый** output.
Не применять их к пользовательским worktree. Финальный пакет:
`artifacts/known-retry-release-8a3c91-r1/git-worktrees`, clean original2.3.9:
`artifacts/pinned-ui-64c9ab/prepared-r1/git-worktrees`.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command '$env:WORKTREE_REMOVAL_TEST_PACKAGE=[IO.Path]::GetFullPath("artifacts/known-retry-release-8a3c91-r1/git-worktrees"); dotnet run --project tests/WorktreeRemovalQueueSmoke -- --known-retry-only'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command 'node tests/WorktreeRemovalQueueSmoke/retry-browser.mjs artifacts/known-retry-release-8a3c91-r1/git-worktrees artifacts/my-new-retry-browser'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command 'node tests/WorktreeRemovalQueueSmoke/current-removal-ui.mjs artifacts/my-new-retry-real 2.3.10'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command '$env:PIN_WORKTREES_ONLY="1"; node tests/PinnedListsSmoke/current-ui.mjs artifacts/my-new-pin-real 2.3.10 37db93da-0111-4b8f-ba22-db7b003d91bb'
```

- Native suite создаёт только свой Git repo и отдельные CWD-holder процессы в
  `artifacts/worktree-removal-queue/<unique>`. Проверяет bounded32/33/ACL/cancel,
  настоящий partial permanent, zero-new-AInbox, guards и attempthistory, HEAD/
  инкарнацию/Unknown, original deleteBranch=true, replay/restart, legacypending
  AInbox с задержкой/ошибкой/поздним ответом. AInbox — только fixture, реальный
  сервис/решения не изменяются. Fullsummaryreader намеренно бросает; targetedreader
  читает настоящий Git. Полный suite занимает более двух минут, не обрывать на120s.
- `retry-browser.mjs` — видимый maximizedChrome/viewport:null, actual package JS
  на своём localhost, API перехвачен **до сети**. Явно помеченный browserfixture:
  delayedACK/GET, busylabel, singlePOST, lostACK/originalUUID/exactreplay, repeatpartial
  spinner reset, deleteBranch warning/cancel, Unknowncheck. Никаких native mutations.
- `current-removal-ui.mjs` — настоящий installed ServiceManagement UI, только GET.
  Показывает исходную частичную job, retry/cancel **не нажимает**, проверяет новый
  pin layout и пять actuallaunchdots/popover/Webrebuildcontrol, не запускает SM.
  Реальные PNG: `artifacts/known-retry-current-8a3c91-r1/`.
- `PIN_WORKTREES_ONLY=1` отделяет worktree pin от независимого projectpin сценария.
  Только storage своего browserprofile; backendwrites запрещены. Проектный цикл
  Space→Enter отдельно остановился в старой проверке, не считается PASS и не был
  исправлен попутно: BSR-80853ccdd6a7ddcbbc2b4ff3f70548cf.

Прежние команды/исторические ограничения ниже не являются новым разрешением
менять размер окна, запускать headless либо возвращать legacyUI. Текущие runners
используют видимый GoogleChrome, --start-maximized и viewport:null без числовых
размеров. Скриншот browserfixture не выдаётся за настоящий экран TodoGraph.

## Archive → Restore → Delete ZIP (2.1.1)

Текущий основной сценарий заменяет прежнюю первичную «Удалить навсегда» ниже:
жёлтая «Архивировать», отдельная красная «Удалить без архива», сохранённые архивные
строки/срок/tooltip, восстановление и адресное удаление ZIP.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command 'node --test tests/WorktreeCatalogSmoke/archive-model.test.mjs; if ($LASTEXITCODE -eq 0) { node tests/WorktreeRemovalQueueSmoke/permanent-presentation.mjs }'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command '$env:WORKTREE_REMOVAL_TEST_PACKAGE=''artifacts/worktree-archive-lifecycle/prepared-8a3c91-r3/git-worktrees''; $env:PROJECT_CONTENT_CHROME_MODE=''normal''; $env:PLAYWRIGHT_MODULE=''C:/Users/denis.aktuganov/AppData/Local/npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs''; dotnet run --project tests/WorktreeRemovalQueueSmoke -- --archive-lifecycle-browser --nested-layout'
```

Вторая команда создаёт только свой scratch Git repo. Actual isolated API/ZIP/Git
проверяются до Chrome, затем actual widget на /fixture/archives (не подстановка
данных браузером), Archive/Restore/Delete ZIP/permanent, cancel/tooltip/yellow,
wide/narrow/screenshots. Без browser заменить на --archive-lifecycle-only.
Срок моделируется прошлой закреплённой датой только в своей остановленной scratch
очереди. Root host TimeProvider не импортируется произвольно в private DI;
legacy --retention-only ниже пока имеет эту неверную предпосылку, отдельный BSR.

Сохранённый read-only installed UI сценарий, новый output:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command '$env:PROJECT_CONTENT_CHROME_MODE=''normal''; $env:PLAYWRIGHT_MODULE=''C:/Users/denis.aktuganov/AppData/Local/npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs''; node tests/WorktreeCatalogSmoke/installed-archive-controls.mjs artifacts/worktree-archive-lifecycle/installed-repeat-<id>'
```

Он открывает живой ServiceManagement список и диалог, но не подтверждает команду
и блокирует API writes. Архивов пользователя ради screenshot не создаёт. Состояние
результатов/ограничений — .agent-work/tasks/worktree-archive-lifecycle/ITR-003.

## Историческое единое «Удалить навсегда» (ITR-010,2.0.12)

Основная текущая GUI-проверка после явно согласованной смены метода — видимый
обычный Chrome через Windows UI Automation, без CDP. Скрипт ждёт ручной активации
собственного окна, если Windows оставляет Telegram/другое окно активным; никаких
клавиш в чужое окно не отправляет. Отдельный профиль, source/private API и ресурсы
принадлежат fixture. Не считает недоступный foreground успешной проверкой.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command '$env:WORKTREE_REMOVAL_TEST_PACKAGE = (Join-Path (Get-Location) artifacts/permanent-removal-a82f19/release-v12-final/git-worktrees); dotnet run --project tests/WorktreeRemovalQueueSmoke -- --permanent-only --gui-browser'
```

Actual UIA runner — `gui-permanent-browser.mjs` + `chrome-window.ps1`: source-row,
диагностический диалог, wide/narrow/zoom, одно confirmation и own queued deletion,
видимый terminal status. Parent HTTP сверяет ровно один UI write, permanent flag,
отсутствие ZIP и нетронутую blocked fixture. До PASS/просмотра PNG нельзя считать
их visual proof. Для installed read-only после публикации:
`node tests/WorktreeRemovalQueueSmoke/installed-permanent-gui.mjs <новый-output>`
внутри invoke-verify. Только focus/screenshots/zoom, ни Invoke delete, ни stop/decision.

Перед запуском Chrome runner проверяет настоящий HTTP document, начальные JS/CSS,
catalog version и project enabled. Для отдельной проверки без браузера замените
`--gui-browser` на `--gui-http-only` в первой команде. `httpPassed` не означает
`browserPassed`: preflight проверяет выдачу, не исполнение JS или внешний вид.
Журнал fixture содержит bounded started/completed method/path/status без payload.
Native Chrome открывается с about:blank; проверенный адрес передаётся через его
адресную строку UIA ValuePattern + Enter после проверки владельца/foreground.
Ожидание ручной активации90s выполняется только один раз; при ошибке не повторяется
ради скриншота чужого окна. Собственное дерево accessibility сохраняется отдельно
до фокуса и при отказе. Результаты/лимиты не подменяют факт visual проверки.

`gui-chrome-probe.mjs <новый-output>` отдельно проверяет транспорт нативного окна
на своей простой HTTP-странице; это не интерфейс TodoGraph. CDP navigation/attach
в этой среде отдельно заблокированы; native UI PASS не объявляется ремонтом CDP.

Отдельный согласованный native address control (ITR-013):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command 'node tests/WorktreeRemovalQueueSmoke/gui-chrome-probe.mjs artifacts/my-new-chrome-navigation --navigation'
```

Сначала startup-page/кнопка/POST, затем Ctrl+L и переход на второй адрес того же
собственного Node-сервера. `native-window-result.json.navigation` хранит фактический
keyboard focus/value до/после; Enter не отправляется при неподтверждённом фокусе
или адресе. Успех требует GET второй страницы и accessible результата. Нет CDP,
clipboard, изменения keyboard layout/settings или записи в TodoGraph.

Первоначальный Playwright-профиль — `permanent-browser.mjs` (сейчас CDP blocked).
Прежние browser fixtures,
опирающиеся на checkbox ignored/«Архивировать и удалить»/inline список процессов,
описывают legacy UI и не являются регрессией новой формы. Legacy API/архивная
совместимость проверяются native/HTTP профилями без этих старых browser assertions.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command 'node tests/WorktreeRemovalQueueSmoke/permanent-presentation.mjs; if ($LASTEXITCODE -eq 0) { & tests/WorktreeRemovalQueueSmoke/verify-permanent.ps1 -Package artifacts/permanent-removal-a82f19/release-v12/git-worktrees -Browser }'
```

`verify-permanent.ps1` сначала выполняет native permanent/Unknown-recovery,
path guards и nested legacy archive regression, затем (при `-Browser`) новый
видимый обычный Chrome через существующий helper, maximized/viewport:null,
wide/narrow/125%, отдельную диагностику, очередь/error/retry и одно подтверждение.
Все удаления/ответы/процессы — только собственные fixtures на случайном порту;
браузерный сценарий отказывается работать на installed5207. Реальные копии/сессии
не останавливаются/не удаляются. PNG/receipts — `artifacts/worktree-removal-queue/<uuid>`.

`permanent-presentation.mjs` исполняет настоящий renderer со stub транспорта;
не является visual/E2E proof. `SourceBaseline.cs` сверяет checksum исходников с
original portable PDB без исполнения original DLL. После отказа минимального
baseline UI reproduction пользователь отдельно согласовал пакет с двумя соседними
UI-правками того же экрана. Готовый release собирается штатным publish-plugins,
а не путём ослабления original/host updater guards.

## Внутренние worktree и границы удаления (ITR-017)

Зарегистрированная дополнительная копия может находиться под основным worktree,
например `<repository>/.worktrees/<name>`. Это не конфликт с основной копией.
По-прежнему запрещены main/его предок, shared Git directory и его подкаталоги,
хранилище очереди/архивов, пересечения с дополнительными копиями, symlink/junction
в адресе. Admission, архивное удаление и recovery используют одну границу хранения.
Исправление не отвечает за пользователя на старое AInbox-решение и не повторяет
Unknown: после обновления требуется явная «Проверить заново», затем отдельное
подтверждение актуального архивного продолжения.

Собственный новый output; команда из корня под одной блокировкой:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/publish-plugins.ps1 -PluginId git-worktrees -Output artifacts/prepared-nested-paths-example -Configuration Release; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; $env:WORKTREE_REMOVAL_TEST_PACKAGE = (Join-Path (Get-Location) artifacts/prepared-nested-paths-example/git-worktrees); dotnet run --project tests/WorktreeRemovalQueueSmoke -- --path-guards-only; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet run --project tests/WorktreeRemovalQueueSmoke -- --archive-removal-only --nested-layout; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet run --project tests/WorktreeRemovalQueueSmoke -- --recovery-only; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; $env:PLAYWRIGHT_MODULE = (Join-Path $env:LOCALAPPDATA npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs); dotnet run --project tests/WorktreeRemovalQueueSmoke -- --recovery-only --nested-layout --browser'
```

Повтор готового пакета — тот же Command без `publish-plugins.ps1`. Для red-проверки
указать в `WORKTREE_REMOVAL_TEST_PACKAGE` оригинальный пакет до исправления и
запустить `--path-guards-only`: первый nested admission должен упасть на пересечении.
`--nested-layout` переносит все обычные fixtures профиля под `<root>/.worktrees`,
добавляя `.worktrees/` в локальный exclude основного Git; без него остаётся прежняя
внешняя компоновка. Это не отключает проверку адреса/junction самой удаляемой копии.
Неигнорируемый dangling junction отдельно воспроизвёл unhandled500 читателя статуса
(BSR-4fb89a5c9bb19595ca718b9cc38f2f39); этот соседний дефект не исправлен этим patch.
Protected-path fixtures создают только
свои настоящие Git-регистрации, включая под shared `.git`, data store и обе стороны
пересечения linked worktree. Recovery дополнительно запрещает metadata-only cleanup
отсутствующей папки в shared Git. Ref/config/основные файлы и исходные receipt bytes
проверяются на сохранность; AInbox — контролируемый adapter, не live обращения.

`nested-recovery-browser.mjs` работает с текущим plugin-owned диалогом: проверка
Unknown → адресное решение → отмена confirmation без POST → defer/reload → recheck
→ linked archive/deletion. Видимый Google Chrome maximized/viewport:null,
узкое настоящее окно и125%. Результаты/PNG: `artifacts/worktree-removal-queue/<uuid>/`.
Для явно выбранного обычного запуска Chrome перед runner задайте
`Set-Item Env:PROJECT_CONTENT_CHROME_MODE -Value normal`; автоматической смены браузера/режима нет.
Destructive проверки не используют пользовательские worktree, не меняют live queue
и не выдают тестовый AInbox adapter за проверку реального Telegram.

Полный последовательный набор external/nested archive+recovery и nested missing,
с сохранением отдельных логов (не вызывать wrapper вложенно):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command '$env:PLAYWRIGHT_MODULE = (Join-Path $env:LOCALAPPDATA npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs); & tests/WorktreeRemovalQueueSmoke/verify-nested-paths.ps1 -PackagePath artifacts/prepared-nested-paths-example/git-worktrees -OutputDirectory artifacts/nested-paths-example-checks -Browser'
```

Для повтора только выбранных профилей runner принимает, например,
`-Profile missing-nested,recovery-nested-chrome -Browser`; прежний output не перезаписывать.

После штатной публикации — read-only проверка адресной реальной Unknown операции
с уже созданным `AwaitingDecision` recovery (подставить подтверждённый clean пакет,
projectId/requestId). Она сверяет live version, DLL/dependency hashes и UI asset,
открывает прежний диалог на wide/narrow125/reload, блокируя ВСЕ browser API writes.
Сохранённая прежняя оценка не становится новым разрешением; recheck и ответ не нажимаются.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command 'Set-Item Env:PLAYWRIGHT_MODULE -Value (Join-Path $env:LOCALAPPDATA npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs); Set-Item Env:PROJECT_CONTENT_CHROME_MODE -Value normal; node tests/WorktreeRemovalQueueSmoke/installed-path-fix.mjs artifacts/nested-paths-installed-example artifacts/worktree-size/prepared-isolated-r1/git-worktrees <projectId> <requestId>'
```

Это не проверка фактического удаления пользовательской копии: проверяются отдельные
целевые branch/registration/папка/.git до и после, не изменение всего репозитория
параллельными агентами. Ничего не создавать в live queue ради прохождения проверки.
Явный `--api-only` проверяет только API/пакет/целевую сохранность без запуска Chrome;
его `browserPassed=false` не является UI PASS и не заменяет браузерную проверку.

## Остановка владельца папки (1.9.0)

Плагин `git-worktrees` владеет кнопкой/intent/worker и Windows adapter, не управляет
отдельными AI-сессиями и не вызывает native API/CLI их провайдера. Операция закрывает
весь явно выбранный OS-процесс, который может обслуживать другие worktree/проекты.
Предупреждение об этом и возможной потере данных видно до публикации AInbox.
Агентам мастерской/обычных задач это не выдаёт права останавливать процессы.

Из диагностической проекции берутся точные `pid`/`startedAt`; клиент не задаёт путь
или команду. POST `removal-queue/{jobId}/process-stops` с `{ requestId, pid, startedAt }`
создаёт только intent запроса разрешения. Ответ через `.../{stopId}/decision` использует
прежний `{ requestId, decisionId, optionId }` и тот же `IInboxChoiceRequests` AInbox.
Отдельные POST `cancel`/`resume` принимают `{ requestId }`. Префикс всех маршрутов:
`/api/plugins/git-worktrees/projects/{projectId}`. Новый общий host/SDK не требуется.

- Сначала отдельное согласие на `.NET Process.CloseMainWindow` (WM_CLOSE).
- При отсутствии главного окна/незавершении за15секунд — **новый** адресный вопрос force.
- Force использует `TerminateProcess` только закреплённого process handle; PID/time,
  связь с прежней incarnation папки, project availability и защитные ограничения
  проверяются перед действием. Дочерние процессы не завершаются автоматически;
  console-wide CTRL_C, kill по имени/командной строке и повышение прав запрещены.
- Host TodoGraph, критические процессы, службы/session0, компоненты Windows и другой
  Windows-пользователь не допускаются к остановке. Недоступность не обходится.
- Intent/фазы/прежние AInbox IDs и internal CAS revision сохраняются в plugin-owned
  queue. UI получает отдельную view без внутренней revision/истории исполнения.
  Durable `Executing` записывается до OS call; после прерывания — `Unknown`, без replay.
- Доступны deny/defer/cancel и явный resume. Новый запрос после отказа/Unknown возможен
  только по отдельной кнопке, со свежими проверками и новым AInbox consent.
- Пока остановка ожидает решения/исхода, конфликтующие действия удаления заблокированы
  с объяснением и доступной отменой stop на месте. Само удаление после stop не запускается.

Сохраняемый native/HTTP/Chrome сценарий на **собственных** process/window/CWD fixtures:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/publish-plugins.ps1 -PluginId git-worktrees -Output artifacts/prepared-stops-example -Configuration Release; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; $env:WORKTREE_REMOVAL_TEST_PACKAGE = (Join-Path (Get-Location) artifacts/prepared-stops-example/git-worktrees); $env:PLAYWRIGHT_MODULE = (Join-Path $env:LOCALAPPDATA Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs); dotnet run --project tests/WorktreeRemovalQueueSmoke -- --process-stops-only --browser'
```

`process-stops-browser.mjs` проверяет публикацию/недоступность/восстановление AInbox,
отказ/отсрочку/reload/resume/cancel, отдельное force-согласие и завершение только
собственного console helper, wide/narrow125%. Native-фаза проверяет также настоящий
WM_CLOSE, guards/idempotence, restart с pending request и моделированный durable
Executing при остановленном собственном host (не реальный power loss), без replay.
Реальные пользовательские процессы/копии и live AInbox не затрагиваются.

После отдельно разрешённой установки — только просмотр реальной кнопки, без клика:
тот же `installed-inline-decision.mjs` с `--directory=... --process-stops` под
`invoke-verify.ps1` и `PLAYWRIGHT_MODULE`, как в командах ниже. Все API writes
блокируются; исходная запись удаления сравнивается до/после. Это **не** разрешение
создавать реальный запрос AInbox или останавливать opencode/dotnet пользователя.

## Владельцы оставшейся папки (1.8.0)

Диагностика принадлежит `git-worktrees`: GET
`/api/plugins/git-worktrees/projects/{projectId}/removal-queue/{requestId}/directory-users`.
Принимает только ID существующей partial/deferred операции, а не путь/PID клиента.
Проверяет прежний репозиторий, регистрацию, incarnation, project availability;
показывает владельцев самого каталога, не гарантирует поиск блокировок вложенных файлов.
Native класс47 reserved for system use, проверка ограничена Windows x64; native error,
unsupported и неполные сведения не превращаются в успешный пустой список.
Никаких остановок, повышения прав, ответов AInbox или продолжения удаления в GET нет.
Список на экране не является разрешением завершить процесс.

Из корня, собственный новый output (имя output выбирается один раз):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/publish-plugins.ps1 -PluginId git-worktrees -Output artifacts/prepared-directory-users-example -Configuration Release; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; $env:WORKTREE_REMOVAL_TEST_PACKAGE = (Join-Path (Get-Location) artifacts/prepared-directory-users-example/git-worktrees); $env:PLAYWRIGHT_MODULE = (Join-Path $env:LOCALAPPDATA Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs); dotnet run --project tests/WorktreeRemovalQueueSmoke -- --directory-users-only --browser'
```

Повтор уже подготовленного пакета: тот же Command без `publish-plugins.ps1`.
Fixture создаёт собственный Git/worktree, helper с CWD и настоящее partial удаление
пустого каталога. GET проверяет exact PID/start time/name, foreign/unknown/disabled/
replaced/canceled guards, неизменность операции и обновление после кооперативного
выхода helper. Реальные пользовательские копии/процессы не меняются.
`directory-users-browser.mjs`: видимый Chrome maximized/viewport:null, source menu и
queue, задержанный GET с доступными решениями, error/unsupported с сохранением
последних данных/времени, refresh/reload, router-навигация с отбрасыванием позднего
успеха detached observer, wide/narrow/125%, отсутствие browser writes.
Evidence: `artifacts/worktree-removal-queue/<uuid>/directory-users-*` и `result.json`.
Эта проверка не подтверждает stop/force, другие ОС/архитектуры и установку пакета.

После отдельно разрешённого scoped update — read-only проверка настоящего partial:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command '$env:PLAYWRIGHT_MODULE = (Join-Path $env:LOCALAPPDATA Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs); node tests/WorktreeRemovalQueueSmoke/installed-inline-decision.mjs artifacts/worktree-removal-queue/installed-directory-users --directory-users'
```

Все API writes блокируются; реальная запись удаления сравнивается до/после.
Отсутствие подходящего partial — останов проверки, не разрешение создавать его.
Для конкретного исходного скриншота добавьте `--directory=<абсолютный-путь>`
(кавычки нужны для пути с пробелами). Без параметра выбирается первый подходящий partial.

## Запрос решения на месте операции

`archive-browser.mjs` в `--archive-removal-only --browser` проверяет исходное меню:
содержание запроса/последствия и все варианты видны ещё во время публикации AInbox;
ответы до её подтверждения недоступны с объяснением, отмена доступна. Fixture-only
`/fixture/inbox/hold` удерживает настоящий вызов adapter без production endpoint.
Затем моделируются недоступность AInbox, восстановление, reload без дубликата,
локальный адресный ответ с подтверждением потери данных, настоящее частичное удаление
изолированной копии, видимая первая конкретная причина, defer/cancel.
Chrome видимый, maximized/viewport:null; narrow/125% — изменением настоящего окна.
Скриншоты: `artifacts/worktree-removal-queue/<uuid>/archive-inline-*.png`.

Для повторной отладки только этого браузерного пути после сборки пакета:
`dotnet run --project tests/WorktreeRemovalQueueSmoke -- --archive-inline-only`
через `invoke-verify.ps1`. Создаёт собственные две Git-копии и настоящий ZIP/partial,
но не повторяет весь независимый native archive/restart набор.

Только чтение реального partial после штатного UI deploy:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command 'node tests/WorktreeRemovalQueueSmoke/installed-inline-decision.mjs'
```

Все browser API writes блокируются; существующее решение сравнивается до/после.
Без подходящей реальной операции сценарий останавливается, не создавая её.
Скриншоты и JSON: `artifacts/worktree-removal-queue/installed-inline-decision/`.
Это не проверка доставки реальным AInbox/Telegram или разрешение продолжить пользовательское удаление.

После согласованного UI polish `inline-presentation.mjs` дополнительно проверяет
полную ширину и отдельный акцент retry, вторичную строку defer/cancel, отсутствие
primary-стиля у loss consent и нейтральный блок ошибки с исходным текстом и body-шрифтом.
Эта проверка общая для source menu, queue dialog и установленного read-only пути.
Installed-сценарий также проходит Tab retry→defer→cancel, проверяя видимый focus
и полную достижимость последней кнопки в прокручиваемом меню, включая narrow125%.
Для сохранения прежних screenshot-концептов можно передать отдельный каталог:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command 'node tests/WorktreeRemovalQueueSmoke/installed-inline-decision.mjs artifacts/worktree-removal-queue/installed-inline-decision-polish'
```

## Автоочистка ZIP (с1.7.0; текущая версия1.7.1)

В1.7.1 добавлена синхронизация Read/publish очереди на Windows и согласованные
карточки операций/блок срока/предупреждение неполного ZIP. Persistence-only проверка:
`tests/WorktreeQueuePersistenceSmoke/README.md`. Native profiles ниже остаются обязательными.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command 'node scripts/build-plugin-ui.mjs artifacts/plugins-development --package src/Plugins/GitWorktrees; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet publish src/Plugins/GitWorktrees/GitWorktrees.Plugin.csproj -o artifacts/plugins-development/git-worktrees; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet run --project tests/WorktreeRemovalQueueSmoke -- --retention-only --browser'
```

`--installed` использует копию опубликованного Release-пакета, не пользовательские
архивы. Harness создаёт собственные настоящие ZIP/ветки/копии через API, внедряет
тестовый .NET TimeProvider **только в fixture DI**, не меняет системное время и не
добавляет production endpoint ускорения срока. Проверяются1/7дней без ожидания суток,
прикреплённая дата после смены настройки, Completed/Canceled vs Deferred/Unknown,
project disabled/restart/re-enable, durable Deleting present/absent, sharing violation,
restore/retry, заменённый ZIP/legacy stale consent, exact path/junction, недоставленный
AInbox/cancel, defer/resume, orphan/metadata сохранность. Смена состояний для checkpoint
осуществляется только на остановленной собственной fixture; реальные данные не меняются.

`retention-browser.mjs`: видимый Chrome maximized/viewport:null, статусы удалённого и
защищённого архива, адресное решение legacy/defer/resume/confirm, narrow/125%, задержанный
ответ с доступной навигацией и поздним успехом. Загрузка очереди задерживается отдельно:
каталог и поиск должны стать доступны раньше, а повторная отправка решения защищена.
Screenshots/JSON: `artifacts/worktree-removal-queue/<uuid>/retention-*`.
IInboxChoiceRequests в fixture — контролируемый adapter, не live AInbox/Telegram.

После применения UI-концепта те же browser scripts дополнительно проверяют через
`queue-presentation.mjs` границы карточек, отдельный блок автоочистки с `<time>` и
сохранение размеров текста/переносов на narrow125%. Archive removal сценарий проверяет
янтарный статус неполного ZIP/числа проблем и раскрытие предупреждений клавиатурой
с видимым focus. Цвет не заменяет текст причины и прежние адресные подтверждения.

Установленный интерфейс без удаления или публикации решений:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command 'node tests/WorktreeRemovalQueueSmoke/installed-retention.mjs'
```

Выбирается существующий неистёкший Scheduled ZIP в видимой истории, не создаются
фальшивые данные; все API writes блокируются, исходная archive projection и stat
сравниваются до/после. Screenshots/JSON:
`artifacts/worktree-removal-queue/installed-retention/`, финальный maximized screenshot —
`installed-retention-final.png`. Отсутствие подходящего реального архива — честный
останов проверки, не разрешение создавать/просрочивать пользовательские данные.

## Встроенная проверка/продолжение Unknown (git-worktrees1.6.0)

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command 'node scripts/build-plugin-ui.mjs artifacts/plugins-development --package src/Plugins/GitWorktrees; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet publish src/Plugins/GitWorktrees/GitWorktrees.Plugin.csproj -o artifacts/plugins-development/git-worktrees; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet run --project tests/WorktreeRemovalQueueSmoke -- --recovery-only --browser'
```

`--installed` вместо publish использует копию опубликованного Release-пакета в новой
собственной fixture. Native Git создаёт только собственные ветки/копии. Прерывание
моделируется durable Unknown checkpoint при **остановленном** fixture host; реальные
пользовательские записи не меняются. Проверяются оригинальные receipt bytes до/после,
остатки без .git, отсутствие остатков, metadata-only cleanup без изменения перенесённых
файлов, потерянная публикация/real restart, stale decision, defer/cancel/недоставлено,
Git lock, отдельный loss-decision неполного ZIP. AInbox adapter контролируемый.

`recovery-browser.mjs` исполняет исходное меню Unknown → проверка с прелоадером →
адресное решение → defer/reload → архивное продолжение → история связанного результата,
без acknowledge/manual Git. Видимый Chrome maximized/viewport:null, узкое окно/125%,
отмена confirmation без POST, ошибки/геометрия. Screenshots и JSON сохраняются в
`artifacts/worktree-removal-queue/<uuid>/recovery-*`. UI host должен быть ранее собран
под общей блокировкой. Прогон не вызывает live AInbox/Telegram и не удаляет пользовательские копии.

После штатного обновления — **read-only** просмотр реального Unknown без запуска
даже сверки/AInbox публикации (все API writes блокируются, Git/запись очереди сравниваются):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command 'node tests/WorktreeRemovalQueueSmoke/installed-recovery.mjs'
```

`installed-recovery.mjs` выбирает существующую Unknown без начатой recovery и с реальной
строкой каталога. При отсутствии не создаёт искусственную поломку. Проверяет текущую
текущую версию1.7.1, наличие встроенной проверки вместо ручного acknowledge и заведомо
отклоняемой обычной постановки, wide/narrow/125%. Evidence:
`artifacts/worktree-removal-queue/installed-recovery/installed-recovery-*.png`, `result.json`.

`installed-missing.mjs --auto` — другой сценарий: только свободная недоступная копия
**без Unknown/активной операции**. Он намеренно останавливается, если такой копии нет;
не подменять этим отсутствие проверки интегрированного восстановления.

## Архивирование/удаление недоступной копии (git-worktrees1.5.0)

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/publish-plugins.ps1 -Output artifacts/plugins-development -Configuration Debug; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/WorktreeRemovalQueueSmoke -- --archive-removal-only --browser }'
```

Предварительно UI host должен быть собран обычным `npm.cmd run build:todo-graph`
под той же блокировкой, если менялись Angular sources. `--archive-removal-only`
без `--browser` проверяет native Git/ZIP/HTTP/реальный restart на собственных fixtures:
несохранённые/ignored/индекс с отличающейся staged версией, manifest/SHA256,
неполный архив при настоящем FileShare.None, невозможность создать ZIP,
адресный выбор/сбой публикации/потерянный ответ/dedup/отмена/отсрочка/возобновление,
stale source/nested Git/active guards, unsafe recovery и сохранение веток/заменённого адреса.
На Windows — junction с сохранением цели. `--installed` копирует опубликованный DLL
в собственную fixture, не выполняет удаления в пользовательских проектах.

`archive-browser.mjs` запускается runner-ом в видимом Chrome maximized без viewport:
меню → отмена подтверждения без POST → настоящий полный архив/удаление → неполнота/
адресный запрос → отмена loss-confirm без ответа → defer/reload/cancel, wide/narrow/125%.
Evidence/скриншоты: `artifacts/worktree-removal-queue/<uuid>/archive-*.png`, JSON рядом.
Транспорт `IInboxChoiceRequests` в этой fixture контролируемый и явно моделирует
публичный идемпотентный контракт AInbox, не PostgreSQL/Telegram или live service.
Никаких пользовательских запросов AInbox, ACL, ссылок на внешние пользовательские
папки и worktree эти тесты не меняют. Auto-retention проверяется отдельным `--retention-only`.

После полного update — read-only source menu в установленном приложении, все API
writes заблокированы, destructive confirm всегда отменяется, Git до/после совпадает:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command 'node tests/WorktreeRemovalQueueSmoke/installed-missing.mjs --auto'
```

`--auto` выбирает первую существующую недоступную дополнительную idle-копию без
активного намерения в очереди. При отсутствии не создаёт фальшивую поломку, а останавливается
с понятной причиной. Можно явно передать `<projectId> <absoluteDirectory>`.
Screenshot/JSON: `artifacts/worktree-removal-queue/installed-missing/`.

## Встроенный срок хранения архивов (git-worktrees1.4.0)

Первый settings-срез: форма в карточке пакета, реальный plugin-owned API/storage.
В1.4.0 это была подготовка. С1.5.0 архивирование/новое удаление включены отдельным режимом;
retention worker включён с1.7.0 и проверяется отдельным `--retention-only`.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command 'npm.cmd run build:todo-graph; if ($LASTEXITCODE -eq 0) { powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/publish-plugins.ps1 -Output artifacts/plugins-development -Configuration Debug; if ($LASTEXITCODE -eq 0) { node tests/PluginsPageSmoke/view-model.cjs; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/WorktreeRemovalQueueSmoke -- --archive-settings-only --browser } } }'
```

Реальные HTTP/файл/restart: default без записи, диапазон/целое/strict JSON, origin,
stale revision, сохранение и отказ при corruption без перезаписи. Git/очередь/receipts
не меняются. Собственная fixture содержит второй settings-пакет и project-owned пакет:
Chrome подтверждает выбор нужной формы и отсутствие global import проектного кода.
Сценарий `settings-browser.mjs`: видимый maximized Chrome без viewport, задержанное
чтение, ошибки/повторы чтения/import/save, сохранение черновика, конкурентная запись,
reload, wide/narrow/125%, шрифты/обрезания. Evidence сохраняется в новом
`artifacts/worktree-removal-queue/<uuid>/settings-*.png` и JSON рядом.

После штатного полного update — **только чтение** работающего приложения:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command 'node tests/WorktreeRemovalQueueSmoke/settings-browser.mjs --installed'
```

Все API writes блокируются; настройка до/после совпадает. Скриншоты и JSON:
`artifacts/worktree-removal-queue/installed-settings/`. `TODOGRAPH_URL` меняет адрес
(default `http://127.0.0.1:5207`); Playwright подключается как в остальных smoke.
Фактический pre-work SDK/сохранённый recovery context мастерской проверяет
`dotnet run --project tests/PluginWorkshopSmoke` под той же блокировкой.

## Существующий removal-сценарий

Все Git mutations происходят исключительно в новом `artifacts/worktree-removal-queue/<uuid>`.
Очередь и registry также fixture-local; пользовательские worktree не изменяются.
Production DLL загружается через настоящий PluginCatalog из отдельной копии пакета.

Из корня репозитория (Chrome видимый, maximized, viewport:null; далее проверка узкого окна):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command 'npm.cmd run build:todo-graph; if ($LASTEXITCODE -eq 0) { powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/publish-plugins.ps1 -Output artifacts/plugins-development -Configuration Debug; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/WorktreeRemovalQueueSmoke -- --browser } }'
```

Прогон содержит несколько настоящих restart, Git operations и Chrome; разрешите
ему до 7 минут, не ограничивайте всю цепочку двумя минутами. Результаты/скриншоты
сохраняются в том же fixture-каталоге. Playwright по умолчанию берётся из локального
approved каталога существующих UI проверок; `PLAYWRIGHT_MODULE` переопределяет путь.

Проверяется FIFO/одновременность, приём во время занятости Git, dedup/replay,
RequestId conflict, primary/foreign/origin/project boundaries, отмена ожидающего
и запрет отмены Running, restart Waiting/Running/Completed receipt, manual
acknowledgment без Git, сохранение пересозданного адреса, свежие dirty/ignored/
HEAD/locked/active/incarnation guards, project disable/re-enable, ветки/config,
Chrome admission/cancel/loading/error/reload/router navigation и wide/narrow/125%.

Native-фаза также создаёт 5200 ignored-файлов с полным выводом путей больше 4 МиБ:
очередь возвращает Failed с причиной ignored, прямой remove — HTTP 409 до mutation
receipt, содержимое/HEAD сохраняются. Лимит вывода Git не увеличивается. Для проверки
без браузера опустите `-- --browser` в команде выше; UI в этой регрессии не меняется.
Новый `IPluginWorktreePlanningAgent` зарегистрирован запрещающей заглушкой:
проверка удаления не обращается к ИИ и не тестирует ИИ-создание worktree.

Для повторения с **уже опубликованным** пакетом после штатного update:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command 'dotnet run --project tests/WorktreeRemovalQueueSmoke -- --installed'
```

`--installed` копирует пакет из `artifacts/todo-graph/plugins/git-worktrees`
в собственную fixture и проверяет его настоящими Git/HTTP. Рабочая очередь и
пользовательские проекты не меняются; это не попытка удалить реальный worktree.

`installed-state.ps1` — отдельная read-only проверка работающего API/UI, загрузки
плагина и сохранности конкретного исходного Unknown: параметры ProjectId, RequestId,
Directory, ExpectedHead, необязательные BaseUrl/Output. Запускать через invoke-verify.
Она выполняет только HTTP GET и git rev-parse; подтверждение/повтор удаления запрещены.

Регрессия явного `includeIgnored`: native `ignored-native-spike.ps1` подтверждает
удаление ignored обычным git worktree remove без force. Основной HTTP-прогон
проверяет default false/legacy receipt payload, true direct/queued/restart,
RequestId conflicts и replay после пересоздания, dirty/main/locked/active/HEAD
guards при true, удаление fixture с >4 МиБ ignored-путей и сохранность веток.
Видимый Chrome дополнительно проверяет снятый по умолчанию флажок, отмену confirm
без POST, адресное предупреждение без архива, request body, режим в очереди после
reload, сохранение типографики/переносов на wide/narrow/125% и настоящее удаление
**только собственных** fixture worktree. Эти проверки не удаляют пользовательский worktree.

Работающий экземпляр после обновления проверяется отдельно в видимом Chrome:
`node tests/WorktreeRemovalQueueSmoke/installed-option.mjs <projectId> <directory>`
через `invoke-verify.ps1`. Скрипт проверяет текущую версию1.7.1, флажок/предупреждение,
**всегда отменяет** native confirm и дополнительно блокирует любые API writes.
HEAD/ветка/index выбранного worktree должны остаться неизменными. Сохраняются
`artifacts/worktree-removal-queue/installed-option/result.json` и PNG.

Только моделирование аварийного места записи меняет JSON **своей fixture** при
остановленном host. Не объявлять это реальным kill/reboot ОС. Контроль активного
процесса — контролируемая реализация IPluginProjectContext; production guard уже
остаётся в неизменном host-адаптере. Новая queue admission receipt подтверждает
приём намерения, а не native deletion.

## Продолжение только браузерной фазы

После уже выполненных native/HTTP/restart проверок можно проверить Chrome на новой
собственной fixture без их повтора:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command 'dotnet run --project tests/WorktreeRemovalQueueSmoke -- --browser-only'
```

## Установленное приложение — только чтение

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command 'node tests/WorktreeRemovalQueueSmoke/installed-browser.mjs'
```

`installed-browser.mjs` требует реально загруженную версию git-worktrees1.7.1,
открывает очередь, проверяет reload/wide/narrow/125%, блокирует все API writes,
отклоняет native dialogs и сравнивает HEAD/index/refs/config/worktree-list до/после.
Также проверяет отделённый блок удаления/предупреждение на узком окне125%; checkbox
только включается и выключается, кнопка отправки не нажимается.
Он не устанавливает пакет, не ставит пользовательские worktree в очередь и не отменяет
чужие намерения. Реальное удаление/отмена доказываются только isolated сценарием.

## HTTP400 и блок меню

`http-error.mjs` проверяет форматирование пустого400, domain/ProblemDetails/validation
и прочих HTTP-отказов. Chrome `browser.mjs` перед положительным сценарием явно
моделирует пустой400, проверяет объяснение/выделенное предупреждение и неизменную
серверную очередь; затем проверяет успешную отправку с includeIgnored.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command 'node tests/WorktreeRemovalQueueSmoke/http-error.mjs; if ($LASTEXITCODE -eq 0) { node tests/WorktreeRemovalQueueSmoke/contract-probe.mjs }'
```

`contract-probe.mjs` фиксирует реально загруженную версию и сравнивает контракт
с/без includeIgnored. Он отправляет **только RequestId.Empty**, который не может
быть принят в очередь, и проверяет полную неизменность очереди. Это отрицательная
проверка binding/валидации, не отправка пользовательского worktree на удаление.

## Отсутствующая папка — отдельная очистка регистрации

`dotnet run --project tests/WorktreeRemovalQueueSmoke -- --missing-only` проверяет
настоящие API/очередь/Git: явный `cleanupMissing:true`, архив HEAD/index/gitdir,
сохранность перемещённых файлов и веток, replay/отмена, main/locked/staged/Git-operation/
unreferenced detached HEAD guards и появление папки/изменение индекса после admission.
`--missing-browser` запускает отдельный сценарий видимого Chrome с реальным API/Git:
`tests/WorktreeRemovalQueueSmoke/missing-browser.mjs`, wide/narrow/125%, отмена confirm,
отдельная кнопка, отсутствие includeIgnored, locked refusal и результат с архивом.
Обе команды выполнять через invoke-verify; UI/DLL сначала собрать как в основной команде.

В меню отсутствующей копии — «Убрать регистрацию». Это не `prune`, не force, не
удаление ветки. Для перенесённой копии сначала нужен `git worktree repair`.
Backend отличает not-found от access denied/недоступного или сетевого диска, запрещает
reparse, индекс с изменениями, незавершённые Git-операции и изменившуюся регистрацию.
Перед targeted native remove повторяет проверки и сохраняет ZIP служебных метаданных
в `<common>/todograph-plugin-receipts/git-worktrees/<projectIdN>/registration-backups/<requestIdN>.zip`.
Архив ограничен4096entries/64МиБ; partial archive не разрешает очистку.
`RemovalQueueItem.cleanupMissing` фиксирует режим; `archivePath` отображается в истории
как локальный путь, а не ссылка скачивания. Неизвестный исход автоматически не повторяется.
Безопасность не обещает изоляции от враждебной гонки внешнего Git/FS-процесса.

Установленный UI для выбранной отсутствующей регистрации проверяет
`node tests/WorktreeRemovalQueueSmoke/installed-missing.mjs <projectId> <directory>`
через invoke-verify. Только GET, все API writes блокируются; настоящий confirm
отклоняется. Проверяются версия1.7.1, отдельное действие/нет includeIgnored,
wide/narrow и неизменность refs/config/inventory. Если папка существует, но Git
недоступен, проверяется disabled removal с объяснением; missing action/confirm
не ожидаются и содержимое не меняется. Скриншоты и result.json:
`artifacts/worktree-removal-queue/installed-missing/`. Реальная очистка не выполняется.
