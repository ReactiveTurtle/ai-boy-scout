# Размер worktree

## Текущая установка — 2.0.20 (09.12.2026)

Размеры: completion + 1800s, одна owner-wide lane, сохранение каждой папки отдельно.
Git-каталог остаётся на 30s; ручной адресный refresh не запускает полный проход.
Write error адресован entry и снимается успехом именно этого entry. Clean original:
`artifacts/worktree-cadence/release-8a3c91-r1/git-worktrees`. Установка:
`acc8cc7f-b747-4a46-943d-5522d140a336`, Succeeded/Completed/Running, без host restart.

Runtime proof: `artifacts/worktree-cadence/operational-8a3c91-r1/observed.json` —
catalog30/sizes1800, sizes idle/0pending, error/storageError=null, future due+30min.
Root15s timeout и недоступная34883 остаются адресными ошибками, не storage failure.
Первоначальная историческая причина write failure неизвестна.

Новые deterministic native проверки и прежние регрессии (Windows):

```powershell
& ./scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'dotnet run --project tests/WorktreeSizeSmoke -- --cadence-storage; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/WorktreeSizeSmoke; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/BackgroundSnapshotsSmoke } }'
```

`--cadence-storage`: default1800 и реальное due, независимый Git-период2s fixture,
отсутствие раннего прохода, manual target-only/sibling time/maxActive1/restart.
Затем настоящий Windows locked-file replacement failure на scratch snapshots:
точное сообщение сверяется с прямым File.Move, без предположений о локализации/пути;
retained last-good/time, изоляция parts, healthy sibling не снимает чужую ошибку,
после освобождения файла Save того же entry снимает ошибку. Рабочие данные не меняются.
Evidence — `artifacts/worktree-cadence/native/<uuid>` и `storage/<uuid>`.
Полный 30-минутный wall-clock цикл этим тестом не подтверждается.

Последняя native цепочка PASS: cadence `e5346ba0ea7547949819b4460c76e8f9`,
storage `3077a107de9f4be091fb5114f62bb3be`, прежний WorktreeSizeSmoke
`artifacts/worktree-size/native/9d9760b85ddd466186b7c5b2a73b19d3`, BackgroundSnapshotsSmoke
`artifacts/worktree-loading/background/2e5cae02e4ac4aa9b96a0b2958ad8261`.

Real installed capture (без fixtures/API writes), видимый Chrome с отдельно
согласованным одноразовым `--disable-gpu`, maximized/viewport:null:

```powershell
& ./scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command '$env:PROJECT_CONTENT_CHROME_MODE="normal"; node tests/WorktreeCatalogSmoke/capture-worktree-path.mjs artifacts/worktree-cadence/capture-<новый-id> --disable-gpu'
```

Первый PNG: `artifacts/worktree-cadence/installed-capture-8a3c91-r1/installed-path-wide.png`.
Адресная повторяемая wide/narrow проверка подписи, периодов actual API и storageError:

```powershell
& ./scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command '$env:PROJECT_CONTENT_CHROME_MODE="normal"; node tests/WorktreeSizeSmoke/cadence-browser.mjs artifacts/worktree-cadence/browser-<новый-id> --disable-gpu'
```

Финальная попытка `artifacts/worktree-cadence/final-browser-8a3c91-r1/result.json`
BLOCKED до UI: page.goto/domcontentloaded20s, даже gpuDisabled=true. Ни wide/narrow
assertions, ни новые PNG не выполнены. Известный прямой navigation симптом BSR-000514;
причина не установлена, timeout/waitUntil не менялись ради PASS. Повторный API GET
после сбоя успешен: catalog30/sizes1800, оба error/storageError=null, sizes idle0pending.

Предыдущие результаты ниже — история, не текущая версия и не доказательство
исправления аппаратного Chrome.

## Историческая установка — 2.0.7.2

`artifacts/worktree-size/prepared-isolated-r3/git-worktrees` — clean original для
следующего scoped update. Прежняя компоновка, owner-wide queue1, результат после
каждой папки, streaming metadata. Вложенные зарегистрированные копии не считаются
повторно внутри родителя (пользователь выбрал «Каждый отдельно»).

