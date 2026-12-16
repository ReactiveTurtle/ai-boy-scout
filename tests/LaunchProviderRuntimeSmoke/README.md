# Provider → managed runtime proof

## Atomic root restart admission — ITR-059

Under `invoke-verify.ps1`, run `powershell.exe -NoProfile -File
tests/LaunchProviderRuntimeSmoke/run-restart-root-admission.ps1 -ApplicationPackage
<verified-managed-application-launch-package>`. The package is a prepared test input,
not an installed catalog; the runner builds only the owned provider fixture into a
fresh output. Actual production application policy, HTTP, SQLite, linked Git worktree
and owned native process check idle freeze, refusal of new projects/profile writes,
pending dispatch/callback, live process and original Unknown journal. Release restores
admission without replay. Unknown is preserved, not forcibly completed for cleanup.
No real ServiceManagement launch/build/Stop, production data or AInbox delivery.

## Addressed abandoned launch recovery — source ITR-051

Установленный read-only entry-point проверяется отдельным сохраняемым сценарием
(никаких Check/reply/Start/Stop):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command 'node tests/LaunchProviderRuntimeSmoke/recovery-installed.mjs artifacts/recovery-installed-<новый-уникальный-output>'
```

Он требует application-launch1.3.5 + неизменный SM owner1.0.7.2, открывает оригинальный
Unknown nginx34756 в maximized visible Chrome/viewport:null, проверяет доступность
адресной сверки, геометрию/типографику и Enter/Escape/focus. Все записи блокируются
перед сетью. Это proof установленного GET/UI, не реального close/human consent.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command 'pwsh -NoProfile -File tests/LaunchProviderRuntimeSmoke/run-addressed-recovery.ps1 -ProviderSourceDirectory "C:/projects/service-management/.todograph/plugins/service-management-launch"'
```

Runner prepares a fresh project package, own command-only evidence fixture and proof
binary. Actual private read/SQLite/HTTP AInbox client verifies original UUID/intent/
history preservation, previous-schema upgrade, current-owned/stale refusal before
evidence/Inbox, intervening revision CAS, changed/disabled owner, lost publish/reply,
defer/cancel, shared one-active/zero-wait budget, cached Unknown release and restart.
Actual SM DLL proof uses only an owned process and Docker-reader fixture: live generation,
held lease, missing manifest, wrong profile and Docker error refuse closure; six private
generations collect. No real ServiceManagement Start/Stop/build or AInbox decisions.

The runner also opens visible maximized Google Chrome with `viewport:null`, using
`recovery-chrome.mjs` against the real recovery API and local AInbox HTTP fixture.
Prompt-before-delivery, defer/recheck/close and no native command posts are asserted.
Evidence/screenshots: `artifacts/addressed-launch-recovery/<UUID>/chrome/`;
legacy DLL evidence: `artifacts/legacy-launch-evidence/<UUID>/result.json`.
The test-owned status projection is explicitly a fixture, not proof of deployed SM status.
Recovery UI regression also reloads the completed fixture with no saved browser intent,
reopens the panel and requires the original completed DecisionId without another POST.
This covers both generic and project elements; a fresh idle status must not hide durable
recovery history. Before the UI1.3.6 correction, the installed completed-history probe
reproduced the missing read while the journal remained intact. The UI1.3.7 regression
also reopens completed history with a controlled unavailable-worktree presentation
context, preserving the original DecisionId without exposing close or sending another
command; no real directory is removed or renamed for this case.

For the existing generic popover, build only its UI into a **fresh** output through
`node scripts/build-plugin-ui.mjs <output> --package src/Plugins/Optional/ApplicationLaunch`
inside invoke-verify; then run `dotnet run --project tests/LaunchProviderRuntimeSmoke
-c Release -- --addressed-recovery <prepared-command-fixture> <output>/application-launch
tg-application-launch-summary` in the same protected command. The project element is
`tg-service-management-launch-summary`. UI builds do not create an installable backend
baseline and never authorize installation. The known good full fixture/package paths
are recorded in ITR-051; do not substitute installed data as the original package.

Source/fixture PASS does not prove a safe first host restart or close real claims.
Production migration, bootstrap maintenance/drain, installation and live addressed
human decisions require their separate supported checks and authorization.

### Bootstrap maintenance — ITR-052

`--maintenance-boundary` использует actual project-settings HTTP/SQLite и прежний
private managed provider/engine с собственным coordinator: project disable не
останавливает pending callback или выданный process handle; новый callback запрещён,
исходные flags/profile/binding восстанавливаются. Только own fixture получает exact
Stop для cleanup; реальный updater обязан отказать при таком активном состоянии.
Для old package inputs — `APPLICATION_LAUNCH_UI_PACKAGE` и
`LAUNCH_RUNTIME_PROVIDER_PACKAGE`, как в прежних worktree runtime checks.

`restart-updater.ps1` под invoke-verify проверяет PS5.1 wiring existing native admission:
exact pair/version/UUID/session, Prepare до Stop, lost reply → Status, addressed Cancel,
elevation/update re-entry и синтаксис. Native CLI в этой проверке mocked; сам CurrentUserOnly
pipe/live-handle/drain проверяется existing `IsolatedPluginRuntimeSmoke --restart-admission`.
`prepare-recovery-ui.ps1 -Original <clean-original> -Output <fresh> [-OldVersion ... -NewVersion ...]` только готовит UI-only пакет
с byte-identical backend/licenses и прежними exports/dependencies/UI slots, не устанавливает.
`bootstrap-response-shape.ps1 -BootstrapScript <trusted-task-workflow.ps1>` отдельно
проверяет его GetJson на top-level arrays0/1/2 с mocked HTTP, без запуска workflow.
Он принимает явный script input, а не требует наличия task-local `.agent-work` в clone.

## Command-only catalog/selection — ITR-048

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command 'pwsh -NoProfile -File tests/LaunchProviderRuntimeSmoke/run-command-catalog.ps1'
```

Actual private command-only DLL + caller SDK, own SQLite/Git/project/profile. No root
or private imported engine, no managed process handle. Existing catalog and selector
bind the same row; ownership/disabled preserve binding; legacy Start/component routes
refuse before a new instance/attempt. Declared SDK command uses original UUID and
mandatory host admission; six owner generations collect. Sixteen malformed manifests
are refused by actual data-only host parser and PS installer validators. Preparation
stages only an owned fixture; it does NOT install it. Changed mode metadata is refused
by scoped compatibility and directed to host update, not silent hot replacement.
No real SM processes/builds/Stop or production data. This does not verify installed UI.
Evidence: `artifacts/command-launch-catalog-binaries/<UUID>/proof-<UUID>/result.json`.
Metadata-only rerun: `command-catalog-metadata.ps1 -Cases '<proof>/cases' -OwnerPackage '<binary-root>/owner'`
inside invoke-verify; no repeat of the already-successful native proof is needed for
documentation/metadata-only changes.

## Actual protected removal — ITR-046

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command 'pwsh -NoProfile -File tests/LaunchProviderRuntimeSmoke/run-guarded-removal.ps1'
```

Own actual git-worktrees private DLL/HTTP/enqueue/worker + real API policy/SQLite/Git
and private guard fixture. Normal/permanent/archive/missing own-worktree execution,
one host-owned repository lease/project gate, selected guard before first pin,
read-only original receipt after deletion, disabled during acquisition refusal,
held cleanup blocks consumer publication, durable missing owner after restart.
Mode-specific incarnation/HEAD/absence/journal checks remain real plugin code.
Guard markers/locks stay OUTSIDE deletion targets. Only owned fixtures are removed;
no real ServiceManagement launch/build/Stop, production DB, actual AInbox decision
or installation. ProcessRun start races and real canonical adapter are not this proof.
Evidence: `artifacts/guarded-worktree-removal/<UUID>/result.json`.

