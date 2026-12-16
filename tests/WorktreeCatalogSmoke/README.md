# Каталог worktree: регрессия и профиль загрузки

## Общая проверка принадлежности — SDK, ITR-030

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command 'dotnet run --project tests/WorktreeCatalogSmoke -- --membership'
```

Собственные локальные Git fixtures: dirty/Unicode/spaces, detached, main, missing,
foreign/nested, изменённые .git/commondir/backlink и oversized metadata, восстановление,
сохранность index/config/пользовательских файлов. Девять одинаковых наблюдателей делят
один native read: Git TRACE2 проверяет ровно3общие команды, без status/diff/fetch.
Controlled lease singleton limiter задерживает работу для проверки общей очереди16,
явного overflow, отмены читателя и shutdown; данные членства по-прежнему даёт настоящий
Git/файловые метаданные. Evidence: `artifacts/worktree-membership/<UUID>/result.json`.
Без настоящих SM-команд, удаления пользовательских Git-ресурсов или установки пакета.
Это SDK proof, не проверка скорости установленных индикаторов или интеграции observer.

## Чип изменённых файлов и копирование ветки —2.3.6 / ITR-025/026

Статический контурный attention-chip с `edit_note`, «1 файл»/«2 файла»/«5 файлов»
сразу после названия ветки. Прежнего длинного badge в row-tags нет. Смысл и
неизвестное число объясняет UI-002 при hover/focus; это не переход/кнопка.
Состояния/filters/rank/conflicts и все команды прежние. SDK/host не изменены.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command '$env:PLAYWRIGHT_MODULE="C:/Users/denis.aktuganov/AppData/Local/npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs"; node tests/WorktreeCatalogSmoke/changed-files-chip-installed.mjs artifacts/worktree-changed-files/repeat-<unique> --copy --fixtures'
```

Новый output обязателен. Visible maximized Chrome/viewport:null с ранее разрешённым
--disable-gpu; ни resize/числовой viewport, ни узкий экран. Выбирается настоящий
dirty Ready worktree (предпочтительно1файл), Git/файлы для теста не меняются.
Live placement справа от ветки,14px/контур1px, tooltip hover/keyboard проверяются
до fixtures. `--fixtures` — маркированные browser-only1/2/5/11/21, unknown count,
clean/Unavailable/conflicts/last-good error и длинная ветка; затем настоящий экран.
Все POST/прочие записи блокируются до сети. Нет SM/Git/ZIP/AInbox mutations.
`--before` сохраняет старый2.3.4 UI до обновления. Unit: `node --test
tests/WorktreeCatalogSmoke/changed-files-chip.test.mjs` через тот же invoke-verify.
`--copy` ожидает2.3.6: маленькая native button справа от ветки, Enter/Space/
видимый focus и запись ТОЧНОГО имени реальной ветки через настоящий Clipboard API
Chrome; после запуска clipboard содержит это имя. При проверке чтения возвращается
только boolean совпадения, содержимое постороннего clipboard не логируется.
Проверяется отсутствие копирования ветки в меню при сохранении пути/хеша.
Client-only fixtures различают None/Missing и detached (без кнопки); ни одна из
этих меток не заявляет merge status. Старый before2.3.4 и proof2.3.5 сохраняются.

## Компактное продолжение после сбоя (archive lifecycle ITR-015)

`recovery-popup-installed.mjs` — адресный read-only сценарий для installed2.2.6:
реальный Unknown flexible-price34760 → компактная кнопка → попап → default-off
флажок → локальное включение/выключение → закрытие без решения. Затем только
помеченная клиентская GET-подстановка Running для малого прелоадера. Реальные
удаления, AInbox ответы и запуск приложений запрещены. Chrome maximized/viewport:null.
Команды повторения и native recovery suite — `tests/WorktreeArchiveCommandSmoke/README.md`.
`paused-archive-state.mjs` и `recovery-choice-state.mjs` проверяют actual renderer/
методы с doubles; они не заменяют реальный screenshot и native Git lifecycle.

## Папка и регистрация Git (ITR-018)

git-worktrees2.0.19 различает read-only missingConfirmed и неподтверждённую
недоступность. Регистрация удаляется прежним cleanupMissing, не permanent.
application-launch1.2.14 убирает общее предположение о продолжающихся процессах,
но сохраняет точное управление при реальных известных процессах/командах.
Оба алерта используют UI-001 из `docs/ui-patterns.md`, без локальной копии стандарта.

Read-only реальный capture (всегда новый output; никаких удалений/Start/Stop):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command '$env:PROJECT_CONTENT_CHROME_MODE=''normal''; node tests/WorktreeCatalogSmoke/capture-worktree-path.mjs artifacts/worktree-path/capture-repeat-<new-id>'
```

Controlled browser-only path/registration/queue/process fixture, installed assets:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command '$env:PROJECT_CONTENT_CHROME_MODE=''normal''; node tests/WorktreeCatalogSmoke/missing-registration-browser.mjs artifacts/worktree-path/browser-repeat-<new-id>'
```