Fresh installed check PASS: `artifacts/worktree-size/installed-final-api-r1/result.json`:
20/20доступных измерены после начала проверки,0pending; три регистрации недоступны/
prunable, показана ошибка. Served JS SHA совпадает с выбранным пакетом.

```powershell
& ./scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command '$after=[DateTimeOffset]::UtcNow.ToString("o"); powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/WorktreeSizeSmoke/installed-api.ps1 -ProjectId 37db93da-0111-4b8f-ba22-db7b003d91bb -ExpectedVersion 2.0.7.2 -PackagePath artifacts/worktree-size/prepared-isolated-r3/git-worktrees -FreshAfter $after -WaitSeconds 180 -Output artifacts/worktree-size/fresh-api-<новый-id>'
```

180с — только budget проверки полного последовательного прохода; product deadlines
не увеличивались (15с на папку,100с на turn). По умолчанию installed-api проверяет
первый результат; FreshAfter дополнительно требует новые успехи всех available rows.

Финальная ordinary visible Chrome попытка остановилась на CDP attach timeout30с,
до screenshot, без смены браузера/таймаутов/forced clicks. Visual PASS/PNG нет.
Повтор после решения общего Chrome blocker:

```powershell
$env:WORKTREE_SIZE_PROJECT='37db93da-0111-4b8f-ba22-db7b003d91bb'
$env:PLAYWRIGHT_MODULE='C:/Users/denis.aktuganov/AppData/Local/npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs'
$env:PROJECT_CONTENT_CHROME_MODE='normal'
$env:WORKTREE_SIZE_OUTPUT='artifacts/worktree-size/ui-final-<новый-id>'
Remove-Item Env:WORKTREE_SIZE_PACKAGE -ErrorAction SilentlyContinue
& ./scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'node tests/WorktreeSizeSmoke/browser.mjs'
```

Следующий repair готовится с frozen UI source уже согласованногоr1, не с текущим
UI другой сессии: `node tests/WorktreeSizeSmoke/prepare-isolated.mjs <новый-output> 2.0.7.<новый-revision>`
через invoke-verify. Не изменять уже подготовленные outputs или installed assets.

## Отдельный repair без новой компоновки — 2.0.7.1