## Durable owner guard binding — ITR-043

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command 'pwsh -NoProfile -File tests/LaunchProviderRuntimeSmoke/run-durable-worktree-guard.ps1'
```

Два собственных CommandFixture output (owner с guard export и caller без него),
actual private HTTP/SDK/host admission/SQLite и linked native Git fixture. Upgrade
старой binding row, default отказ старого admission, trigger-induced pin-write
failure до permissive callback, post-effect409 с прежним RequestId, durable pin и
deterministic stale rebind CAS race через тестовый DbCommandInterceptor (без production
hooks), restart/disabled/missing export/package, owner swap/root mismatch/corrupt pair.
Изменения БД — только собственная fixture. Ни настоящие SM ресурсы, ни production
migration, ни worktree/ветки/ZIP deletions не выполняются. Guard Enter при Start не
вызывается: здесь pin/dispatch, lifetime/export проверяется отдельным ITR-042.
Результат: `artifacts/durable-worktree-guard/<UUID>/result.json`.

## Обязательный host guard публичной команды — ITR-038

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command 'pwsh -NoProfile -File tests/LaunchProviderRuntimeSmoke/run-command-boundary.ps1'
```

Runner публикует только собственную fixture DLL в новый output и выполняет
`--public-command-admission <fixture>`. Проверяемая граница: actual installed-caller
SDK/private HTTP/host ticket/реальный ApplicationCommandAdmission, собственные SQLite
и native Git linked worktree. Намеренно permissive callback пишет только fixture
счётчик; отказ обязан происходить до него. Нет настоящих SM/app native processes.

Проверяются missing capability/direct HTTP/profile/binding/main/unregistered/
archived context/shared repo lock, удержанный handler и OnCompleted, cancellation
после эффекта, явный409 после callback exception без потери RequestId, освобождение
project/repo scopes и6collections private target generations. Old Unknown остаётся
неизменным. Не проверяет длинную native activity после ACK/restart/удаление, UI или
установку. Результат: `artifacts/public-command-admission/<UUID>/result.json`.
Unchanged fixture можно повторно использовать без publish через тот же mode;
успешная сборка не является доказательством всех runtime ветвей.

## Короткий host admission независимой команды — ITR-037

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command 'dotnet run --project tests/LaunchProviderRuntimeSmoke -- --command-admission; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/LaunchProviderRuntimeSmoke -- --component-journal }'
```

Собственные SQLite/profile fixtures без native callbacks: короткий project scope
не становится running Instance/receipt, блокирует смену profile/binding и второй
dispatch; другой проект проходит независимо. До32проектов, явный отказ переполнения,
stale/cancelled request не остаётся занятым, dispose идемпотентен. Старый Unknown
отклоняет допуск и после создания другого runtime, UUID/history сохраняются.
Результат: `artifacts/short-command-admission/<UUID>/result.json`.

Это host-internal шов, не готовый SDK/import/HTTP guard. Его нельзя выдавать
плагинам как добровольно освобождаемое разрешение: scope будет держать обязательный
host dispatcher вокруг ограниченного вызова. Actual plugin command callback,
координация удаления через общий repository mutation lease, native activity после
ACK/restart, UI и installed cutover ещё не проверены/не подключены. Этот mode не
запускает SM, Git mutations/удаления или AInbox и не устанавливает код.

## Четыре точки / row-tags / popover —1.3.2 / ITR-012/013

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command '$env:PLAYWRIGHT_MODULE="C:/Users/denis.aktuganov/AppData/Local/npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs"; node tests/LaunchProviderRuntimeSmoke/dots-installed.mjs artifacts/launch-compact-card/dots-repeat-<unique> --fixtures'
```

Новый output обязателен. Visible maximized Chrome/viewport:null с ранее разрешённым
--disable-gpu; ни numeric viewport, ни resize, ни device/narrow emulation.
Сначала live metadata5entries/4dots+infrastructure, настоящий popover и геометрия
всех карточек до/после. Проверяется порядок, native title с именем/статусом,
Tab/Space/Escape/focus restore, содержимое меню и clipping/положение в окне.
Native title проверяется как атрибут/доступное имя, не выдаётся за custom UI-002
tooltip screenshot. Закрытое состояние не содержит «Сервисы2/4»/«Проверено».
Popover/предупреждения в той же owner UI; GitWorktrees не меняется.

`--fixtures`: явно маркированные browser-only process states, Starting vs queue,
reduced-motion (без изменения viewport), delay/last-good/error/retry, fake rebuild
transport ДО сети/двойной Enter/исходный UUID/Unknown fence/read-only check и outside
click. Все прочие mutations блокируются перед сетью. Native SM Start/Stop/build,
закрытие старых попыток и изменение Git/ZIP/AInbox не выполняются. В конце fixture
снимается, final-dots-live/final-popover-live/final-closed-live — настоящий UI.

Pure state regressions: `indicator-state.test.mjs` вместе с прежними summary/
observations/component/action suites; actual bundled controller — one-launch-summary.
Manifest bound/snapshot/default tests: `dotnet run --project tests/PluginCommandsSmoke
-- --launch-presentation-only` через invoke-verify. Только этот mode не исполняет
plugin callbacks и не требует командных fixtures; он не доказывает runtime запуск.
Operational wiring подтверждается отдельно live GET/установленным metadata-only
provider, отсутствующий компонент никогда не считается остановленным.
Полный1.3.0 proof: artifacts/launch-compact-card/dots-verified-8a3c91-r2/ —
49unit/controller + host manifest tests PASS, all states/guards/read-only retry,
one-popover на разных реальных строках, cleanup после unmount и actual worktree
toolbar.22карточки не сдвигаются,28px индикатор в строке tags. UI checked/PNG
просмотрены, native commands0.1.3.1 добавляет только MIT license files/notice;
prepare-dot-licenses.ps1 проверяет неизменность всех JS/backend файлов.
1.3.2 сохраняет MIT тексты и добавляет только видимый1px контур clickable группы.
Runner проверяет его computed style вместе с неизменной28px геометрией.
Карточка выбирается по точному `data-tree`, не по упоминанию ветки внутри других
controls. Первой навигации выделено60s; при ошибке result.json сохраняет bounded
networkFailures/navigationResponses и failureState (если каталог уже загружен).
Это диагностика runner, не автоматический повтор/сброс продукта или native команды.
Финальная installed1.3.2 PASS: `artifacts/launch-compact-card/dots-contours-verified-8a3c91-r3/`.
`final-closed-live.png`/`final-popover-live.png` — реальные данные после снятия
fixtures, открыты/оценены/показаны. Assert1px border, measured28px,22карточки без
сдвига; all-states/Unknown fence/keyboard/lifecycle/toolbar PASS; errors/writes=[],
nativeCommands=false. Предыдущие contour r1 (dot wait) и r2 (navigation20s) сохраняют
свои FAIL; причины не доказаны, повторная выкладка пакета не выполнялась.

## Компактная панель с явной проверкой —1.2.23 / ITR-011