Сценарий проверяет missing/inaccessible/legacy/lock, registration-only диалог,
появление папки до подтверждения, cleanupMissing без permanent в перехваченном POST,
локальный повтор проверки и сохранность exact Stop. Реальная очередь не меняется.
Видимый Google Chrome, maximized/viewport:null и отдельный narrow560px сценарий.
Первый renderer обнаружил скрытый нулевой-width контейнер (исправлен19), затем
screenshot/ordinary Chrome capture были заблокированы. В ITR-019 пользователь
отдельно согласовал --disable-gpu: static/installed capture и весь controlled UI
сценарий **PASS19** в этом режиме. Evidence: artifacts/worktree-path/browser-software-8a3c91-r1.
Wide/narrow/dialog PNG просмотрены. Hardware-accelerated Chrome не объявлен
исправленным; прежний real PNG17 не использован как доказательство19.

После публикации существующий изолированный backend сценарий against clean19 прошёл:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command '$env:WORKTREE_REMOVAL_TEST_PACKAGE=''artifacts/worktree-path/release-worktrees-8a3c91-r2/git-worktrees''; dotnet run --project tests/WorktreeRemovalQueueSmoke/WorktreeRemovalQueueSmoke.csproj -- --missing-only --nested-layout'
```

PASS: registration-only cleanup/replay, ZIP метаданных, moved files/ветки и main/
locked/staged/Git-operation/detached/reappeared/index-change/cancellation guards.
Evidence: artifacts/worktree-removal-queue/d4856a21856b4401928a44cc576a08a5.
Работает только со своим scratch Git repo, не удаляет пользовательские worktree.

ITR-019: для диагностики пользователь отдельно разрешил `--disable-gpu` только у
нового одноразового visible Chrome. Это explicit opt-in, не автоматический fallback,
не изменение Windows/личного браузера и не доказательство hardware-accelerated UI.
Флаг поддерживают capture-worktree-path.mjs, missing-registration-browser.mjs и
screenshot-protocol-probe.mjs; default остаётся прежним.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command '$env:PROJECT_CONTENT_CHROME_MODE=''normal''; node tests/WorktreeCatalogSmoke/missing-registration-browser.mjs artifacts/worktree-path/browser-software-repeat-<new-id> --disable-gpu'
```

## Эталон общего алерта UI-001 (ITR-017, git-worktrees2.0.16)

Компонент библиотеки плагинов `tg-alert` поставляется через `todograph:ui/sdk.mjs`.
Канонический контракт и правило предварительного согласования отклонений —
`docs/ui-patterns.md`. Первый потребитель — общая ошибка размеров.

Сначала сборка/штатное обновление и настоящий screenshot; затем адресная проверка:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command 'node tests/WorktreeCatalogSmoke/alert.mjs artifacts/worktree-alert/repeat-<new-id>'
```

Visible Google Chrome, start-maximized/viewport:null; отдельный narrow560px сценарий.
Сначала реальный installed экран, затем только browser-only подстановка sizes GET и
удерживаемого refresh ACK. Проверяет стандарт16/16/14px, заголовок/причину/last-good,
отсутствие ложного сохранения до первого замера, роли тонов, keyboard/retry duplicate
guard, сохранность ввода/времени, failure/recovery и переносы. Реальные API writes
не отправляются. Результаты/PASS28 и PNG — `artifacts/worktree-alert/verified-8a3c91-r1`.
Просмотрены wide/narrow screenshots; actual storage failure/refresh и screen reader
не проверены, исходный backend не исправлялся. Input-source check owner_rules не
заменяет фактическую live-сессию мастерской. После fixture снят новый real final PNG.

## Текущая компоновка и screenshot-first цикл (2.0.14)

Последний запрос пользователя заменяет one-line требования ниже: `ветка (папка-worktree)`,
справа естественно широкие переносимые теги, размер отдельным badge с последним успешным
server observedAt и кнопкой адресного пересчёта. Полоса запуска — строкой ниже.
Старый one-line сценарий с nowrap/прокруткой — исторический, не актуальный layout-контракт.

Пользователь явно выбрал актуальный полный backend с постоянным удалением, адресный
size refresh и цикл без предварительных тестов. Выполняются только необходимые
сборка/штатный updater и затем реальный screenshot. Ни test suites, ни smoke/API suites,
ни profile/concurrency/failure/restart проверки2.0.13/14 не запускались.

Сохранённый read-only захват установленного UI без тестовой подмены:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command '$env:PROJECT_CONTENT_CHROME_MODE=''normal''; node tests/WorktreeCatalogSmoke/capture-row-tags.mjs artifacts/worktree-row-tags/capture-repeat-<new-id>'
```

Ordinary visible Google Chrome, maximized/viewport:null. Открывает installed ServiceManagement
list, не нажимает управляющие кнопки, блокирует API writes. Full window content и первая
реальная строка сохраняются в PNG; screenshot не объявляет backend/реальный refresh
или удаление протестированными. Захват13 успешно получен и просмотрен; саморевью выявило
недостаток ширины summary, исправленный UI-only14. Финальный PNG указан в ITR-014.