Пользователь явно выбрал отдельный пакет с прежним UI2.0.7 вместо публикации
незавершённого layout2.0.8 другой сессии. Общий source не откатывается. Подготовка:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'node tests/WorktreeSizeSmoke/prepare-isolated.mjs artifacts/worktree-size/prepared-isolated-<новый-id>'
```

Использует штатные publish/UI builders, создаёт собственную release-source копию и
накладывает только сохранённый row template/CSS2.0.7. В неё входят текущие проверенные
queue/controller методы, не новый row-tags/details/popover layout. Public UI/Sass SDK
подключается штатными aliases. Вне id-пакета сохраняется receipt исходников/overlay/UI
SHA. Новый output обязателен. `Version.TryParse` host поддерживает4части:2.0.7.1
строго новее2.0.7 и ниже будущей2.0.8. Manifest contributions/ownership/lifecycle
не меняются. Никаких installed файлов эта подготовка не заменяет.

Проверенный immutable output:
`artifacts/worktree-size/prepared-isolated-r1/git-worktrees`.
Проверка его UI-state методов: задать
`WORKTREE_SIZE_UI_ENTRY=artifacts/worktree-size/prepared-isolated-r1/release-source/Web/catalog.mjs`
и выполнить `node tests/WorktreeSizeSmoke/ui-state.mjs` через invoke-verify.
Actual private HTTP proof: `artifacts/worktree-loading/private-http/02c037ee093a4458b80afc2d57297f91/`.

При проверке после repair установки явно передать installed-api.ps1:
`-ExpectedVersion 2.0.7.1 -PackagePath artifacts/worktree-size/prepared-isolated-r1/git-worktrees`.
Для будущего scoped update этот clean repair пакет — original2.0.7.1; не брать копию
installed data и не продолжать использовать устаревший original2.0.7.

## Последовательная очередь (ITR-004)

Новый source измеряет одну папку за turn в единственной owner-wide sizes lane,
сначала сохраняет очередь, затем каждый результат отдельно. Общая очередь охватывает
одновременные проекты/API/фоновые вызовы; cached owner catalog не перечитывает все
Git-статусы ради размера. Следующий turn идёт сразу с честным due=now, завершённый
проход — с прежним completion+interval.100s guard относится к отдельному turn,
папка ограничена15s; не увеличен общий timeout и нет atomic whole-batch barrier.

Gated native fixture проверяет `MaximumActive=1`, сохранённую первую папку при
заблокированной второй, pending/activePath, отсутствие лишнего status read,
прогресс другого проекта, ошибки/last-good, disabled, restart и forget.
UI-state fixture различает один active spinner и «в очереди» у остальных.
`pending=true`/null bytes без error — ещё не измерено; это не ноль и не отказ.
Installed API check теперь ждёт первый настоящий результат и сообщает pending count,
а не выдаёт наличие queue metadata за готовность всей пачки. Предыдущий failed
installed2.0.7 record сохранён и не переименован в PASS.

В общей папке source2.0.8 одновременно содержит незавершённый compact UI ITR-006;
его файлы сохранены. Подготовка/проверка очереди не разрешает незаметно публиковать
непроверенную соседнюю компоновку. Статус — `.agent-work/tasks/worktree-size/ITR-004-one-folder-per-turn.md`.

Владелец: git-worktrees. Candidate2.0.7 не установлен автоматически; shared source
содержит также чужую незавершённую UI-компоновку2.0.6. Не считать сборку разрешением
на её публикацию. Проверки ниже не меняют Git пользовательских проектов.

## Native filesystem и background worker

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'dotnet run --project tests/WorktreeSizeSmoke; if ($LASTEXITCODE -eq 0) { node tests/WorktreeSizeSmoke/model.mjs }; if ($LASTEXITCODE -eq 0) { node tests/WorktreeSizeSmoke/ui-state.mjs }; if ($LASTEXITCODE -eq 0) { node tests/BackgroundSnapshotsSmoke/catalog-model.mjs }'
```

Новый fixture под `artifacts/worktree-size/native/<uuid>`: ignored/hidden/system и
build directories, .git directory/control file exclusion, junction outside root,
отказ для root junction, zero только после успешного пустого обхода, missing path,
locked-file metadata без чтения содержимого, cancellation, независимые lanes,
периодическое обновление без UI, отдельные row timestamps, last-good при ошибке,
успешный sibling при ошибке соседней папки, disabled/re-enable, restart и отсутствие
воскрешения forgotten контекста поздним чтением. JSON record сохраняется в output.

Не доказывает physical NTFS blocks, hardlink deduplication (не реализуется),
атомарность при filesystem race, ACL всех сред и время сканирования любого репозитория.

## Пакет и actual private HTTP

Подготовка выбранного source-пакета, только новый output:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/publish-plugins.ps1 -PluginId git-worktrees -Output artifacts/worktree-size/prepared-<новый-id>'
```

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'dotnet run --project tests/BackgroundSnapshotsSmoke -- --http artifacts/worktree-size/prepared-<id>/git-worktrees artifacts/worktree-loading/auto-refresh-packages-r1/git-changes'
```

Явно выбранные готовые пакеты копируются в отдельный fixture; настоящий private
PluginCatalog/HTTP/native Git/worker проверяет размеры в JSON, ignored files,
per-row timestamps, отказ GET/POST при project-disabled, сохранение после reload,
collection обоих private поколений и restart. Installed пакеты не заменяются.
Также actual HTTP-каталог передаёт `sizes.read` со схемой и ограничениями до вызова;
сам вызов проходит через публичный SDK, не через внутренности владельца.

`ui-state.mjs` проверяет настоящие методы каталога со stub SDK/без DOM: задержанный
sizes не блокирует каталог, duplicate protection, last-good/time/input при ошибке,
retry и zero, поздний ответ старого проекта/отключённого элемента. Это не Chrome
и не доказательство визуального качества.

## Chrome