Только application-launch, без изменений карточки git-worktrees/host.
Сервисы/кнопки и исключительные статусы на одной строке; нет обычного NotStarted
label. У Unknown — «Проверить» вместо недоступного Start. Проверка только GET,
не сбрасывает попытку и не обещает восстановления runtime; выводит результат/причину.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command '$env:PLAYWRIGHT_MODULE="C:/Users/denis.aktuganov/AppData/Local/npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs"; node tests/LaunchProviderRuntimeSmoke/compact-card-installed.mjs artifacts/launch-compact-card/panel-repeat-<unique> --compact-panel --fixtures'
```

Перед запуском выберите новый output. Chrome visible/maximized/viewport:null,
разрешённый --disable-gpu; ни numeric viewport, ни resize, ни narrow проверки.
Сначала real view/измерение высоты относительно прежних60.19px, затем явно
маркированные browser-only delayed/error/Unknown/read-only check/recovery/build
fixtures. Double Enter у проверки — один management GET, unchanged Unknown не
разрешает Start, failed read сохраняет блокировку/last-good; успешное восстановление
приходит только из подтверждённого GET fixture. Native запуск/сборка не исполняются.
В финале возвращается real screen и сохраняется отдельно final-launch-panel-live.png.
Без `--fixtures` — только настоящее чтение/визуальный результат, без клика commands.
Unit/controller: one-launch-summary.mjs покрывает GET-only/single-flight check,
Unknown/ошибку/подтверждённое восстановление/late scope и отсутствие stopped markup.
Финальная1.2.23 PASS: artifacts/launch-compact-card/panel-verified-8a3c91-r2/.
Панель39.19px вместо60.19px,14px текст,5сервисов/один ряд; реальный PNG панели —
final-launch-panel-live.png, полный экран — final-compact-launch-live.png.
PNG обычного/исключительных состояний просмотрены. Tab/Enter у «Проверить»,
delayed/error/Unknown fence/подтверждённое восстановление и build fixtures PASS;
45unit + actual bundled renderer/controller PASS. Настоящие SM команды/native
build/runtime recovery не выполнялись, не являются частью этого UI proof.

## Только запуск/остановка + Web build —1.2.21 / ITR-009

Новый пользовательский путь заменяет journal dialog из ITR-007: на карточке только
Start/exact Stop, у Web — объявленный rebuild action. Короткий status/result,
подробный учёт/UUID/reconcile без дополнительного окна и технических панелей.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command '$env:PLAYWRIGHT_MODULE="C:/Users/denis.aktuganov/AppData/Local/npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs"; node tests/LaunchProviderRuntimeSmoke/compact-card-installed.mjs artifacts/launch-compact-card/simple-repeat-<unique> --launch-build-only'
```

Visible Google Chrome/maximized/viewport:null с разрешённым в этой задаче --disable-gpu,
без numeric viewport/narrow. Сначала настоящее UI/keyboard focus без command submit.
`--fixtures` добавляет явно маркированные browser-only delayed/error/Unknown states
и fake Web build transport, перехваченный ДО сети: Enter, один исходный UUID/contract,
duplicate guard, queued/running/Unknown/terminal results, доступность соседнего API.
Отправка fake action не достигает TodoGraph и не запускает сборку/SM/процесс.
Все остальные POST блокируются. В конце восстанавливается настоящий экран/PNG.
Это proof UI/controller routing, не native build или HTTP-ready приложения.

Unit/controller: прежние summary/observations/component suites, плюс
`action-commands.test.mjs` (active/Unknown fence, bounded sequential reconciliation)
и `one-launch-summary.mjs` (нет dialog, declared rebuild, action endpoint не Start).
Состояние установки/артефакты и границы — unified-service-management-launch/ITR-009.
Финальный1.2.21 PASS: artifacts/launch-compact-card/launch-build-only-verified-8a3c91-r1/.
PNG просмотрены/показаны,45unit и actual renderer/controller PASS. Подтверждены
network-isolated fake rebuild Enter/UUID/duplicate guard/все5phase states и возврат
к real final view; нет настоящих Start/Stop/build. Status spans в1строку,
controls14px,5сервисов в одном ряду, без journal/technical notes.

## Компактная карточка без вкладки — source1.2.18 / ITR-007

Source/пакет1.2.17 опубликованы полным updater после адресного исправления native
Utility prerequisite (ITR-008). Статус actual Chrome/evidence — ITR-007.
Следующая UI-only1.2.18 исправляет перенос длинного Unknown/check и повтор ошибки;
её публикация совместима через scoped updater, backend и contributions прежние.
Installed runner требует1.2.18 и выбирает подтверждённый живой worktree из owner GET,
а не восстанавливает прежний фиксированный объект ради проверки.
Финальный installed+fixtures PASS: artifacts/launch-compact-card/verified-8a3c91-r1/;
реальный dialog/focus PASS также в installed-8a3c91-r3. PNG просмотрены/показаны,
errors=[]/writes=[]/realMutations=false. Реальные Start/Stop/build не выполнялись.
Guard подготовки сохраняет clean original backend и разрешает только UI и удаление
worktree.tab. Простой scoped update отклонит этот contribution change.

После штатной полной публикации:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command '$env:PLAYWRIGHT_MODULE="C:/Users/denis.aktuganov/AppData/Local/npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs"; node tests/LaunchProviderRuntimeSmoke/compact-card-installed.mjs artifacts/launch-compact-card/installed-<unique>'
```

Видимый Google Chrome/maximized/viewport:null, --disable-gpu (разрешён пользователем
в текущей задаче). Только реальное окно ОС, без numeric viewport/resize/narrow.
Проверяет реальную карточку, время справа, доступ к журналу, Enter/Escape/focus,
unmount child, отсутствие вкладки и открытие worktree по старому URL.
Все mutation GET-only guard блокирует до сети; сервисы SM не запускаются.
Дополнительный `--fixtures` проверяет явно помеченные client-only задержку/ошибку/
last-good/time, локальный retry и Unknown; затем возвращает настоящий экран.
PNG/result.json сохраняются в выбранном новом output. Скрипт не устанавливает код.

Actual bundled renderer/controller регрессия — прежний one-launch-summary.mjs,
дополненный dialog lifecycle, отсутствием старой ссылки, legacy и service errors.
Полный native Start/Stop этим UI-срезом не проверяется и не менялся.

## Одна строка запуска —1.2.16 / ITR-006

Текущий компактный UI не рисует отдельную секцию источников. Один начальный
индикатор, независимо готовые приложения, единый alert чтений/GET retry и диапазон
последних успешных времён. Полная вкладка сохраняет сведения об источниках.
Read controllers, API, Start/exact Stop/admission не меняются.

Адресные pure + actual bundled renderer/controller проверки (не visual proof):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'node --test tests/LaunchProviderRuntimeSmoke/summary-reads.test.mjs tests/LaunchProviderRuntimeSmoke/compact-summary.test.mjs tests/LaunchProviderRuntimeSmoke/observations.test.mjs tests/LaunchProviderRuntimeSmoke/component-commands.test.mjs tests/LaunchProviderRuntimeSmoke/summary-state.test.mjs; if ($LASTEXITCODE -eq 0) { node tests/LaunchProviderRuntimeSmoke/one-launch-summary.mjs }'
```

