# Понятные ошибки подключения UI — wish10

## Итог

**Установлена и операционно проверена `git-worktrees 2.3.18`.** Одна понятная ошибка
на каталог/владельца, имя из подтверждённого каталога, UI-003 read-only retry и
отдельная диагностика. Готовые DOM/ввод/время сохраняются; final disconnect не
создаёт контроллеры повторно. Backend/данные/ownership/disabled сохранены.

Final installed Chrome `checks-r5`: **8групп PASS**, `blockedWrites=[]`,
`pageErrors=[]`; delayed navigation освобождает все источники и controllers,
повторный вход не показывает запоздалую ошибку. Все4SDK regression runners PASS
(включая6malformed-summary tests). Реальные удаления, SM Start/Stop/build и AInbox
decisions не выполнялись; screen reader и другие размеры окна не проверялись.
Скриншоты final/controlled failure/focus/busy просмотрены: подписи читаются,
контент/действия сохранены, нет обрезания или дублированных ошибок.

Final restart repair использовал RecoveredUUID
`a3dba3b9-afca-4144-a6df-aa7e8060b29b`; installation journal:
`D:/Projects/boy-scout/artifacts/plugin-installation/fa89f0f075774c3489e866214637ca87/update-state.json`.
Штатный preflight прошёл до stop и перед swap; API/UI readiness подтверждены.
Package SHA256 installer: `18b64acbdd4e7de9df8e7fadae7c38cb56671985f8f8cea179b16747e0795e85`.
Read-only runtime catalog подтвердил2.3.18/available=true; served JS совпал с package.

Сохраняемая копия вне удаляемого worktree:
`%LOCALAPPDATA%/Temp/opencode/wish10-verified-ses_d7d19f9fcffeN7Zbqd6SCj56tz`:
`git-worktrees` — final clean original2.3.18; `previous-2.3.17` — предыдущий пакет;
`checks` — final8checks/PNG; `discovery` — исходное controlled воспроизведение;
`attempts` — прежние прогоны, не подменяют final PASS; `ui-concept.png` — один концепт.

Повторить из main после интеграции, выбрав новый output:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-session-id>' -Command 'node tests/PluginDiscoverySmoke/contribution-errors-installed.mjs artifacts/wish10-repeat-new "$env:LOCALAPPDATA/Temp/opencode/wish10-verified-ses_d7d19f9fcffeN7Zbqd6SCj56tz/git-worktrees"'
```

Дополнительное обобщение UI не требуется: boundary объединяет конкретные25+mount
точек владельца, pure status model используется также локальным fallback. UI-001/003
переиспользованы; Angular/host components не менялись. Правило подключения передаётся
авторам через существующие owner_rules inputs `docs/todograph-plugins.md` и
`src/Plugins/UI/contributions.mjs`; новый агентский инструмент/permissions не нужны.
Live authoring-сессия мастерской отдельно не проверялась.

Ниже — история подготовки и блокировок. Старые pending/failed статусы не являются
текущим состоянием установленной2.3.18. Обе связанные BSR не закрыты: исправление
удерживающих .NET roots и stale maintenance receipt не входило в UI patch.

## Решение и границы

Пользователь подтвердил общий контейнер SDK над списком, одну ошибку на источник,
имя из каталога и UI-003 read-only retry. Затем отдельно согласовал состав №5 + №10.
Пока ожидали слот, №12 установила 2.3.16 (включает №5); main1c9e424 интегрирована
fast-forward, собственный patch восстановлен без конфликтов. Сначала подготовлена
2.3.17, затем окончательная2.3.18; только UI/manifest, backend от exact original2.3.16.

Область: generic SDK reporting/mount lifecycle и его первый потребитель — список
worktree. Не меняются удаления/архивирование, SM Start/Stop/build, Jira/GitLab,
AInbox decisions, storage, permissions, ownership/disabled, host или другие пакеты.
Lit/UI-001/UI-003 уже есть, новых зависимостей нет. Контракт и пример находятся в
`docs/todograph-plugins.md`; инструкция доступна до правок через существующие
owner_rules inputs (этот контракт и `src/Plugins/UI/contributions.mjs`).

## Исходное воспроизведение

В installed maximized Chrome с `viewport:null` browser-only abort GET общего
каталога дал25одинаковых сообщений Failed to fetch / «Повторить подключение действий».
Исходная сетевая причина неизвестна: controlled failure подтверждает дублирование,
не объясняет первоначальный отказ. Артефакты: `artifacts/wish10/discovery/`.

## Подготовка и повторение

`tests/PluginDiscoverySmoke/prepare-ui-release.ps1` под общей блокировкой собирает
UI в новый output, сохраняет complete original backend/другие managed файлы и
проверяет неизменность manifest-контракта. Неуказанные build inputs должны точно
совпадать с проверенным source commit1c9e424. Original2.3.16:
`%LOCALAPPDATA%/Temp/opencode/wish12-verified-ses_d7ce74bc5ffeDsLKSiZc2cHT7k/git-worktrees`.
Скрипт подготовки не устанавливает пакет. Восстановление npm dependencies из
зафиксированного lockfile отдельно разрешено пользователем: только в worktree10,
не через junction в основную копию; runtime-плагины этим не устанавливаются.

Сохраняемый runner после штатного scoped update:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-session-id>' -Command 'node tests/PluginDiscoverySmoke/contribution-errors-installed.mjs artifacts/wish10-repeat-new "<готовый-пакет>"'
```