## Остановленное удаление: одно действие повтора (ITR-021)

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command 'node tests/WorktreeCatalogSmoke/stopped-removal-state.mjs; if ($LASTEXITCODE -eq 0) { node tests/WorktreeRemovalQueueSmoke/permanent-presentation.mjs }'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command '$env:PROJECT_CONTENT_CHROME_MODE=''normal''; node tests/WorktreeCatalogSmoke/stopped-removal-browser.mjs artifacts/stopped-removal-repeat-<new-id> artifacts/removal-button-7b6f20/stopped-ui-r2/git-worktrees'
```

UI candidate не устанавливается, подменяется только в своём видимом Chrome.
Сценарий выбирает существующую idle дополнительную копию, подставляет controlled
GET-состояния очереди (ordinary failure, incomplete archive, delivery error, Unknown),
проверяет wide/narrow/125%, одну retry-кнопку, причину/риск/отказ. Enter на permanent
retry открывает подтверждение; оно отклоняется без API writes. Все реальные API
writes запрещены. Не проверяет настоящие удаления/ответы AInbox/new permanent backend.
При capture failure сохраняет геометрию независимых состояний, не ставит следующие
capture на зависший renderer и оставляет весь visual результат FAILED.

Первый browser прогон остановлен **до запуска Chrome**: WTS lockState=Locked.
`artifacts/removal-button-7b6f20/stopped-browser-r1/result.json`. Скриншотов нового
decision UI нет. Разблокировка Windows — обязательное предусловие, не автоматический
повод переключаться на headless/GPU/другой браузер. Source permanent UI опережает
installed2.0.10, поэтому compiled source не является совместимым UI-only release
для установки поверх старого API.

## Кнопка удаления и близость метаданных (ITR-018/019)

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command '$env:PROJECT_CONTENT_CHROME_MODE=''normal''; node tests/WorktreeCatalogSmoke/removal-button-browser.mjs artifacts/removal-button-repeat-<new-id> artifacts/removal-button-7b6f20/prepared-r2/git-worktrees'
```

Видимый Google Chrome/maximized/viewport:null. Candidate подставляет только JS
пакета в своём браузере, не устанавливает код. Проверяет wide/narrow/125%, геометрию
названия/тегов, кнопку/диалог/возврат фокуса и controlled decision state. Реальные
API writes и внешние HTTP origins запрещены. Скриншоты/result.json — в новом output.

ITR-020: не применять blanket `context.route('**/*')` в этом сценарии. В контроле
font-only он оставил font request pending30с; без перехвата шрифта same fixture
загрузился329ms, fonts=loaded. Перехват ограничен API/external origins; ожидание
load/готовности fonts и таймауты не сняты. Это локализация тестового препятствия,
не доказательство исправления прежнего connectOverCDP и не UI PASS само по себе.

Actual candidate со scoped handler тоже дал load/DOM/screenshot timeout, поэтому
font-only контроль НЕ является достаточным исправлением. Ограниченный протокольный
прогон (`removal-button-protocol.mjs`, те же аргументы) сохраняет только timestamps,
method/ID/session/type и font/document path/status. Полные CDP payload/headers/query
не сохраняются. Результат UI остаётся в `<output>/browser/result.json`.

Диагностика (не UI-проверка; каждый раз новый каталог):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command '$env:PROJECT_CONTENT_CHROME_MODE=''normal''; node tests/WorktreeCatalogSmoke/navigation-probe.mjs artifacts/font-repeat-<new-id> --font-only --font-direct'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command '$env:PROJECT_CONTENT_CHROME_MODE=''normal''; node tests/WorktreeCatalogSmoke/navigation-probe.mjs artifacts/navigation-repeat-<new-id> --scoped-routing'
```

## Недоступные worktree: запуск и размер (ITR-011/012, публикация ITR-013)

Точечная регрессия без настоящих команд запуска/остановки:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command 'node tests/LaunchProviderRuntimeSmoke/unavailable-summary.mjs; if ($LASTEXITCODE -eq 0) { node tests/WorktreeCatalogSmoke/hierarchy-view.mjs }'
```

Actual summary/controller/commands: пропуск обычного чтения известного недоступного
пути, явная проверка, запрет Start по старому canStart, точный component/instance Stop
(HTTP transport mocked), pending квитанции/Unknown/live reads, last-good timestamp,
возврат доступности и late-scope fence. Actual size renderer: exists=false/available=false/
prunable имеют приоритет перед поздними cached bytes/pending/active; значение/время
остаются «Последним замером», без spinner/бесполезного retry. Общая size ui-state
fixture с BSR-1556cea1125d2fe4677864d62cdf3e1c не переобъявлена успешной.