Read-only installed visible Google Chrome, реальное развёрнутое окно ОС и
viewport:null, без числовых размеров и изменения размеров окна; свои
screenshots/result.json в новом output, API writes запрещены:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command '$env:PROJECT_CONTENT_CHROME_MODE=''normal''; $env:PLAYWRIGHT_MODULE=''C:/Users/denis.aktuganov/AppData/Local/npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs''; node tests/LaunchProviderRuntimeSmoke/one-launch-summary-installed.mjs artifacts/launch-one-row/repeat-<новый-id>'
```

Проверяет installed1.2.16 и реальную строку без source-секции, один initial loader/
read-alert, timestamps, отсутствие overflow и control fonts>=14px. Не запускает SM,
не отвечает на старые обращения. Ошибку Chrome не маскирует fallback/увеличением
таймаутов. Узкий экран не входит в текущую проверку по прямому указанию пользователя.
Ошибочные состояния проверены targeted renderer/controller, не этим installed runner.
Статус установки/проверок: `.agent-work/tasks/unified-service-management-launch/ITR-006-one-launch-summary.md`.

## Удаление обращений запуска —10.12.2026

Действующий host больше не имеет launch setup/decision/recovery requests/replies.
Соответствующие старые сценарии ниже — история, не действующие инструкции API.
Текущий operational entry: `--no-launch-requests` (тот же worktree/native/restart
fixture), `--components-runtime`, `--actions-decision-race` теперь проверяет zero
requests/replies при ошибке и задержанной записи. Не запускает настоящий SM.
Перед запуском задать свежий `APPLICATION_LAUNCH_UI_PACKAGE` и isolated fixture
`LAUNCH_RUNTIME_PROVIDER_PACKAGE`; все сборки/прогоны — через invoke-verify.
Старые recovery HTTP проверки удалены вместе с заменённой функциональностью.
Unknown, UUID/намерение, ownership/disabled и fencing сохраняются, retired endpoints404.

## Исторический компактный UI1.2.11 — ITR-011

Готовый immutable output: `artifacts/worktree-launch-status/compact-strip-candidate-2`.
42unit/build PASS. Все три actual fixture Chrome suite PASS; это **не installed** и
не реальные бизнес-приложения SM. В0write summary fixture только чтение; combined/
Actions Start/Stop касаются своих tiny Node процессов/IPC. Нужен прежний verify wrapper.

Повтор с готовыми пакетами из корня:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command '& ./tests/LaunchProviderRuntimeSmoke/run-summary.ps1 -PackageOutput artifacts/worktree-launch-status/compact-strip-candidate-2 -Replay -ChromeMode playwright -DisableGpu'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command '& ./tests/LaunchProviderRuntimeSmoke/run-summary.ps1 -PackageOutput artifacts/worktree-launch-status/compact-strip-candidate-2 -Replay -ObservationPackage artifacts/worktree-launch-status/library-adapter-candidate-3 -ChromeMode playwright -DisableGpu'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command '& ./tests/LaunchProviderRuntimeSmoke/run-summary.ps1 -PackageOutput artifacts/worktree-launch-status/compact-strip-candidate-2 -Replay -Actions -ChromeMode playwright -DisableGpu'
```

Финальные evidence:
- readonly: `artifacts/worktree-application-launch/ui-306bfa3ec5194f90926b16b724941e4e/summary-browser/`;
-5own SM manifests/IPC + legacy/native: `ui-397de32e777c4c2ba85580c6a4fba058/observations-browser/`;
- actions/lost ACK: `ui-40fa76869d6a4916b625bdf0da9acd46/summary-actions-browser/`.
Обычная низкая полоса,14px controls, visible keyboard focus/navigation без reload,
локальные loaders/last-good/error/retry, source403/empty/Unknown, native exact Stop,
lost ACK original UUID/no replay, addressed human replies проверены. Снимки wide/
narrow просмотрены, не просто сохранены;5apps normal running — compact-managed-running.png.
Source1.2.11 и adapter1.0.8 не устанавливались; install требует отдельного согласия.
Прошедший этот режим не доказывает окончательного исправления intermittent Chrome.
При Unknown без управляемого handle action теперь «Решить», не неактивный Stop;
предыдущие тестовые ожидания пары Start/Stop заменены проверкой одного применимого
действия, без ослабления host admission/receipt assertions.

## Фоновые наблюдения и inline controls (ITR-008, source1.2.10)

Подготовленный output: `artifacts/worktree-launch-status/ui-observations-candidate-1`.
Source1.2.10 не установлен.33pure unit tests PASS; сборка пакетов PASS. Следующие
сохраняемые browser-сценарии тогда не дали полного PASS; позднее все прошли на1.2.11,
см. текущий раздел выше. Точный исторический прогресс — `.agent-work/tasks/worktree-launch-status/ITR-008-ui-observations-and-managed-state.md`.

Из корня, со своим SessionId:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command '& ./tests/LaunchProviderRuntimeSmoke/run-summary.ps1 -PackageOutput artifacts/worktree-launch-status/ui-observations-candidate-1 -Replay -ObservationPackage artifacts/worktree-launch-status/library-adapter-candidate-3 -ChromeMode normal'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command '& ./tests/LaunchProviderRuntimeSmoke/run-summary.ps1 -PackageOutput artifacts/worktree-launch-status/ui-observations-candidate-1 -Replay -Actions -ChromeMode normal'
```

Для fresh build уберите `-Replay` и выберите новый output. `-ObservationPackage`
подключает уже проверенный адаптер только к собственному private host; проектный
ownership записывается только в disposable copy. Нейтральный SM reader читает5собственных
schema1 manifest/IPC; бизнес-приложения SM/Docker не запускаются. Legacy controls
проверяются на tiny Node fixture, не настоящих SM/API/БД.

`observations-browser.mjs`: real discovery/API, held management GET в обоих slots,
manifest lock/invalid/recovery, controlled HTTP503/last-good/time/local retry, actual
project disable403/re-enable, empty source + managed Running/exact Stop/Unknown,
wide/narrow. Retry изолирован от automatic polling на коротком шаге, затем reload
восстанавливает обычный lifecycle. `summary-actions-browser.mjs`: исходные UUID,
lost ACK/reload/no replay, общий intent, exact Stop и addressed decisions. Host gate
может отказать второму Start, пока callback первого удерживается; тест не обходит его.

По умолчанию `ChromeMode=playwright`. `-ChromeMode normal` явно использует существующий
`tests/ProjectContentSmoke/chrome.mjs`: ordinary visible Chrome, свежий собственный
профиль, loopback CDP, реальное maximized окно/viewport:null. Это не автоматический
fallback и не headless/другой браузер. На04.12.2026 observed capture timeout повторился
в обоих режимах: не считать переключение исправлением BSR-000508. Повторять полный
прогон только после следующего адресного диагностического решения, не повышать timeout
и не пропускать screenshot ради PASS. Proof outputs: `ui-<UUID>/observations-browser/`
и `summary-actions-browser/`; failures сохраняются отдельно и не заменяют result.json.

### Явная диагностика software rendering (ITR-009)

Сохраняемый probe: `tests/LaunchProviderRuntimeSmoke/chrome-software-probe.mjs`.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'node tests/LaunchProviderRuntimeSmoke/chrome-software-probe.mjs'
```

Ordinary visible Chrome/fresh profile/--disable-gpu,2s/5frames, trusted click,
viewport+full-page PNG10s. No fallback/headless/system settings changes. Для combined
и Actions entry есть явный `-DisableGpu` вместе с `-ChromeMode normal`, default false.
Режим фиксируется в combined result/failure JSON и Actions result.

Первый software probe **не прошёл**: connectOverCDP Timeout30000 после ws connected,
ещё до frames/capture. Software rendering подтверждён отдельным native SystemInfo;
Browser.getVersion/Target.getTargets/SystemInfo отвечают быстро, root cause handshake
не установлен. Evidence: `artifacts/worktree-launch-status/chrome-software-98021a69-28fc-41fe-a061-251e918a201a/`.
ITR-008 combined/Actions не повторялись после этого отказа. BSR-000511: current shared
helper может оставить re-executed owned browser при attach failure; в этом запуске он
адресно закрыт. Не повторять probe/launch слепо: сначала проверить владение endpoint
и убрать только собственный failed browser поддержанным адресным путём. Shared helper
не исправлялся этим диагностическим срезом. Следующий шаг — отдельно согласованный
trace Playwright handshake, не увеличение timeout или raw-CDP замена UI regression.

Синтаксис4browser/probe JS, parser run-summary.ps1 и9observation unit проверяются без
браузера отдельным entry (последний запуск PASS):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command '& ./tests/LaunchProviderRuntimeSmoke/check-observation-client.ps1'
```

## Независимый статус в списке и worktree (source1.2.9)

Из корня, новый output (готовые пакеты не перезаписываются):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command '& ./tests/LaunchProviderRuntimeSmoke/run-summary.ps1 -PackageOutput artifacts/worktree-launch-status/manual-new'
```