`--live-only` сохраняет первый реальный экран до fixtures. Runner сверяет served JS
SHA256, запускает видимый Google Chrome `--start-maximized`, `viewport:null`,
перехватывает только в своём профиле ошибки каталога/описания владельца, disabled и
foreign owner. Все non-read API requests блокируются до живого backend; mutation
не является способом проверки. Модельный тест `contribution-status.mjs` дополнительно
проверяет mount import rejection/retry и отсутствие ложного last-good на DOM double.

## Состояние

Реализация в работе; подготовка/установка и финальные runtime результаты пока
не подтверждены. До отчёта будут записаны exact package/operation, результаты и PNG.

После ожидания общей build/test очереди первая подготовка2.3.17 остановилась до
сборки: `esbuild/lib/main.js` отсутствует. Подключённый existing каталог
`D:/Projects/boy-scout/src/TodoGraph.WebApp/node_modules` сейчас пуст; причина и
владелец изменения не установлены. Пакеты приложения не менялись, Update не запускался.
Пользователь отдельно разрешил восстановить зафиксированные npm dependencies
только в task worktree. Удалена только собственная junction-ссылка; npm ci запускается
под общей блокировкой основной копии, без изменения package.json/lockfile.

## Подготовка подтверждена, публикация заблокирована

`npm ci` восстановил256пакетов из lockfile; дополнительные install-script approvals
не выдавались. UI builder успешно собрал immutable
`artifacts/wish10/release-r3/git-worktrees`, preparation.json подтвердил неизменность
backend/всех остальных managed файлов и совпадение текущих inputs с receipt.

Scoped update UUID`5a8ceea1-3b39-4f9e-87d4-24fbc0af747c` завершился **Failed**:
старая сборка удерживается в памяти, новая не загружена. Повторный **Status** по тому
же UUID: journal **Prepared**, runtime **Blocked**, version **2.3.16**.
Предыдущий package hash`CD01277C5C2BE8EFB32F76680231902A70F5E5723306507412C2D190F986C22D`,
новый`9B9E5552DCE8E38E275E722A35DAF1AB13091FD14FEEF905CC99BCAEA22FD288`.
Не выполнялись повторный Update, ручная замена файлов, Recover или restart.
Требуется отдельное согласие на адресный Recover исходной операции и штатный
offline restart repair для prepared2.3.17 по действующему updater-контракту.
Наличие/исправность нового installed UI и runtime/tests пока **не подтверждены**.

Отдельное наблюдение о reload/collection старого поколения сохранено как
BSR-39fe55b1d57f8b9093edb93abed928c7. Первопричина удержания не установлена;
исправление lifecycle не включено в UI patch и guard не ослаблялся.

Пользователь также подтвердил дополнение уже active№13 учётом build/test/deploy
locks (причина, владелец, FIFO, безопасное продолжение без дубликатов). Дополнение
передано штатным OpenCode prompt с delivery=queue в существующую сессию№13,
message`msg_283fcade0001x4lESM6xGQzSTJ`, metadata source=Agent/originSession.
Новая wish не создавалась, runtime-реестр не переписывался.

Пользователь подтвердил адресный Recover и штатный restart repair. Recover исходного
UUID завершился **Recovered / Abandoned**, файлы восстановлены без исполнения новой
DLL, runtime остаётся Blocked2.3.16 до restart. Штатный restart repair включает
подготовку host (UI/API build) из основной installation-копии. Её node_modules всё
ещё пуст (ng.js отсутствует), а выданное разрешение npm ci ограничено worktree10.
Поэтому основной updater не запущен, host не останавливался; необходимо отдельное
узкое разрешение восстановить lockfile dependencies основной копии. Ручная замена
DLL/обход installer/retry сразу после restart не используются.

Пользователь подтвердил npm ci в основной копии;256locked dependencies восстановлены,
lockfile/исходники main не менялись. Запущен штатный offline restart repair исходного
RecoveredUUID. Native preflight отказал **до stop/publication**: Another maintenance
operation is pending. Legacy подготовительная transaction создана в основной копии
`artifacts/plugin-installation/1316bcc1112d497bb5425a161805968c/update-state.json`,
но пакет не заменён и host не перезапускался.