Сохранённый visible Google Chrome сценарий (новый output, сборка UI отдельно):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command '$env:PROJECT_CONTENT_CHROME_MODE=''normal''; node tests/WorktreeCatalogSmoke/unavailable-browser.mjs artifacts/worktree-unavailable/browser-repeat-<new-id> artifacts/worktree-unavailable/ui-source-dc416b-r2'
```

Открывает настоящий installed host с browser-only override двух source bundles и
controlled GET states, запрещает все API writes/внешние origins. Не устанавливает
source1.2.11/не запускает SM. Проверяет unavailable/последний размер, explicit read/
Stop affordance/Start block, восстановление, широкое и настоящее узкое окно.
Основной запуск maximized/viewport:null. PNG/результаты — в output. Source bundle
не является подготовленным точечным release: application-launch source опережает
installed1.2.9 и содержит отдельные ранее не установленные UI изменения.

Фактический R1: WTS Unlocked, обычный Chrome запущен, CDP attach timeout30с до UI;
`artifacts/worktree-unavailable/browser-source-dc416b-r1/result.json`, visual=false,
screenshots отсутствуют. Известный cleanup дубль BSR-000511: свой re-executed Chrome
закрыт адресным Browser.close exact endpoint из своего fresh profile; после0процессов.
Helpers/Chrome/GPU/Windows не исправлялись; browser сценарий ещё не прошёл.
Финальные targeted tests/оба UI builds PASS:
`artifacts/worktree-unavailable/source-verification-dc416b.json`. Не установлено.

### Подготовка и публикация ITR-013

После явного выбора «Оба с актуальным UI» подготовлены application-launch1.2.12
(полоса/controls/источники1.2.11 + unavailable fix, exact backend1.2.9) и
git-worktrees2.0.11 (frozen unavailable size UI, exact backend2.0.10).
Utility `prepare-ui-release.ps1` принимает `-PluginId` и optional `-UiManifestPath`
для сохранённого source manifest отдельно от frozen UI bundle. Изменяемый current
manifest не подменяет identity frozen UI; source git manifest2.0.12 не включён.
Output `artifacts/worktree-unavailable/release-{launch,worktrees}-dc416b-r1` содержит
clean package и receipt: только plugin.json/ui/main.js отличаются от original.

Сохраняемая native/API/hash проверка (без fresh-size или visual PASS):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command '& ./tests/WorktreeCatalogSmoke/check-unavailable-install.ps1 -Phase After -BeforeSnapshot artifacts/worktree-unavailable/install-dc416b-r1/before/result.json -Output artifacts/worktree-unavailable/installed-repeat-<new-id>'
```

Before выполняется только перед выбранным обновлением, требует old versions и
отсутствия active managed runs, создаёт исходные UUID/versions/paths/queue receipt;
сам Update не отправляет. After требует новые версии, exact installed managed bytes,
served UI hashes, ownership, тот же host/соседей/пути/queue IDs и native GET одного
доступного и одного недоступного worktree. Размеры сохраняются диагностически:
старые timestamps/ошибки не превращаются в успешный fresh pass. Позднейшее независимое
изменение host/соседей/путей даст адресный отказ сравнения, не право отката.

ИТР-013 завершил штатные Update обоих пакетов Succeeded/Completed/Running.
After-R2 PASS: `artifacts/worktree-unavailable/install-dc416b-r1/after-r2/result.json`;
25paths/18queue records/hostPID99872/siblings/ownership/full managed files и
реально скачанные versioned assets совпали. Native GET available и unavailable
дали адресные состояния, у unavailable CanStart=false. Исходный After FAILED
на собственной ошибке выбора asset без `?v=...`; исправлен только test pathname
selector, Update не повторялся. Source-only статус выше описывает ранние проверки.
Visual проверка/PNG по-прежнему отсутствуют: R3 ordinary Chrome failed CDP attach
до загрузки UI. Свежесть всех размеров/реальные SM Start/Stop/E2E не заявлены.

## UI-only release поверх актуального backend

08.12 отдельно согласован `2.0.10`: точные managed-файлы current original2.0.7.3
и frozen UI2.0.9. Скрипт `prepare-ui-release.ps1` под invoke-verify создаёт новый
пакет с изменениями только plugin.json/ui/main.js; проверяет scoped contract,
plain paths/limits и неизменность всех backend/прочих файлов. Он не устанавливает
код и не переписывает installed/source. Original для следующего обновления:
`artifacts/worktree-compact/ui-release-dc416b-r1/git-worktrees`.

Повторная post-install проверка опубликованной2.0.10 (GET/file hashes only):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command '& ./tests/WorktreeCatalogSmoke/verify-installed-ui-release.ps1 -ReleaseRoot artifacts/worktree-compact/ui-release-dc416b-r1 -BeforeSnapshot artifacts/worktree-compact/install-ui-dc416b-20261208/before-current.json -Output artifacts/worktree-compact/install-ui-repeat-<new-id>'
```

Проверяет actual runtime, exact existing backend, host PID/версии соседей, live slots,
worktree paths/старые queue IDs и fresh size timestamps после начала проверки,
SHA256 фактически отдаваемого UI. Допустимое изменение host/соседей между разными
запусками даст адресный отказ сравнения, не разрешение откатить их. Эта проверка
не объявляет пропущенную браузерную проверку успешной и не отправляет Update.

В ITR-010 полный post-install прогон FAILED на115с freshness gate; старые размеры
не считаются свежими. Отдельная проверка отдаваемого UI не зависит от этого gate:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command '& ./tests/WorktreeCatalogSmoke/verify-served-ui.ps1 -ReleaseRoot artifacts/worktree-compact/ui-release-dc416b-r1 -Output artifacts/worktree-compact/served-ui-repeat-<new-id>'
```