Entry собирает candidate application-launch, fixture provider и текущий каталог
git-worktrees. Собственный host/Git/SQLite, настоящие catalog/GET/slots, Google
Chrome visible/start-maximized/viewport:null, затем узкое настоящее окно. Задержка
только launch GET не мешает списку/поиску/открытию; last-good/error/retry, main
unsupported, переход из списка, toolbar вне вкладки, keyboard/focus/navigation
без reload, scope/late response и14px. Start/Stop и UI API mutations запрещены.
Это не реальный ServiceManagement, установка пакетов или published operational proof.

По умолчанию используется существующий Playwright из npm cache; если отсутствует,
явно задайте `PLAYWRIGHT_MODULE` путём к своей установке, без автоматического restore.
Evidence: `artifacts/worktree-application-launch/ui-<UUID>/summary-browser/`.
Для повтора без подготовки пакетов задайте `APPLICATION_LAUNCH_UI_PACKAGE`,
`LAUNCH_RUNTIME_PROVIDER_PACKAGE`, `WORKTREE_CATALOG_PACKAGE`, `PLAYWRIGHT_MODULE`
и под invoke-verify выполните `dotnet run --project tests/LaunchProviderRuntimeSmoke -- --summary-browser`.
Либо используйте тот же `run-summary.ps1 -PackageOutput <готовый-output> -Replay`:
immutable пакеты не перезаписываются. Проверенный candidate этой задачи —
`artifacts/worktree-launch-status/candidate-3`.

После штатной публикации проверка **установленного** приложения:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command '$env:PLAYWRIGHT_MODULE=''C:/Users/denis.aktuganov/AppData/Local/npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs''; node tests/LaunchProviderRuntimeSmoke/summary-installed.mjs artifacts/worktree-launch-status/installed-manual-new'
```

Требует установленный application-launch1.2.9 той же проектной принадлежности;
сравнивает все5именованных chips с настоящим GET. Только чтение, без Start/Stop.
Наличие команды не означает, что installed-прогон уже выполнен; статус в task record.
Короткий повтор из корня (entry сам получает verify lock и выбирает новый output):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/LaunchProviderRuntimeSmoke/run-summary-installed.ps1
```

Агент передаёт собственный `-SessionId`; другой существующий Playwright — через
`-PlaywrightModule`. Installed read-only check не открывает старую вкладку «Запуск»,
поскольку её прежний workflow намеренно публикует решения для Unknown attempts.
Точный href проверяется; настоящий click/alias/keyboard transition — в actual fixture.
Installed-2 PASS: `artifacts/worktree-launch-status/installed-2/result.json`;
1920/544px,5native состояний, errors/writes=[], main services не запускались.

## Временные кнопки подтверждения остановки в диалоге (ITR-063)

Пользователь выбрал операторский backend-путь для двух конкретных stopped attempts,
не новый UI и не постоянную auto-release policy. После настоящего адресного human
«Остановлен — закрыть учёт» оператор передаёт исходные поля recovery и
`decision=confirm-stopped` в существующий `/recovery/complete`. Новое основание
`application-stopped` сохраняется AInbox; исходный ответ/вопрос не переписывается.
Host проверяет technical evidence снова до CAS, audit оставляет external effects
unverified, а старое pending/answered обращение отменяет только после commit.

Под invoke-verify и прежними package env overrides:
`dotnet run --project tests/LaunchProviderRuntimeSmoke -- --stopped-recovery`
и `--stopped-recovery-answered`. Собственный host/HTTP/SQLite/Git, не Chrome/real SM:
pending и old short reply, stale/foreign/revision/disable, AInbox deny/lost reply,
evidence race, scope-specific read, journal CAS once, preserved old reply and0callbacks.
Прежний `--recovery` проверяет совместимость старого полного addressed consent.

Операторский helper `complete-stopped-attempts.mjs --capture|--complete|--read <NEW-evidence>`
допускается только для двух прямо подтверждённых здесь попыток и под deployment→verify.
Перед POST пишет immutable intent, lost ACK требует того же read, не нового UUID.
Повторный complete терминального stopped receipt может синхронизировать только
статусы AInbox; read не отвечает/не закрывает. Результат содержит original и stopped
request IDs. Нельзя применять helper для других попыток или без human confirmation.
Проверка готового installed profile без native Start/Stop: сохраняемый
`installed-independent-ready.mjs <NEW-evidence>` под теми же wrappers, visible
maximized Chrome/viewport:null, затем настоящее узкое окно.

## Build-only component actions (ITR-056–060)