```powershell
$env:PLAYWRIGHT_MODULE='C:/Users/denis.aktuganov/AppData/Local/npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs'
$env:PROJECT_CONTENT_CHROME_MODE='normal'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'node tests/WorktreeSizeSmoke/browser.mjs --baseline'
```

Используется existing launcher обычного видимого Google Chrome с новым owned profile,
start-maximized/viewport:null. Это не fallback на headless/другой браузер. Baseline
скрипт запрещает write API и сохраняет result.json даже при сбое.

Первый baseline запущен до выбора API/данных, но остановился на служебном
APIRequestContext GET `/api/projects` timeout30с до открытия экрана. Output:
`artifacts/worktree-size/baseline/result.json`. Аналогичный сбой уже был известен
в worktree-catalog-compact (BSR-000492/508); дубликат не создавался. UI изменения
на основании этого запуска **не объявляются проверенными**.

После выбора пользователем прямого открытия была выполнена ровно одна попытка
без служебного HTTP-клиента: projectId получен read-only PowerShell GET, затем
обычный видимый Chrome перешёл сразу к `/projects/<id>`. Она завершилась
`page.goto Timeout30000ms` (ожидание `load`) ещё до карточек и screenshot.
Результат: `artifacts/worktree-size/baseline-direct-r1/result.json`, errors/writes=[].
Причина и связь с прежними сбоями не доказаны; после проверки100project reports
новый отдельный navigation симптом записан как **BSR-000514**. Candidate UI не
подставлялся; нет ни visual PASS, ни PNG, ни installed update. Текущий статус blocked.

Повтор согласованного прямого baseline после отдельного решения/устранения сбоя:

```powershell
$projects=Invoke-RestMethod -Uri http://127.0.0.1:5207/api/projects -TimeoutSec 30
$env:WORKTREE_SIZE_PROJECT=($projects | Where-Object name -Match 'service.management' | Select-Object -First 1).id
$env:PLAYWRIGHT_MODULE='C:/Users/denis.aktuganov/AppData/Local/npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs'
$env:PROJECT_CONTENT_CHROME_MODE='normal'
$env:WORKTREE_SIZE_OUTPUT='artifacts/worktree-size/baseline-direct-<новый-id>'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'node tests/WorktreeSizeSmoke/browser.mjs --baseline'
```

Сохранён полный следующий controlled Chrome сценарий (ещё **не выполнен**): после
успешного baseline задать `WORKTREE_SIZE_PACKAGE=artifacts/worktree-size/prepared-r1/git-worktrees`,
новый `WORKTREE_SIZE_OUTPUT` и запустить тот же script **без --baseline**. Подставляется
только candidate JS и test sizes projection в отдельном Chrome context; настоящие
catalog/другие API остаются installed. Проверяются delayed first sizes при доступном
списке/поиске, zero/единицы/время, ошибка и retry без сброса ввода/времени, row error,
wide/narrow, typography/overflow. Фикстурные размеры не являются замером реальных
папок и должны быть явно обозначены при показе PNG.

После отдельного согласия на штатный package update и решения о совместной чужой2.0.6
тот же script без `WORKTREE_SIZE_PACKAGE` и без `--baseline` проверяет настоящие
installed размеры и сохраняет wide/narrow/final-installed PNG. Ни сборка, ни этот
README не разрешают устанавливать пакет.

## Operational check установленной версии

После подтверждённого штатного обновления (не запускает установку и не повторяет POST):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/WorktreeSizeSmoke/installed-api.ps1 -Output artifacts/worktree-size/installed-api-<новый-id>'
```

Проверяет actual runtime2.0.7/isolated-v1, project-scoped discovery `sizes.read`,
первый настоящий фоновый замер и row timestamps; печатает число измеренных копий
и адресные ошибки, сохраняет `sizes.json`/`result.json`. Served `ui/main.js` сверяется
по SHA256 с выбранным неизменяемым пакетом. API не делает Git/file mutations,
но регистрирует обычный read context только выбранного проекта. Параметры
`-ProjectId`, `-ExpectedVersion`, `-PackagePath`, `-BaseUrl` позволяют выбрать адресный
сценарий. Это operational API/asset proof, **не** Chrome/visual PASS.