Read-only сверка canonical receipts нашла одну незавершённую старую операцию
`1a7febde-9908-4bb9-bfd3-5e18d119d801` от07Dec2026, ожидавшую Update2.0.5:
persisted WaitingDeployment. Штатный Status по исходному ID возвращает **Interrupted**,
phase not prepared, однако persisted receipt остаётся WaitingDeployment и блокирует
guard. Самостоятельный Recover чужого старого UUID не выполнялся; требуется отдельное
узкое согласие на этот шаг перед продолжением уже разрешённого repair2.3.17.
Наблюдение сохранено BSR-04e7fab1376178a5ccb2386fa31fa60e, guard не изменялся.

## Установка2.3.17 выполнена

По отдельному согласию выполнен Recover старой операции07Dec: **Recovered**, phase
not prepared, новой DLL не запускал. Затем штатный installer с исходным
`-RestartRecoveredPluginUpdate 5a8ceea1-3b39-4f9e-87d4-24fbc0af747c` прошёл proof
до остановки и до замены, подготовил host, остановил/обновил/запустил TodoGraph и
подтвердил API/UI readiness. Пакеты-соседи не заменялись, SM-команды не отправлялись.
Финальная transaction:
`D:/Projects/boy-scout/artifacts/plugin-installation/401371026ed94065a8f93a4fb57052c6/update-state.json`;
previous-installed и durable-данные сохранены. Host собран из чистой main1c9e424.
Это поддержанный адресный restart repair, не доказательство исправления root cause
удержания поколения. Оба BSR остаются открытыми.

Первый установленный maximized Chrome `live-r1` PASS: served JS SHA256 совпал с
immutable package, список открыт, новый boundary/mount-v2 реально подключены.
PNG `artifacts/wish10/live-r1/installed-live.png` просмотрен/показан нативно:
список, поиск, строка автообновления№12 и действия сохранены, обрезания нет.
Controlled ошибки/восстановление и регрессионные SDK-тесты запущены отдельно,
их результат ещё не объявляется PASS.

## Runtime проверки и коррекция собственного lifecycle

Installed `checks-r2` прошёл7групп проверок: exact servedJS;25+слотов → один общий
алерт; confirmed plugin name; отдельная техническая причина; Enter/Space/busy/no
duplicate; last-good DOM/ввод/время; disabled/foreign-owner removal/recovery;
UI-00314px/focus/reduced-motion. `blockedWrites=[]`, `pageErrors=[]`.
Модельные contribution-status/contribution-scope, optional-row-tags и6malformed
optional summary tests PASS. ChatGPT image config/live provider/editing support PASS.
Первый r1 остановился на некорректной проверке программного фокуса после мыши;
runner исправлен на настоящий Tab/Shift+Tab, приложение от этого не менялось.

Дополнительный installed navigation-race (`checks-r3/r4`) выявил собственный дефект:
boundary после final disconnect корректно освобождал sources (0), timers очищены,
но реактивный сброс reportingOwner вызывал отложенный Lit updated и повторно создавал
пустые недиспознутые controllers у отключённых slots. Диагностика в r4/result.json:
boundaryConnected=false, sources=0, у slots connected=false/timer=false, controller
disposed=false/records=0. Этот результат не выдан за PASS и assertion не снят.

Минимальная коррекция: ContributionSlot.updated возвращается, если isConnected=false.
Reconnect по-прежнему запускает прежний connectedCallback/requestUpdate(context).
UI-only2.3.18 подготовлена в `artifacts/wish10/release-r4/git-worktrees`, backend
побайтно тот же verified original2.3.17; запущен штатный scoped update UUID
`a3dba3b9-afca-4144-a6df-aa7e8060b29b`. Её установка/финальные проверки ещё не подтверждены.

Один завершающий концепт получен через confirmed ChatGPT Images runtime,
openai/gpt-image-2, prompt строго «Улучши UI». Вход — screenshot настоящего installed
UI с browser-only ошибкой (`checks-r2/fixture-plugin-final.png`), не реальный отказ
backend. `artifacts/wish10/ui-concept.png` показан нативно. Полезное предложение:
разместить UI-003 retry справа внутри алерта, сохранив диагностику/last-success.
Крестик скрытия действующей ошибки, лишние рамки/тени и переоформление списка не
переносятся. Из концепта автоматически ничего не реализовано.

Scoped update2.3.18 UUID`a3dba3b9-afca-4144-a6df-aa7e8060b29b` снова отказал на
collection старого поколения: Failed / Prepared / Blocked2.3.17, новая не загружена.
Новое изолированное исходное изменение — только guard disconnected update и версия;
backend сохранён. BSR-39fe55b1d57f8b9093edb93abed928c7 описывает тот же maintenance
симптом; root cause не объявляется исправленным. Самовольный Recover/restart этого
нового UUID не выполнялся: требуется отдельно согласовать повторный короткий
restart repair для окончательной2.3.18. UI2.3.17 имел основной PASS, но не полный
lifecycle PASS; task/finish не закрывались.