Под одной `invoke-verify.ps1` блокировкой соберите application-launch1.2.6 в новый
output и fixture provider (`dotnet publish tests/LaunchProviderRuntimeSmoke/FixturePlugin`
в отдельный новый output). Передайте `APPLICATION_LAUNCH_UI_PACKAGE` и
`LAUNCH_RUNTIME_PROVIDER_PACKAGE`, не переписывая сохранённые release directories.
Текущий подготовленный engine: `artifacts/launch-actions-check-b-20261126-c7a46e/application-launch`;
provider fixture: `artifacts/launch-actions-check-a-20261126-c7a46e/provider`.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<unique-session-id>' -Command '$env:APPLICATION_LAUNCH_UI_PACKAGE="artifacts/launch-actions-check-b-20261126-c7a46e/application-launch"; $env:LAUNCH_RUNTIME_PROVIDER_PACKAGE="artifacts/launch-actions-check-a-20261126-c7a46e/provider"; dotnet run --project tests/LaunchProviderRuntimeSmoke -- --actions-browser'
```

Сохраняемый сценарий: `tests/LaunchProviderRuntimeSmoke/actions-browser.mjs`.
Видимый максимизированный Google Chrome, viewport:null, затем настоящее узкое окно;
5карточек, keyboard rebuild при живом UI, независимый sibling Start, progress,
failure/explicit retry, lost ACK/reload, cancel, background error, inline Unknown/
AInbox defer и14/16px. Evidence — `ui-<UUID>/actions-browser/`, без настоящего SM.

Другие mode той же fixture: `--actions-runtime` (реальные HTTP/SQLite/native Jobs,
write-ahead INSERT refusal503, exact UUID/duplicate/stale/target Start fences,
unchanged5PID/HTTP, exit0/nonzero/cancel-after-disable/Unknown) и `--actions-recovery`
(старый незавершённый action восстанавливается без callback и не закрывается launch check).
Unit: `node --test tests/LaunchProviderRuntimeSmoke/action-commands.test.mjs` под wrapper.

Production package-script proof использует source provider1.0.4 и реальные BuildStand/
RunUIBuild: `dotnet run --project tests/LaunchProviderContractSmoke -- --component-runner
<engine> <SM-provider-package>`. Отдельный Git repo содержит три tiny API, UI и Docker
nginx; build.count1→2 при valid cache, прежние PID/ports/manifests/container и HTTP.
Это не бизнес-E2E ServiceManagement, не его benchmark и не установка.

Общий SDK/action HTTP требует compatible host update. Локальная публикация завершена:
после явного решения человека original Prepared operation1f8ca7e1... восстановлен
вAbandoned; host и пакеты1.2.6/1.0.4 штатно обновлены. Installed byte/data/recovery/
Chrome proof — `artifacts/launch-actions-installed-20261126-c7a46e` и
`artifacts/launch-actions-installed-chrome-20261126-c7a46e`. Independent профиль
ещё не применён, original136471 pending. Не повторять прежние Update/CAS/answer.
Вторая сохранённая old попытка worktree34756 адресована request153440; у неё своё
согласие. `installed-actions.mjs` сохраняет/сверяет обе rows, не закрывает их.
Action-specific Unknown recovery пока не поддержан; intent/AInbox сохраняются,
launch-manifest не является доказательством build-эффектов. Контракт —
`docs/application-component-actions.md`, статус/решение — task ITR-059/060.

## Ссылки и single locked build (ITR-048/049)

Unit replay через invoke-verify: `node --test tests/LaunchProviderRuntimeSmoke/links.test.mjs`.
Actual Chrome replay: APPLICATION_LAUNCH_UI_PACKAGE=
`artifacts/launch-links-release-20261126-c7a46e/application-launch`, затем
`dotnet run --project tests/LaunchProviderRuntimeSmoke -- --components-browser`.
Сохраняемый сценарий — `tests/LaunchProviderRuntimeSmoke/components-browser.mjs`.
Проверяет actual-port localhost/Swagger/alias, явное открытие своего Swagger в новой
вкладке и исчезновение ссылок после Stop; production SM не запускает.
Последний Chrome PASS: `artifacts/worktree-application-launch/ui-51c76b46a5de4a38920a5ce7bb0a9008/browser/`.

Первый native PASS20f69c... подтвердил production runner links/single locked build/
NU1004; финальный release native4b191b... FAILED на replacement nginx executable
до завершающего lock probe. См. task ITR-050: отказ не скрывать повтором.
Release1.2.5 не установлен, новый candidate завершающей цепочкой не подготовлен.

Последующее исправление ITR-051: project provider1.0.3 использует kernel image вместо
MainModule; final native9ffdf6071feb44189b1b32460c06cf1d PASS с Docker cleanup/links/
NU1004. Новый candidate independent-links-fast-20261126-c7a46e подготовлен, не применён.
Source/installed rollout разделены; состояние установки — task ITR-052.

## Адресное восстановление (ITR-044)

Под общей `invoke-verify.ps1` блокировкой и после подготовки actual engine/provider
fixture packages: `dotnet run --project tests/LaunchProviderRuntimeSmoke -- --recovery`
проверяет HTTP/SQLite/Git/restart, неизменный callback count, scope/revision/evidence,
AInbox failure/lost reply, fresh evidence после remote read, terminal receipt/no-replay.
`--recovery-browser` использует visible maximized Chrome и настоящее plugin UI/host;
отдельный fixture journal воспроизводит потерю старого runtime без реального SM.
Сценарий: preview до публикации → тот же адрес после reload → local AInbox agree →
Start всё ещё blocked → явное завершение →0native callbacks/0task/process.
Сохраняемый replay — `recovery-browser.mjs`; evidence `ui-<id>/recovery-browser/`.

Managed project runner отдельно: `dotnet run --project tests/LaunchProviderContractSmoke -- --component-runner <engine-package> <SM-provider-package>`.
Он использует actual project provider/engine/isolated/Windows Job, production
PowerShell runner/build/manifest/nginx helper, но собственные маленькие API/UI приложения
в собственном Git repo (не бизнес-сервис SM). Проверяются independent lifetime,
кэш/private run copies, legacy/duplicate fence, unchanged neighbor и owner watchdog.
Оба пути не устанавливают пакеты и не дают агенту разрешения отвечать за человека.

Installed preservation/check: `installed-components.mjs --capture <NEW-evidence> <prepared-root>`
и `--check` через deployment→verify wrappers. Capture сверяет original1.2.1/1.0.1,
profiles/panel/preferences/binding/ownership и полный old journal read-only.
Check требует exact1.2.2/1.0.2 bytes и сохраняет Chrome wide/narrow; profile пока прежний,
old unknown не изменяется. Это не CAS нового профиля и не реальный Start.

Фактический rollout26.11: host и1.2.2/1.0.2 обновлены штатно, installed preservation/UI
PASS — `artifacts/launch-ready-installed-20261126-c7a46e/`.
Read-only project recovery и публикация адресного вопроса —
`artifacts/launch-installed-recovery-20261126-c7a46e/`; AInbox136471 pending, real
attempt4ff36298... не завершён. Агент не отвечает agree вместо человека.

Повторная **только проверка** установленного recovery в видимом Chrome, без ответа/
complete/Start (новый output, чтобы не затирать старые артефакты):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-update.ps1 -SessionId launch-attempt-journal-20261125-c7a46e -Command 'node tests/LaunchProviderRuntimeSmoke/installed-recovery.mjs --preview artifacts/launch-recovery-readonly-repeat-20261126-c7a46e'
```

Не повторять CAS/Update после потери ответа; исходные scoped operation UUID сохранены
в `artifacts/launch-release-20261126-c7a46e/rollout-plan.json`. После человеческого
согласия и завершения old intent helper `apply-independent-profile.mjs --apply
<original-recovery-evidence> <NEW-output>` проверит original terminal receipt и
выполнит supported profile CAS без native Start. Сейчас он намеренно не запускался.

### UI-иерархия восстановления (ITR-046)

Package1.2.3 (уточнение локальных подписей1.2.4) меняет только UI: lossless metadata grid/последствия/evidence/consent,
явная иерархия отправки→согласия→complete, номер обращения/оба времени и открытая
история. Unknown host text остаётся полным plain-text. Backend/API/permissions не
меняются, уже отправленный AInbox136471 не заменяется.

Unit replay (под `invoke-verify.ps1`):
`node --test tests/LaunchProviderRuntimeSmoke/recovery-presentation.test.mjs`.
Actual Chrome replay: задайте `APPLICATION_LAUNCH_UI_PACKAGE` равным
`artifacts/launch-recovery-ui-final-package-20261126-c7a46e/application-launch` и выполните
`dotnet run --project tests/LaunchProviderRuntimeSmoke -- --recovery-browser` в одной
защищённой команде. Он проверяет delayed loader/read error/reload/consent/complete,
phase primary actions,14/16px и narrow125% без native callbacks.
Evidence: `artifacts/worktree-application-launch/ui-52ef4234400c4684a7e6b8c953206433/recovery-browser/`.

Preservation before/after scoped UI update:
`installed-recovery-ui.mjs --before|--after <evidence> <previous-package> <new-package> <original-recovery-evidence>`
через deployment→verify. Сверяет package bytes, profile/panel/settings/binding/owner,
project attempts/соседние версии, читает тот же исходный request. Никаких ответов,
complete/Start/profile CAS. Реальное consent не заменяется fixture ответом.