Она проверяет только runtime version и фактически скачанные UI bytes против frozen
receipt/package; не подтверждает свежесть размеров, браузерный сценарий или внешний вид.
Успешный receipt ITR-010: `artifacts/worktree-compact/install-ui-dc416b-20261208/served-ui-proof-r2/result.json`.

## Одна полоса тегов / меню / информация (source2.0.8)

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command 'node tests/WorktreeCatalogSmoke/one-line-browser.mjs'
```

Видимый Google Chrome maximized/viewport:null, обычный launch через
`PROJECT_CONTENT_CHROME_MODE=normal` либо существующий Playwright channel chrome.
`COMPACT_PACKAGE` — новый prepared пакет для candidate asset override;
`COMPACT_PROJECT` / `COMPACT_OUTPUT` / `PLAYWRIGHT_MODULE` задают проект/output/библиотеку.
`--extensions` включает только браузерные controlled slots/declarations/ESM fixtures,
не установку пакета. Нативные catalog/queue/settings остаются HTTP reads; все реальные
API writes запрещены, включая удаление/запуск/ответы AInbox. Проверка не зовёт модель.

Сценарий: теги одной строкой, путь/commit через Информация, collapse/dispose,
popover/clipboard/Escape/focus, row-actions и запрос решения видны без раскрытия,
ошибка очереди не блокирует Открыть; fixture tag/menu/details exact project/path,
disable/re-enable, длинные русские данные, wide/narrow/125%, typography/overflow.
Fixture каталог slots не доказывает обновление установленного host; authoritative
host discovery проверяется отдельно `tests/PluginDiscoverySmoke/run.ps1`.
`result.json` и PNG сохраняются также при ошибке; свежий финальный screenshot —
`final-current.png`. Наличие скрипта не означает успешный runtime/visual прогон.

## Адресная диагностика capture (ITR-007)

Согласованная ITR-008 трассировка native Chrome **до создания вкладки**, без
Playwright и без TodoGraph (не UI fallback):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command 'node tests/WorktreeCatalogSmoke/native-graphics-probe.mjs'
```

Новый owned профиль, обычный visible Chrome/maximized, штатный GPU. Перед запуском
проверяет Unlocked своей local Windows session. Подписывается только на реально
поддержанные GPU/Viz/CC/scheduler категории. Один target/одна static data page,
capture10с/page8с, наблюдение15с, trace до64MiB. Нет отключения GPU/расширений,
драйверных/Windows настроек, памяти процессов/системного ETW и чужих Chrome.
`COMPACT_OUTPUT` задаёт новый каталог. `graphics-trace.json` — собственная трасса;
`result.json` — состояние/тайминги/ошибки/CPU; если capture ответил, `native-static.png`
изображает только diagnostic page, **не интерфейс приложения**. Browser.close
адресован исключительно endpoint собственного fresh profile. Статус успешного
сбора trace не равен устранению сбоя или visual PASS списка.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command 'node tests/WorktreeCatalogSmoke/screenshot-protocol-probe.mjs'
```

Тот же ordinary visible Chrome/новый owned profile/maximized/viewport:null,
без GPU flags, source overrides, headless или изменения таймаутов продукта.
Сначала простая статическая страница, затем установленный список; после failed
capture следующий захват на этом renderer не ставится в очередь. Screenshot budget
10с. Diagnostic frame sample ограничен2с; это не обход readiness/UI assertion.
Parent сохраняет только protocol metadata (метод/ID/session/timestamps/ответ/код
ошибки), не raw CDP payload, страницы/base64/cookies/headers. `protocol-metadata.json`
показывает, дошёл ли вызов до Page.getLayoutMetrics/Page.captureScreenshot и ответил
ли Chrome. `result.json` сохраняет этапы, кадры, ошибки и JS responsiveness.
`COMPACT_OUTPUT`/`PLAYWRIGHT_MODULE` задаются как выше. Сценарий не исправляет Chrome,
не заменяет регрессию и не разрешает установить непроверенный UI. Закрывается только
этот owned browser; raw endpoint применяется только для cleanup при attach failure.

Read-only состояние блокировки текущей локальной Windows-сессии:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command '& ./tests/WorktreeCatalogSmoke/read-session-lock-state.ps1 -OutputPath artifacts/worktree-compact/session-lock-<new-id>.json'
```

Документированный WTSQuerySessionInformationW/WTSSessionInfoEx, Level1 и точный
SessionId, проверка размера структуры. Output содержит только state/flags/session,
не UserName/DomainName из native buffer. Нет unlock/ввода/desktop switch/изменения
Chrome/power/permissions. Lock state — факт на момент чтения; причинность screenshot
подтверждается сравнением того же сценария после обычного ручного unlock, не одним
наличием LogonUI. Этот script не запускает browser и не объявляет UI PASS.

## Компактные строки и диалог удаления (2.0.6)

