# Фоновые снимки и plugin-owned UI

## Автоматический фон и принудительное расписание (ITR-012)

Native smoke включает gated проверку nextRefreshAt: forced idle/in-flight refresh,
coalescing, completion+interval, ошибка не меняет observedAt/last-good, explicit
освобождение 64-context limit без eviction. Installed browser проверяет одну
«Обновить», отсутствие обычного фонового меню/pause/resume, серверное/UI next due
после клика, duplicate protection, доступный ввод при задержке, controlled recovery
по лимиту (без настоящего удаления наблюдений), ошибки/closed-screen/wide/narrow.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/BackgroundSnapshotsSmoke/run-installed.ps1 -SessionId '<id>' -Output 'artifacts/worktree-loading/auto-refresh-installed'
```

Запуск напрямую (wrapper сам получает verify lock). PlaywrightModule по умолчанию
указывает существующий проверенный npm-cache; при его отсутствии передайте путь
существующей установки, без автоматического скачивания и замены Google Chrome.

Installed git-worktrees2.0.4/git-changes1.2.4 PASS:
`artifacts/worktree-loading/auto-refresh-installed-r1/result.json`.
1920/504px, errors/blockedWrites=[], forced server/UI next due, закрытые экраны,
failure retention и draft/re-anchor. Final native settled съёмка (оба next due):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/BackgroundSnapshotsSmoke/run-installed.ps1 -SessionId '<id>' -CaptureOnly -Output 'artifacts/worktree-loading/auto-refresh-final'
```

Итоговый settled capture PASS: `artifacts/worktree-loading/auto-refresh-final-r2/`:
`final-catalog-live.png`, `final-changes-live.png`, `result.json` (версии2.0.4/1.2.4,
local stale=false, оба server next due; Parent сохраняет прежний снимок и показывает
актуальную неоднозначность). Первый capture остановился на30s GET/api/projects до
UI, BSR-000492; повтор read-only прошёл без увеличения timeout/новой публикации.

## Компактные подписанные действия строк (ITR-011)

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<id>' -Command '$env:PLAYWRIGHT_MODULE=''C:/Users/denis.aktuganov/AppData/Local/npm-cache/_npx/86170c4cd1c5da32/node_modules/playwright/index.mjs''; $env:WORKTREE_PROFILE_OUTPUT=''artifacts/worktree-loading/compact-actions-manual''; node tests/BackgroundSnapshotsSmoke/compact-actions-browser.mjs'
```

Передайте фактически существующий PLAYWRIGHT_MODULE; прежняя Temp установка
sidebar-concept-browser-82d47 удалена (BSR-000486). Указанный npm cache проверен
03.12.2026, но также не является обещанием постоянной установки. Скрипт ничего
не устанавливает и использует видимый Google Chrome/start-maximized/viewport:null.

Проверяет одну линию обычных действий на широком экране, сохранение подписей/иконок,
14px текста, переносы на узком, открытые формы/границы controls, clipboard/error/retry,
клавиатуру и сохранение выбранной опции при background poll. Удаление, открытие
Explorer и прочие API mutations не отправляются. Clipboard подменён только внутри
тестового browser context. Для сравнения неизменяемого candidate UI с installed
baseline можно дополнительно задать WORKTREE_UI_PACKAGE путём к выбранному готовому
git-worktrees пакету: переопределяется только его JS в отдельном Chrome context,
не установленный пакет/данные/backend. Этот controlled прогон не заменяет installed
повтор после штатной публикации. Новая генерация концепта не выполняется.

Проверено на installed git-worktrees2.0.3:
`artifacts/worktree-loading/compact-actions-installed/result.json` (1920/504px,
errors/writes=[]). Финальный реальный PNG — `final-live.png` в том же каталоге.
Baseline/candidate сравнение: `compact-actions-candidate-r3`, обычные строки
147→114px. Повторять опасную команду удаления скрипт не пытается.

Короткая команда повторного installed Chrome regression из корня:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/BackgroundSnapshotsSmoke/run-installed.ps1
```