Read-only installed Chrome replay уже существующего обращения (пока оно открыто):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-update.ps1 -SessionId launch-attempt-journal-20261125-c7a46e -Command 'node tests/LaunchProviderRuntimeSmoke/installed-recovery.mjs --read artifacts/launch-recovery-ui-repeat-20261126-c7a46e artifacts/launch-installed-recovery-20261126-c7a46e'
```

Используйте новый output для следующего повтора. `--read` восстанавливает сохранённые
plan/request IDs, перечитывает их, снимает wide/narrow, проверяет grid/consent/fonts/
keyboard focus и запрещает answer/complete/Start. При изменившемся fingerprint не
создаёт новый request и не переносит старое согласие. Это не разрешение агенту на agree.

Итоговая installed1.2.4 проверка PASS:
`artifacts/launch-recovery-ui-final-installed-20261126-c7a46e/` (данные/package bytes)
и `artifacts/launch-recovery-ui-final-proof-20261126-c7a46e/` (current original136471,
visible Chrome wide/narrow,16/14px,visible keyboard focus,0errors/overflow).
Финальный screenshot `recovery-wide.png` в последнем каталоге; он просмотрен и
принят Telegram(message2358). Read136471 остаётся pending; complete/profile/Start
не исполнялись. Следующий rollout original — чистый пакет1.2.4 в
`artifacts/launch-recovery-ui-final-package-20261126-c7a46e/application-launch`.

## Независимые компоненты (ITR-038–040)

Подготовьте engine/provider тем же способом, что для progress ниже. В одной
`invoke-verify.ps1` цепочке доступны:

```powershell
node --test tests/LaunchProviderRuntimeSmoke/component-commands.test.mjs tests/LaunchProviderRuntimeSmoke/progress.test.mjs
dotnet run --project tests/LaunchProviderRuntimeSmoke -- --component-contract
dotnet run --project tests/LaunchProviderRuntimeSmoke -- --component-journal
dotnet run --project tests/LaunchProviderRuntimeSmoke -- --components-runtime
dotnet run --project tests/LaunchProviderRuntimeSmoke -- --components-browser
```

Каждый следующий шаг запускайте только при успехе предыдущего. Не запускайте команды
выше напрямую, без общего wrapper и собственного стабильного SessionId.
`--component-journal` использует уже существующую EF migration, не генерирует её заново.
`--components-runtime` — native/API, **без браузера**. Проверяет suspended Start,
независимого соседа, медленный Dispose/быстрый GET, exact/stale/concurrent Stop,
PID/HTTP preservation, UUID receipt/replay, disable, Unknown и addressed decisions.
`--components-browser` загружает настоящий UI-пакет и запускает видимый максимизированный
Chrome (`viewport:null`); отдельные немедленные кнопки, соседний Start во время ожидания,
навигация/вывод шага, ошибка фонового чтения, lost Stop/reload, inline AInbox и узкое окно.
Это owned AInbox fixture, не проверка настоящей доставки. Не запускает SM/Docker,
не обновляет приложение и не меняет пользовательский профиль/стенд.

Точный сохраняемый браузерный сценарий: `tests/LaunchProviderRuntimeSmoke/components-browser.mjs`.
Повтор всего browser proof из корня:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<unique-session-id>' -Command '& ./src/Plugins/Optional/ApplicationLaunch/build.ps1 -Configuration Debug -Output artifacts/application-launch-progress-20261126-c7a46e; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet publish tests/LaunchProviderRuntimeSmoke/FixturePlugin/LaunchProviderRuntime.Plugin.csproj -c Debug -o artifacts/launch-runtime-packages-c7a46e/provider; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/LaunchProviderRuntimeSmoke -- --components-browser }'
```

Нужны уже собранные host UI assets `artifacts/todo-graph/wwwroot`. Evidence нового
прогона — `artifacts/worktree-application-launch/ui-<UUID>/browser/`, включая
`result.json`, PNG wide/narrow и child stdout/stderr в родительском каталоге.

## Actual script progress (ITR-036)

From the repository root, under a single verification lock:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<unique-session-id>' -Command 'node --test tests/LaunchProviderRuntimeSmoke/progress.test.mjs; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; & ./src/Plugins/Optional/ApplicationLaunch/build.ps1 -Configuration Debug -Output artifacts/application-launch-progress-20261126-c7a46e; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet publish tests/LaunchProviderRuntimeSmoke/FixturePlugin/LaunchProviderRuntime.Plugin.csproj -c Debug -o artifacts/launch-runtime-packages-c7a46e/provider; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/LaunchProviderRuntimeSmoke -- --progress-browser }'
```

The owned fixture sends `TG_APPLICATION_PROGRESS` through **actual native process
stdout and production snapshots**, not substituted API responses or direct writes
into the widget. Visible maximized Chrome checks a deliberately held port step,
navigation during it, next step, reported readiness/real HTTP204, and process failure
overriding older readiness; wide/narrow screenshots and zero task/process/one callback.
Pure tests cover malformed/oversized/unknown/out-of-order records and terminal state.
The informational event never authorizes Start/replay or replaces host HTTP checks.
This is not a real SM startup, deployment, speed benchmark or independent nginx.
The user's running ServiceManagement instance is never stopped by this proof.

Run from the repository root under the shared verification lock:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<unique-session-id>' -Command 'dotnet publish src/Plugins/Optional/ApplicationLaunch/ApplicationLaunch.Plugin.csproj -c Debug -o artifacts/launch-runtime-packages-c7a46e/engine; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet publish tests/LaunchProviderRuntimeSmoke/FixturePlugin/LaunchProviderRuntime.Plugin.csproj -c Debug -o artifacts/launch-runtime-packages-c7a46e/provider; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet run --project tests/LaunchProviderRuntimeSmoke'
```

The fixture loads **two actual published DLLs** in its own host, uses migrated SQLite,
real isolated Git repositories/linked worktrees, Windows Jobs and a real Node HTTP server.
It calls the production task/preset/status/Stop/readiness endpoints. It never installs
packages, changes production bindings, starts ServiceManagement, kills foreign processes
or sends real notifications. The AInbox contract is an explicitly owned idempotent fixture,
not proof of delivery to the live AInbox/Telegram service.

Evidence is retained under `artifacts/launch-provider-runtime/<unique-id>/`.

## Worktree без ProjectTask (ITR-029)

После подготовки тех же двух fixture DLL выполните под `invoke-verify.ps1`:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<unique-session-id>' -Command '$ErrorActionPreference = "Continue"; dotnet run --project tests/LaunchProviderRuntimeSmoke -- --worktree'
```

`WorktreeRuntimeChecks` создаёт собственный migrated SQLite/project/registered linked
Git worktree **без задачи/процесса**. Проверяет production GET/POST worktree routes,
no-side-effects preview, no legacy fallback, свежие binding/profile/composition,
origin/main/unregistered path, явное enrollment только RepositoryWorkspace,
pending idempotency, настоящий owned Job/TCP/HTTP и exact-instance Stop. Добавляет
один свой legacy task alias только после доказанного zero-task запуска и проверяет
обе стороны task/workspace directory admission и наблюдение/Stop старого владельца.
Затем архивирует alias и проверяет независимость workspace, disabled dependency,
addressed AInbox wait, Unknown/Stop/reconstructed host без повторного callback.
Профиль/scripts должны совпасть byte-for-byte; это не SM/browser/live consent.
Evidence: `artifacts/worktree-application-launch/<id>/result.json`.

Guide regression: `dotnet run --project tests/WorkspaceProcessSmoke` через ту же
блокировку проверяет **фактически переданные** initial/continuation/restore prompts
рабочего процесса: новый worktree URL, binding/profile fields, exact instance Stop,
no-task/no-replay/permission restrictions. Она не разрешает запустить приложение
потому, что процесс разработки уже запущен.

В ITR-031 тот же `--worktree` проверяет структурированное `decision` и независимость
GET от задержанной публикации AInbox. Owned `DecisionInbox` реализует существующие
text-request/replies contracts: exact preview/payload, attempt/path/phase/request
scope, defer/reject/cancel, внешний ответ, fresh authority после remote read,
503/403/Undelivered, lost reply acknowledgement и адресный GET после restart.
Ни один ответ не снимает Unknown и не повторяет callback. Это не live AInbox delivery.

Coverage:

- one instance registry and durable reservation before the callback;
- rejected reservation INSERT after successful reads: HTTP503, no callback/phantom claim,
  explicit retry after storage repair; a commit with a lost receipt is never replayed;
- repeated pending Start and profile/preset/composition/binding fences;
- another project's native start while one provider callback is suspended;
- actual owned HTTP readiness and Stop after the provider is disabled;
- unavailable/transitive dependency refusal before an unchecked provider callback;
- immutable addressed wait, text answer not treated as permission, transport failure;
- explicit cancellation of a known pre-dispatch reservation, then a fresh authorized Start;
- partial callback failure cleans earlier handles but keeps the uncertain call admitted;
- caller request cancellation and Stop/Dispose during a cancellation-ignoring callback;
- late native handles, wrong returned ownership, best-effort cleanup after Dispose throws;
- existing port-stop ownership registry and retirement after natural exit;
- host reconstruction preserves uncertain intent without replay/fabricated live ownership.

The fixture's marker files exist only inside its own worktrees and are not a project
launch configuration. The provider intentionally omits voluntary host guards, so a pass
cannot be attributed solely to the DLL checking itself.

Not a claim of a complete user-facing migration: selector/binding UI and an operation to
reconcile/authorize replay of unknown effects are not implemented here. An AInbox text
answer is never used as a generic approval or force-retry command. Production use still
requires explicit package installation/binding and a separately approved limited scenario.

Other regressions (use an **absolute** scratch directory for the legacy native test):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<unique-session-id>' -Command 'dotnet run --project tests/TaskApplicationSmoke -- D:/Projects/boy-scout/artifacts/launch-provider-runtime/legacy-repeat; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet run --project tests/StageAutomationSmoke; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/ModuleArchitectureSmoke }'
```