Сохраняемый сценарий: `tests/WorktreeCatalogSmoke/compact-browser.mjs`.
Видимый Google Chrome, maximized/viewport:null, узкое настоящее окно и 125% шрифт.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command 'node tests/WorktreeCatalogSmoke/compact-browser.mjs'
```

Перед публикацией добавьте `--candidate <путь к prepared git-worktrees/ui/main.js>`:
заменяются только assets этого пакета в тестовом браузере, не installed файлы.
По умолчанию используется установленный пакет 2.0.6 без asset override.
URL/проект/output: `TODOGRAPH_URL`, `COMPACT_PROJECT`, `COMPACT_OUTPUT`;
`PLAYWRIGHT_MODULE` задаёт существующий installation Playwright, если сохранённый
локальный путь npm-cache недоступен. Автоматической установки нет.

Явный обычный запуск того же Google Chrome (отдельный owned profile + local CDP),
без headless/автоматического fallback:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command '$env:COMPACT_CHROME_MODE=''normal''; node tests/WorktreeCatalogSmoke/compact-browser.mjs'
```

`COMPACT_TRACE=1` включает trace.zip и bounded frame diagnostics. Standalone
`frame-probe.mjs` сравнивает оба запуска на простой HTML без TodoGraph; это
диагностика BSR-000508, не замена проверки приложения.

Read-only диагностика установленного UI: `installed-frame-profile.mjs` сохраняет
15с CPU/DOM/network evidence; `COMPACT_COMPOSITOR_TRACE=1` добавляет compositor
trace и CPU процессов. Отдельная query-only проверка состояния дисплея Windows:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command '& ./tests/WorktreeCatalogSmoke/read-display-state.ps1 -OutputPath artifacts/worktree-compact/display-state-manual.json'
```

Это не UI regression PASS; скрипт не будит дисплей и не меняет power settings.

Только после явного согласования GPU-эксперимента: два последовательных обычных
Chrome с отдельными owned profiles, default и `--disable-gpu` только для второго
процесса; API writes запрещены, baseline assets должны оставаться2.0.5.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command 'node tests/WorktreeCatalogSmoke/compare-installed-gpu.mjs'
```

`comparison.json` сохраняет фактические GPU flags/features, rAF и capture outcomes.
Это диагностика зависимости от графического пути, не fallback и не основание
публиковать пакет без полной согласованной UI-проверки.

Адресная диагностика CDP bootstrap без TodoGraph и навигации:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command 'node tests/WorktreeCatalogSmoke/chrome-bootstrap-probe.mjs'
```

Включает `pw:protocol,pw:browser` до импорта текущего Playwright; команды и ответы
остаются в stdout/stderr защищённого запуска, итог/cleanup — в result.json.
Не меняет библиотеку, Chrome flags или таймаут подключения; после ошибки закрывает
только endpoint из нового owned profile. Это не проверка пользовательского UI.

Native HTTP reads + явно intercepted command/queue fixtures проверяют: независимую
загрузку списка при задержанной очереди, одну общую ошибку/retry без раскрытия строк,
диалог выбранной копии, ignored warning, Escape/focus, copy values, отмену native
confirm, RequestId/duplicate submit/Waiting/cancel и видимость адресного решения AInbox.
Все POST перехватываются: пользовательские worktree/архивы/запросы AInbox не меняются.
Дополнительно geometry assertions проверяют полную ширину адресного решения,
общие колонки hash/date и счётчик в строке актуальности (на широком экране).
Финальный кадр — native чтения после reload, без синтетической очереди.
Output: новый `artifacts/worktree-compact/{candidate,installed}-<timestamp>/`,
`result.json` и PNG; точный путь печатается в конце запуска.

## Прежние сценарии

**После plugin-owned переноса:** актуальная полная проверка —
`tests/BackgroundSnapshotsSmoke/README.md`. `saved-snapshot.cjs` теперь запускает
модель плагина (не старые Angular VM persistence assertions),
`saved-catalog-browser.mjs` — новый installed browser сценарий. Изложенные ниже
ITR-004/005 результаты и старые host DOM/profile scripts — историческое evidence,
не утверждение о непрерывном серверном фоне новой версии.

Из корня `D:\Projects\boy-scout`; все проверки под общей блокировкой.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command 'dotnet run --project tests/WorktreeCatalogSmoke'
```

Native Git/HTTP fixture проверяет полноту статусов, root/common guards до status,
один combined identity-процесс на выбранный worktree, rename/untracked/long-path,
missing/detached/unborn, coalescing/cancellation и неизменность HEAD/index/config.
Newline paths проверяются только на не-Windows; Windows не поддерживает эти имена.

Read-only профиль текущих исходников на зарегистрированном репозитории, без fixture:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command 'dotnet run --project tests/WorktreeCatalogSmoke -- --profile-catalog C:\projects\service-management artifacts/worktree-loading/manual-git'
```

`profile.json`: три полных снимка, длительность и native Git Trace2 command timings.
Для каждого запуска задавайте новый output, иначе trace-файлы предыдущего запуска
тоже попадут в суммарную статистику. Trace2 t_abs не включает всю задержку запуска
процесса; суммы параллельных команд не равны времени ответа каталога.

Установленный каталог в видимом Google Chrome, maximized/viewport:null; три открытия
с сортировкой по дате, wide/narrow screenshots, запрет API-записей:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command '$env:WORKTREE_PROFILE_OUTPUT=''artifacts/worktree-loading/manual-browser''; node tests/WorktreeCatalogSmoke/catalog-loading-browser.mjs'
```

