# UI-003 — кнопки и установленный пользовательский сценарий

## Текущая проверка2.3.4 — реальный восстановленный worktree

После пользовательского restore старый archived-row showcase ниже относится к
истории2.3.3. Актуальный сценарий — `restored-live.mjs`: реальная карточка и
Delete worktree confirmation БЕЗ submit, затем маркированные delayed catalog/
fresh missing/Unknown fixtures, возврат к реальному final view. Проверяет имя
worktree первым, ветку+иконку в скобках, folder_copy у имени, chips ниже title.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command '$env:PLAYWRIGHT_MODULE="C:/Users/denis.aktuganov/AppData/Local/npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs"; node tests/UIComponentsSmoke/restored-live.mjs artifacts/ui-components/restored-repeat-<unique> 2.3.4 --restored-card'
```

Visible Google Chrome/maximized/viewport:null. Script использует --disable-gpu,
что требует согласия; в текущей задаче пользователь разрешил такой режим для
оставшихся UI-проверок без вопроса на каждый процесс. Все POST/permissions/Git/
ZIP/AInbox действия блокируются до сети. Исходный live job сравнивается до/после,
исключается только per-read availability. Открытие подтверждения не удаляет копию.

`prepare-layout.ps1 -RestoredCard` адресно разрешает owner-local archive-model/
catalog-model/catalog.mjs вместе с CSS/manifest; backend остаётся byte-identical.
Shared UI/host/CommonContracts не включаются в этот UI-only пакет.

## Исторический showcase кнопок/архивной карточки

Общий renderer `src/Plugins/UI/button.mjs` + Sass `button.scss` через публичный SDK.
Сохраняемый showcase показывает18сочетаний: fill/outlined/fill-outlined ×
green/gray/yellow/red/orange/blue. Проверки: native Enter/Space/focus, disabled,
busy/independent read action, reduced-motion, contrast≥4.5, typography14px.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой ID>' -Command '$env:PLAYWRIGHT_MODULE="C:/Users/denis.aktuganov/AppData/Local/npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs"; node tests/UIComponentsSmoke/buttons.mjs artifacts/ui-components/repeat-<unique> --installed'
```

`--installed` требует installed2.3.3: сначала real archived row/полное restore
confirmation без submits, затем явно помеченные client-only GET states restored
worktree/retained ZIP/3actions, archive keeps files/no branch option, Delete worktree
with default-off branch option, yellow progress, затем новый final real PNG.
Все mutation/permission/AInbox запросы блокируются до сети. Блокированные read-refresh
POST учитываются отдельно; они не означают реально отправленные mutations.
Target live queue job сравнивается до/после, исключается только per-read availability.

Chrome visible/maximized/viewport:null. Никаких numeric window bounds/headless/Edge.
`--disable-gpu` — отдельный явный opt-in, не автоматический fallback. Пользователь
разрешил один combined запуск этого сценария с программной отрисовкой; его исход
не доказывает исправность GPU режима. Новый процесс без согласия не повторять.
Первый ordinary showcase был blocked page.goto20s даже без TodoGraph API.

Первый --disable-gpu каталог фактически отрисовался и был показан PNG, но проверка
busy accessible name остановилась до installed page. Исправление собственного
renderer добавляет явное aria-label=busyLabel (2.3.1). Пользователь разрешил один
повтор combined-проверки; его результат/скриншоты фиксируются отдельно. Template
regression: `node tests/UIComponentsSmoke/button-state.mjs` через invoke-verify;
сама по себе она не доказывает browser accessibility.

Evidence второго разрешённого запуска: `artifacts/ui-components/buttons-8a3c91-r3/`.
Checks PASS, no pageerror/real writes; native busy accessible name подтверждён.
Self-review нашёл stale fixture queue badge1 в final-installed-real.png: этот PNG
не является полностью real capture. Настоящий UI без fixture показан в
installed-full-restore-popup-real.png. Script после запуска дополнен ожиданием
реального queue observer перед финальным capture; новая wait assertion ещё не
выполнялась в Chrome. Archive-popup PNG — промежуточный retention loading, не
доказательство готовности submit. Новый Chrome требует отдельного согласия.

Текущий script проверяет уточнение ITR-022: real archive Restore/Delete;
fixture restored Archive/Delete ZIP/Delete worktree; Running; Unknown continuation/
cancel. Все кнопки с одним Y, последовательно по X без перекрытий; сам блок
целиком ниже preceding launch-status contribution. Проверяется готовность
archive submit после retention read (без отправки). Итоговый capture ждёт реальных
catalog И queue observer, не только исчезновения fixture worktree.

## UI-only package для согласованной CSS-правки

`prepare-layout.ps1` под invoke-verify: clean original2.3.1 → новый UI2.3.2.
Не компилирует C#/изменённый в другой работе ModuleContracts, не копирует installed
папку. Проверяет original inventory, manifest contract, разрешает изменить
source inputs только catalog.scss/styles.scss/plugin.json; готовый inventory
отличается ровно UI/manifest, все остальные managed файлы byte-identical.
Это подготовка артефакта, не установка; затем штатный scoped updater с original
package/expected version/UUID. Путь явно выбран пользователем для ITR-021.

Evidence2.3.2: `artifacts/ui-components/vertical-8a3c91-r1/`, PASS. Геометрия всех
состояний проверена; ordinary/running PNG полностью показывают controls. В Unknown
последние2кнопки ниже viewport (геометрия PASS, полного screenshot этих кнопок нет).
Два read-refresh POST намеренно блокированы, поэтому Unknown PNG содержит
test-induced alerts. Final real PNG дождался сброса shared queue, fixture badge
больше не остаётся. Реальные user worktree/ZIP/refs/решения не менялись.

Результат/PNG/сохранённые html+bundle — в выбранном output. Showcase — разработческий
каталог, не новый установленный плагин/страница host. Реальные user worktree/ZIP и
решения AInbox этим сценарием не меняются. Full restore/backup/delete runtime
проверяются отдельно на scratch Git/ZIP через `--backups`.

Актуальное evidence2.3.3/ITR-022: `artifacts/ui-components/bottom-row-8a3c91-r2/`,
PASS. Horizontal row below launch panel подтверждён для ordinary/running/Unknown;
PNG просмотрены/показаны, final real queue0. Первый run r1 мерил кнопки раздельно
во время independent-widget loading и остановился на assertion; r2 ждёт готовый
ряд и получает все bounding boxes в одном browser evaluate. Production код2.3.3
между этими runs не менялся. Реальные user файлы/ZIP/refs/решения не менялись.