Этот entry point сам получает штатную verify-блокировку и создаёт уникальный
manual SessionId/output. Агент передаёт собственный `-SessionId`. Другой существующий
Playwright задаётся `-PlaywrightModule '<path>/index.mjs'`; `-CaptureOnly` запускает
только сохраняемую native проверку/съёмку settled UI, без controlled errors/drafts.

Из корня репозитория, свой стабильный SessionId и штатная блокировка:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<id>' -Command 'dotnet run --project tests/BackgroundSnapshotsSmoke; if ($LASTEXITCODE -eq 0) { node tests/BackgroundSnapshotsSmoke/catalog-model.mjs }'
```

Настоящий native Git: периодическое чтение без клиента, независимые local/parent
очереди, restart с сохранённым снимком/контекстами, disabled/re-enable, ошибки и
неизменность времени, изоляция проекта, explicit refresh, forget/resume и late read.
Работает только с новым fixture-репозиторием под artifacts; HEAD/index не меняются
наблюдателями. Parent задержан контролируемой capability, локальные группы — native.

После подготовки двух новых неизменяемых пакетов:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<id>' -Command 'dotnet run --project tests/BackgroundSnapshotsSmoke -- --http artifacts/worktree-loading/prepared-background-r8-worktrees/git-worktrees artifacts/worktree-loading/prepared-background-r9-changes/git-changes'
```

Actual PluginCatalog/private host/HTTP/native Git, явно назначенный пустой legacy
archive в новой БД, фон без GET, project-disabled HTTP403, независимость владельцев,
остановка и collection обоих поколений, reload/restart durable watches. Пакеты
копируются в fixture, пользовательское приложение не устанавливается/не меняется.
Готовый чистый output не изменяется. Результаты — уникальные каталоги
`artifacts/worktree-loading/background/` и `private-http/`.

Установленный UI в видимом Google Chrome, maximized/viewport:null:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<id>' -Command '$env:PLAYWRIGHT_MODULE=''C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs''; $env:WORKTREE_PROFILE_OUTPUT=''artifacts/worktree-loading/installed-background''; node tests/BackgroundSnapshotsSmoke/installed-browser.mjs'
```

Явно передайте существующий PLAYWRIGHT_MODULE (временная установка может исчезнуть,
BSR-000486). TODOGRAPH_URL/WORKTREE_PROFILE_PROJECT/WORKTREE_PROFILE_DIRECTORY
позволяют выбрать установленный адрес/проект/копию. По умолчанию ServiceManagement
либо первый проект и его основная копия. Скрипт разрешает только GET и адресные
read-snapshot refresh; stage/comment/removal/AI команды не отправляет. Проверка
изменения версии черновика — controlled HTTP projection, не изменение рабочих
файлов. Финальные screenshots только native, после снятия fixture errors.

Результат включает warm paint, timestamps до/после закрытого экрана, wide/narrow,
ошибки/retry, draft/re-anchor при наличии commentable файла, typography и page errors.
Фактические widths сохраняются; Windows Chrome может ограничить минимальное окно.

Проверенный полный прогон: `artifacts/worktree-loading/installed-background-r2/`
(507/2752px, API writes отсутствуют, read errors и command feedback разделены).
Последнее backend уточнение1.2.3 сохраняет список кандидатов в ошибке Parent;
native last-good/time regression и actual private lifecycle повторены отдельно.
Финальные native screenshots сняты после завершения первичных запросов:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<id>' -Command '$env:PLAYWRIGHT_MODULE=''C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs''; node tests/BackgroundSnapshotsSmoke/capture-current.mjs'
```

Output: `artifacts/worktree-loading/installed-background-final/`. Список16копий;
Diff Staged1/Unstaged41, stale=false. На основной ветке Parent неоднозначен:
причина и оба исходных кандидата видны, автоматического выбора/ложного времени нет.
Этот штатный случай не объявляется успешным Parent-сравнением на installed main;
успешный native Parent путь проверен в private HTTP fixture.