Выбор проекта — `WORKTREE_PROFILE_PROJECT`, URL — `TODOGRAPH_URL`. Для сравнения
с прежним запуском задайте `WORKTREE_PROFILE_BASELINE` путём к его `timing.json`:
скрипт требует одинаковых состояний/counts/upstream, игнорируя только observedAt.
В Windows PowerShell используйте удвоенные одинарные кавычки внутри `-Command`,
как выше: вложенные двойные могут потеряться при передаче native arguments.

Регрессия UI-прелоадера, первого порядка сортировки, delayed/503/retry/empty:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command 'node tests/WorktreePreferencesSmoke/loading.mjs'
```

`loading-profile.mjs` — прежняя диагностика каталога против открытия отдельного
worktree/скрытого viewer; для задачи ускорения списка нужен именно
`catalog-loading-browser.mjs`, без загрузки Diff/commit/Parent.

## Сохранённый список и время актуальности (ITR-004)

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command 'node tests/WorktreeCatalogSmoke/saved-snapshot.cjs'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command '$env:PLAYWRIGHT_MODULE=''C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs''; node tests/WorktreeCatalogSmoke/saved-catalog-browser.mjs'
```

VM: полное восстановление до ответа, фильтры, server observedAt, failure/retry,
duplicate/dispose, project/root isolation, empty/corrupt/blocked storage.
Chrome (видимый/maximized/viewport:null): установленный UI, первый cold ответ native,
три reload с удержанным ответом, измерение первой отрисовки, доступность поиска,
HTTP503 и retry, переход/late response, wide/narrow, вычисленные размеры текста.
Последний screenshot `artifacts/worktree-loading/saved-catalog/final-live.png`
снят после успешного native обновления; `saved-wide.png`, `saved-narrow.png` и
`saved-error.png` показывают явно помеченный сохранённый снимок/ошибку fixture.
Output/URL/project настраиваются теми же переменными, что и каталоговый профиль.
Скрипт запрещает API-записи; данные/ветки/плагины не меняет.
Указан фактически доступный Playwright на 01.12.2026; другой installation передайте
через PLAYWRIGHT_MODULE. Проблема default временного пути записана как BSR-000486.

### Выбранные улучшения компоновки (ITR-005)

Тот же сценарий дополнительно проверяет общую доступную группу refresh/time,
совпадение колонок hash/date для всех строк (включая неизвестную дату), отсутствие
clipping, сохранённый12px metadata/14px labels/16px input и keyboard focus.
Размеры настоящего окна меняются через Chrome CDP, viewport остаётся null.
На этой Windows запрос360px ограничен Chrome до innerWidth500px; ширины ниже500px
не объявляются проверенными. Фактические bounds/widths записываются в result.json.

Повтор именно финального сценария из корня репозитория (задайте новый output):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command '$env:PLAYWRIGHT_MODULE=''C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs''; $env:WORKTREE_PROFILE_OUTPUT=''artifacts/worktree-loading/manual-selected-concept''; node tests/WorktreeCatalogSmoke/saved-catalog-browser.mjs'
```

Проверенный output: `artifacts/worktree-loading/selected-concept-verified-r2/`.
`final-live.png` — последняя фактическая native загрузка, не концепт/fixture error.
# Кнопка удаления в строке worktree (ITR-018)

Владелец — `git-worktrees`, только presentation. Методная regression проверяет
actual RemoveWorktree/Catalog: idle; Waiting/Running/Unknown/decision/deferred;
pending/error/notice без job; busy и стабильный poll; reset при смене проекта.
Не заменяет browser/visual доказательство.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command 'node tests/WorktreeCatalogSmoke/removal-action-state.mjs'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command 'Set-Item Env:PROJECT_CONTENT_CHROME_MODE -Value normal; node tests/WorktreeCatalogSmoke/removal-button-browser.mjs artifacts/removal-button-baseline-example --baseline'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command 'Set-Item Env:PROJECT_CONTENT_CHROME_MODE -Value normal; node tests/WorktreeCatalogSmoke/removal-button-browser.mjs artifacts/removal-button-candidate-example <checked-package-path>'
```

Указывать новый отсутствующий output. Видимый Google Chrome maximized/viewport:null,
WTS Unlocked до запуска. Все реальные API writes блокируются. Candidate использует
реальные read-only данные/публичные slots, заменяет только свой UI asset в браузере.
Проверяются центровка/размеры idle action, прежний адресный dialog/keyboard/focus,
широкий контролируемый decision без реального AInbox, narrow/125% и final screenshot.
Baseline не выдаётся за candidate PASS; navigation/capture failure сохраняется в result.json.
UI-only подготовка exact current backend выполняется прежним prepare-ui-release.ps1;
тестовый override asset не является установкой и не меняет работающие managed файлы.
## Архивные метки, наличие ZIP и чёрный tooltip —2.1.9 /11Dec2026