StageAutomationSmoke checks the actual initial and continuation prompts for provider
pending/unknown/cleanup/AInbox-delivery constraints, not just the source constant.

## Installed read-only proof

Capture before the standard full update, then check afterward under lifecycle → verify locks:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-update.ps1 -SessionId '<unique-session-id>' -Command 'node tests/LaunchProviderRuntimeSmoke/installed.mjs --capture artifacts/launch-provider-runtime/installed-repeat'
# Standard update, no opt-in package installation:
npm.cmd run update:todo-graph -- -SessionId '<unique-session-id>'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-update.ps1 -SessionId '<unique-session-id>' -Command 'node tests/LaunchProviderRuntimeSmoke/installed.mjs --check artifacts/launch-provider-runtime/installed-repeat; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet run --project tests/LaunchAttemptJournalSmoke -- --installed-schema artifacts/launch-provider-runtime/installed-repeat; if ($LASTEXITCODE -eq 0) { node tests/ProjectPluginsSmoke/settings-browser.mjs --installed artifacts/launch-provider-runtime/installed-repeat/browser }'
```

The capture/check wrappers do not publish/restart. Saved profiles/panels/task status,
configured preferences, installed package IDs and ownership must compare exactly. Package
version metadata is release data and differences are explicitly saved as `catalogVersionChanges`;
no saved preference/owner exception is inferred from a changed version. Effective availability
is release-dependent and is checked against the current live catalog by the browser scenario,
not claimed historically unchanged by this saved-data comparison. Agent discovery
instructions are checked against the newly delivered capability, not forced to remain old.
Both launch packages must remain absent and active managed applications block the capture.
The schema check opens SQLite read-only and verifies the installed Module/Infrastructure DLLs.
Chrome runs visibly, initially maximized with `viewport: null`; its existing settings scenario
does not claim a bound-provider UI launch was tested. No real plugin switches are pressed.

### Installed worktree preview (ITR-029, read-only)

After the standard host update, run under lifecycle → build/test locks:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-update.ps1 -SessionId '<unique-session-id>' -Command 'node tests/LaunchProviderRuntimeSmoke/installed-worktree.mjs <project-id> <absolute-registered-linked-worktree> <new-evidence-directory>'
```

Checks the actual Release DLL identity and two production GETs, binding revision,
no commands/script paths or fabricated task DTO, and unchanged SQLite counts for
tasks/workspaces/processes/attempts. It requires the current unbound state and never
installs/enables/binds/starts/stops. No browser or real bound launch is claimed.

## Package update proof (only after explicit consent)

### Connecting a real project provider

`installed-provider.mjs --capture <new-evidence-dir> <project-id>` retains a separate
before for installing the prepared service-management-launch1.0.0 alongside the
unchanged application-launch1.2.0. `--bind` is **a real configuration write**, only
after the user's explicit instruction: it uses the standard selection PUT/CAS0 and
saves the intent before writing; lost acknowledgements are read, never replayed.
Do not run it as an incidental smoke check. Provider installation uses the standard
installer with an explicit project ID, not a direct file copy or DB write.

`--check` is read-only: verifies exact provider DLL, preserved engine/profile/panel/
task metadata/preferences/counts, selector1, real worktree GET and visible Chrome.
It selects a component only in an isolated browser draft to prove the Start button
becomes available, but **never presses Start**. No ProjectTask/process/stand is
created; runtime/SM HTTP readiness is not claimed. All modes require lifecycle →
verification locks and separate fresh baselines, never overwriting older evidence.

Installed provider/binding/Start-enabled proof ITR-034 passed. Read-only repeat from
the repository root (visible Chrome; never runs `--bind` or presses Start):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-update.ps1 -SessionId 'sm-launch-ready-manual-20261126' -Command 'node tests/LaunchProviderRuntimeSmoke/installed-provider.mjs --check artifacts/worktree-application-launch/provider-ready-20261126-c7a46e 37db93da-0111-4b8f-ba22-db7b003d91bb'
```

Agents use their own stable SessionId. This expects the retained versions/counts;
after a separately authorized real launch or unrelated changes, retain the historical
evidence and agree a new baseline rather than overwriting it. Screenshots are
`provider-ready-20261126-c7a46e/ready-wide.png` and `ready-narrow.png` under
`artifacts/worktree-application-launch/`; `result.json` retains the actual worktree URL.

Read-only repeat for the explicitly installed1.2.0 from this session, from the repository root:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-update.ps1 -SessionId 'launch-ui-recheck-20261126-local' -Command 'node tests/LaunchProviderRuntimeSmoke/installed-ui.mjs --after artifacts/worktree-application-launch/installed-ui-20261126-c7a46e artifacts/application-launch-1.2.0-verified-20261126-c7a46e'
```

This checks, never installs/starts/stops. It expects the retained baseline/candidate
and1.2.0; a later approved package or real binding change requires a separate new
baseline, never overwriting this before. Agent executions must pass their own stable
SessionId instead of the manual example. The same script retains new screenshots;
do not re-upload them using the already sent RequestIds.

Verify package-script SDK and legacy native guards against the same new prepared
package, not only its UI path:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<unique-session-id>' -Command 'dotnet run --project tests/ApplicationLaunchPluginSmoke -- --package artifacts/application-launch-ui-package-c7a46e/application-launch'
```

`installed-ui.mjs --before <new-evidence-dir> <immutable-new-package>` and `--after`
under `invoke-update.ps1` preserve a separate baseline and permit only the explicitly
approved application-launch1.1→1.2 package metadata delta. They never install anything.
After the standard updater, after checks all managed file hashes, unchanged ownership,
profiles/panel/preferences/binding and real worktree-tab Chrome wide/narrow without
API writes or SM Start. Never overwrite an old before file.

## Worktree plugin UI (ITR-032, isolated only)

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<unique-session-id>' -Command '$ErrorActionPreference = "Continue"; & ./src/Plugins/Optional/ApplicationLaunch/build.ps1 -Configuration Debug; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; $env:PLAYWRIGHT_MODULE = "C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs"; dotnet run --project tests/LaunchProviderRuntimeSmoke -- --worktree-browser'
```

Use the existing prepared provider fixture in `artifacts/launch-runtime-packages-c7a46e/provider`;
the UI package is built separately, not installed into production. The fixture loads
the actual1.2.0 DLL/manifest/bundle into a fresh host and renders the **existing Angular
worktree.tab slot** using the published host static assets. It disables background model
workers; no sessions, ProjectTasks or development process runs are created. `/fixture/*`
is owned test-only control, not a product API. Native coordinator/HTTP204, component
dependencies, exact Stop, loss/reload, independent AInbox question/read/reply and reduced-motion
loading/background refresh are exercised in visible maximized Google Chrome with
`viewport:null`, then a genuinely resized narrow window. Screenshots/results are retained
under `artifacts/worktree-application-launch/ui-<id>/browser/`.

This does not update/enable the installed engine1.1.0, select a real binding, launch
ServiceManagement or prove live AInbox delivery. Prepared package1.2.0 requires an
explicit separately scoped package update after verification. UI source changes do
not authorize copying it over the working DLL/manifest/bundle.