Текущий read-only installed сценарий: существующие ZIP, жёлтое «В архиве» без
вывода о полноте по complete, отдельные красные состояния наличия/доступа,
чёрный top-layer tooltip с TTL, hover/focus/Escape, без restore/delete/создания архивов.
Runner выбирает действительно Present/CanDelete полный архив; если в проекте
есть Missing/Unverified/Unavailable, проверяет их отдельные подписи и причины,
отсутствие опасных кнопок/ложного TTL. Не создаёт недостающие кейсы в пользовательских
данных. Диалог Delete только открывается/закрывается, без submit.
Предупреждения проверяются у операции архивирования: видимая подписанная кнопка
открывает полный исходный список. Это не результат текущей проверки ZIP.
Unverified/Delete: диалог только открывается/закрывается, проверяется explicit
предупреждение и активная кнопка; submit не выполняется. При наличии доступного
остановившегося ArchiveWorktree проверяются исходные кнопки, компактный статус и
обычное подтверждение удаления без архива — также без submit/AInbox ответа.
Только реальное развёрнутое окно Google Chrome, viewport:null/--start-maximized,
без числовых размеров, CDP resize и narrow. Новый собственный output:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command '$env:PROJECT_CONTENT_CHROME_MODE=''normal''; $env:PLAYWRIGHT_MODULE=''C:/Users/denis.aktuganov/AppData/Local/npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs''; node tests/WorktreeCatalogSmoke/archive-badges-installed.mjs artifacts/archive-badges/repeat-<новый-ID>'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command '$env:PROJECT_CONTENT_CHROME_MODE=''normal''; $env:PLAYWRIGHT_MODULE=''C:/Users/denis.aktuganov/AppData/Local/npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs''; node tests/WorktreeCatalogSmoke/archive-badges-installed.mjs artifacts/archive-availability/missing-history-repeat-<новый-ID> --missing-history-only'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command '$env:PROJECT_CONTENT_CHROME_MODE=''normal''; $env:PLAYWRIGHT_MODULE=''C:/Users/denis.aktuganov/AppData/Local/npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs''; node tests/WorktreeCatalogSmoke/archive-badges-installed.mjs artifacts/archive-availability/warnings-fixture-repeat-<новый-ID> --warnings-fixture'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command 'node --test tests/WorktreeCatalogSmoke/archive-model.test.mjs; if ($LASTEXITCODE -eq 0) { node tests/WorktreeCatalogSmoke/tooltip-lifecycle.mjs }'
```

`--missing-history-only` открывает историю очереди и проверяет существующую запись
Missing, даже если retention=Deleted уже исключил её из основного списка. Проверяет
точное сообщение отсутствия, отсутствие Restore/Delete и ложного утверждения о
сохранённых архивах. Никаких пользовательских данных для кейса не создаёт и не меняет.

`--warnings-fixture` — ТОЛЬКО browser-only projection существующей исторической
записи с warnings/complete=false: подменяет GET availability на Present/CanDelete,
но CanRestore=false. Проверяет новую жёлтую метку без «неполон», сохранённый запрет
restore/видимую причину и доступ к warnings. Это не native hash-проверка данного ZIP,
не усыновление legacy fingerprint и не изменение owner state. Все API writes
блокируются. result.fixture=true, не выдавать его screenshot за фактические данные.

`--unverified-only` адресно проверяет фактический Unverified ZIP: короткий текст
подсказки без повторения доступных действий, отсутствие дублирующей подписи под
кнопками, доступный delete dialog (открыть/закрыть без submit), отсутствие Restore.
Не требует существующего полного/Present архива и не создаёт пользовательские данные.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command '$env:PROJECT_CONTENT_CHROME_MODE=''normal''; $env:PLAYWRIGHT_MODULE=''C:/Users/denis.aktuganov/AppData/Local/npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs''; node tests/WorktreeCatalogSmoke/archive-badges-installed.mjs artifacts/archive-status/unverified-repeat-<новый-ID> --unverified-only'
```

`archive-model` проверяет независимость метки ZIP от исторических warnings/complete,
раздельные состояния availability и сохранённый lifetime. `tooltip-lifecycle` проверяет actual class с DOM/positioning
double: idempotent opt-in, empty/duplicate open, close/unmount cleanup и late fence;
это не visual/positioning proof. Эталон компонента — docs/ui-patterns.md UI-002,
проверки/публикация/ограничения — worktree-archive-lifecycle ITR-004.
Остальные сценарии этого README — исторические; не запускать narrow автоматически.

Дополнительные availability/admission проверки (только owned scratch):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command 'dotnet run --project tests/WorktreeArchiveCommandSmoke -- --availability'
```

Проверяются настоящий file-metadata probe, distinct states/refusal, exact replay
после исчезновения файла и bounded admission/cancellation. Полный native ZIP/
restore/delete lifecycle этой командой не проверяется. Итог — ITR-006.

Адресная регрессия нового удаления (только owned scratch, НЕ user ZIP):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command 'dotnet run --project tests/WorktreeArchiveCommandSmoke -- --delete-unverified'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-ID>' -Command 'node tests/WorktreeCatalogSmoke/paused-archive-state.mjs'
```

Первый запускает actual owner admission/worker/SHA/delete/receipt/recovery на своих
ZIP: отсутствие consent, stale version/изменение bytes/disabled/Unknown/исходный
checksum guard; без принятия legacy fingerprint. Второй — actual JS routing:
retry текущей архивной операции против явного Permanent+Replaces, сохранение
Unknown/active/partial/stop/access guards. Не browser/visual proof. ITR-008/009.
