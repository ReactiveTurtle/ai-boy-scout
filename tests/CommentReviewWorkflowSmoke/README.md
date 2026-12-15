# Ответы на замечания и согласованные правки

Из корня репозитория под общей блокировкой:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'npm.cmd run build:todo-graph; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; node scripts/build-plugin-ui.mjs artifacts/plugins-development; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet publish src/Plugins/GitChanges/GitChanges.Plugin.csproj -c Debug -o artifacts/plugins-development/git-changes; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet run --project tests/CommentReviewWorkflowSmoke -- --browser'
```

Остальные независимые fixture-пакеты в `artifacts/plugins-development` должны быть
заранее собраны штатным `scripts/publish-plugins.ps1` под той же блокировкой.
Адресная публикация выше — сборка test package, не установка в локальное приложение.

Настоящие Git/HTTP/SQLite/plugin journal и штатный DevelopmentAssignmentDriver;
контролируемые reviewer/executor transports **не являются живой LLM**. Executor
вносит настоящую ограниченную запись только в собственный fixture `review.txt`.
Проверяются отказ старому ответу, индивидуальный запуск, human/AI provenance,
Reply/Reject/Accept/replay, сохранение unrelated/HEAD/index, directory mutex,
guard после постановки и host restart без повторного input/создания чата.
Stop использует operation.Token штатной регистрации, как настоящий worker;
проверяется реальная остановка только своего accepted assignment.

`browser.mjs`: видимый Google Chrome, start-maximized/viewport:null; настоящий
single-review → человеческий Reply с lost acknowledgement/replay/reload → Reject
без edits → Accept/штатный worker/result/реальная fixture-запись. Широкое/узкое окно,
125% rem typography, draft и один job/assignment. Все мутации только isolated fixture.
Дополнительно: все карточки открыты, deep link не требует раскрытия;
черновик обсуждения переживает чтение другой карточки и reload.
Пользовательский длинный текст16px/400 и абзацы,
отдельный блок «Ответ ИИ», актуальность строки в исходном месте до правки
и её неактуальность после реального accepted edit. Никакого auto-resolve.

Результаты и PNG: `artifacts/comment-review-workflow/<id>/`. Наличие тестового
сценария или успешной сборки не означает PASS; конкретные доказательства — `result.json`
и `browser-result.json` завершённого запуска. Installed/native-model проверки отдельны.

## Populated owner reload

Opt-in `--reload` runs six actual GitChanges collections after this suite's populated
comments/reviewer/Reply/Reject/Accept/Stop paths. It reads comments, detail, replies
and discussion, replays the exact prior acceptance without a new assignment, and
compares the complete returned history after every reload. It requires
`--git-changes-package <explicit-clean-package>`: selected packages are cloned into
the new owned fixture output before any manifest version mutation. The source
catalog and installed application are never modified.

It also checks selected single-comment and unfiltered bulk reviewer scopes, and
all three pagination APIs with absent/MaxValue/1/0 cursors: equivalent full pages,
exclusive empty pages, unfiltered totalCount and rejection of nonpositive cursors.

```powershell
$env:PLUGIN_MIGRATION_DUMP_TOOL = '<absolute-path-to-installed-dotnet-dump.exe>'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'dotnet run --project tests/CommentReviewWorkflowSmoke -- --plugin-catalog artifacts/plugin-discovery/packages-a7e4-final-89b3 --git-changes-package artifacts/commit-status-ui/redesign/packages-c83a6f/git-changes --reload'
```

The optional diagnostic captures only this fixture's own PID on collection failure;
no production memory, cache clearing or collection-check bypass. Evidence is
`populated-reload.json`, or `populated-reload-failure.json` and `owned-unload.dmp`.

Проверка вкладки «Замечания» в установленном приложении без создания замечаний,
запуска ИИ и правок (разрешён лишь read-only POST `/line-sources`):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'node tests/CommentReviewWorkflowSmoke/remarks-ui-live.mjs'
```

Видимый Chrome wide/narrow/125%, раскрытие карточки, фильтр и искусственно
задержанное обновление. PNG/JSON: `artifacts/remarks-ui/installed/`.
`--before` сохраняет исходный экран без assertions новой компоновки.
Закрытие/повторное открытие и пустой фильтр проверяются отдельно в isolated fixture
основным `browser.mjs`; реальные пользовательские замечания live-проверка не закрывает.

В `result.json` сохраняются высоты toolbar/empty state и направление empty block.
Для отдельного baseline можно задать `REMARKS_UI_OUTPUT`; этот каталог не меняет
продуктовые данные.

## Компактный список (ITR-003)

`compact-list-browser.mjs` автоматически запускается основным `--browser` после workflow.
Тот же сценарий в установленном приложении (без реальных mutations):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'node tests/CommentReviewWorkflowSmoke/compact-list-browser.mjs'
```

Выбирается существующий worktree с несколькими открытыми замечаниями. Сценарий
никогда не создаёт их в пользовательской БД. Можно передать четыре аргумента:
`<base-url> <project-id> <directory> <output>` для собственного isolated fixture.

Проверяются: compact toolbar, полный текст комментария и точная сохранённая цитата кода
без обрезания уже в списке, немедленно видимые ответ/действия без раскрытия карточки,
клавиатура, задержка профиля без блокирования списка, ошибка профиля
с видимым путём исправления и локальным retry, отсутствие модели и вход в настройки,
независимые действия/навигация во время обновления, wide/narrow/125% и размеры шрифтов.
Первое чтение имеет локальный loader; повторное чтение не мигает loader и сохраняет
данные/навигацию/last-success время. Проверяются delayed/failed refresh, отсутствие
fake empty/time при initial load и локальный retry после HTTP503. Время меняется
только при применении успешного ответа, не при старте или ошибке запроса.
Медленная/ошибочная/незаданная настройка подставляется только в HTTP-ответ браузеру;
настоящие профили не меняются. Все API writes, кроме read-only `/line-sources`, запрещены.
PNG и `compact-result.json`: `artifacts/remarks-ui/compact-installed/` либо fixture output.

## Код рядом с комментарием (ITR-006)

Основной fixture добавляет отдельные untracked `example.ts`/`example.xml` и настоящие
замечания к ним. Код не исполняется и не попадает в пользовательский проект.
Компактный script дополнительно проверяет точный многострочный текст/номера строк,
TS/XML token highlighting, отсутствие исполнения unsafe-looking markup, видимые
кнопка копирования. По уточнению26.11.2026 исходный код расположен перед комментарием,
а кнопка «Контекст» удалена: проверяется её отсутствие, а не исторический click/retry
контекста из ITR-006. История/сохранённые snapshots и reviewer guards не удаляются.

Clipboard API подменяется только внутри тестового browser context: проверяются
pending/duplicate guard, exact `writeText(original)`, success, отказ и retry.
Системный буфер пользователя не читается и не перезаписывается; реальный paste
в стороннее приложение этим тестом не подтверждается. Для installed используется
тот же script без создания замечаний и API writes, только существующие цитаты.

## Read-проекция источника (ITR-007, без подключения общего экрана)

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'node tests/CommentReviewWorkflowSmoke/source-contract-test.mjs; if ($LASTEXITCODE -eq 0) { node src/TodoGraph.WebApp/node_modules/typescript/bin/tsc -p src/TodoGraph.WebApp/tsconfig.app.json --noEmit }'
```

Адресная проверка нового UI-протокола: проект/directory/epoch, точный полный текст,
отдельное local/remote closure, copy только разрешённых UI-полей без plugin-owned
identity/HTML/команд, malformed update целиком без потери предыдущего снимка,
адресные панели, duplicate refresh и disposal с поздним completion.
DOM/lifecycle здесь **test double**, не настоящий браузер и не подключённый GitLab.
Этот PASS сам по себе не доказывает единый экран, disabled enforcement в loader,
работу source-owned форм или совместимость с изолированным backend lifecycle.

## Общий перемешанный список (ITR-008)

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'node tests/CommentReviewWorkflowSmoke/source-contract-test.mjs; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; node tests/GitLabCommentsPluginSmoke/comment-code-test.mjs; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; npm.cmd run build:todo-graph; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/publish-plugins.ps1 -Output artifacts/plugins-development -Configuration Debug; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/CommentReviewWorkflowSmoke -- --browser --unified }'
```

Дополнительно запускается `unified-browser.mjs` в том же настоящем host с SQLite,
local/GitLab plugin API и штатным loader. Внешний GitLab — отдельный изолированный
GET fixture; реальные пользовательские данные/сеть не используются. Фактические
local-status/host-close/project-disabled действия выполняются только в fixture.
Проверяются: реальные чередующиеся источники в одном списке, один общий filter и toggle,
remote resolved отдельно от local Done, полнота Markdown, source-owned reply draft,
сохранность DOM/ввода при чтении/ошибке/независимом toggle, отдельные закрытия,
project disabled/re-enabled без потери ID/marks, wide/narrow/125%. Внешние write-запросы
GitLab запрещены и считаются сервером fixture; новый ИИ не запускается.
Результат/PNG: `artifacts/comment-review-workflow/<id>/unified-*`.
Для адресного debug этого же combined сценария после полного прохода старых browser
checks допускается `--browser --unified-only`: HTTP/native guards по-прежнему выполняются,
но отдельные `browser.mjs`/`compact-list-browser.mjs` пропускаются. Это не полная regression.
При постановке controlled read gate тест останавливает только timer своего fixture
custom element и запускает тот же explicit read; после reload обычный timer возвращается.
Route handler завершается до unroute; ошибки teardown сохраняются отдельно, не маскируют
исходный assert. Подгрузка source presentation проверяется через окно1→50 без API writes.

После штатного **full update** (manifest меняется) — только чтение уже привязанного MR:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'node tests/CommentReviewWorkflowSmoke/unified-installed.mjs'
```

Target по умолчанию — существующий `artifacts/gitlab-comments/installed/target.json`.
Можно передать `<project-id> <directory> <output> [playwright-module]`. Сценарий откажет для непривязанного
MR, чтобы не инициировать автоматическое подключение/изменение пользовательской БД.
Фильтрация и UI toggle не пишут в API; все реальные команды (кроме read-only
`line-sources`) блокируются. Clipboard подменён в браузерном контексте.
Для quote с `state=loading` дополнительно проверяется фактический Queued/Checking
либо pending source request: отсутствие excerpt само по себе не разрешает показывать
бесконечный спиннер вместо состояния недоступности.
Результат/PNG: `artifacts/remarks-ui/unified-installed/`. Факт наличия сразу обоих
источников в выбранных live-данных отражается отдельными localItems/gitlabItems;
реальное чередование при обоих источниках гарантирует изолированный fixture, а не
создание выдуманных пользовательских замечаний для скриншота.

## Уточнения26.11.2026 (ITR-009–012)

Карточка: source icon/color/label → exact original code → full human comment → latest
AI answer/status → actions. Нет раскрытия карточки, кнопки «Контекст» и зависимости
от предварительного выбора карточки. Отдельно показываются «У нас: открыто/закрыто»
и внешний GitLab-статус. Проверяется контраст source labels>=4.5, различие иконок и
цветов, DOM+visual order и наличие сохранённого AI answer без клика. Исторический
viewport density>=2cards заменён полнотой inline ответов: длинный ответ нельзя
обрезать ради устаревшего критерия свёрнутого списка.

`unified-installed.mjs` больше не кликает выбранную вкладку после goto(tab=comments).
Независимая route regression проверяет direct / настоящий click / reload:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'node tests/CommentReviewWorkflowSmoke/direct-entry-installed.mjs C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs'
```

Playwright module — явный существующий локальный installation path, не переносимая
зависимость репозитория. Для C# fixture поддержан `--playwright-module <path>`;
браузер остаётся видимым Google Chrome, viewport:null. State сохраняется до screenshot,
ошибки screenshot записываются отдельно и не маскируют failing direct-entry assertion.
Artifacts route regression: `artifacts/remarks-ui/direct-entry/`. Новые presentation
screenshots пишите в отдельный output (например `artifacts/remarks-ui/code-first`),
не перезаписывайте уже отправленные PNG под их RequestId.

## Открытые двухколоночные карточки (ITR-013–014)

Optional `createRemarkCardPanel(key, 'answer' | 'actions')` проверяется в
`source-contract-test.mjs`: legacy factory не получает новые виды; split-панели
адресны, не переиспользуются и не могут оборачивать другую управляемую панель.
Host освобождает обе панели; controller/черновики остаются у источника.

`unified-installed.mjs` проверяет geometry всех карточек: код→комментарий слева,
ответ справа, действия ниже обеих колонок; узкий экран складывает их вертикально.
На существующем GitLab-замечании открывается только browser-local черновик,
подставляется HTTP503 чтения, проверяются идентичность обеих панелей и редактора,
сохранность текста и восстановление чтения. Текст очищается без отправки;
настоящие API writes по-прежнему запрещены. Wide/narrow/125%, saved answer,
источники, независимые статусы, copy и общие фильтры остаются обязательными.
Передайте новый output, например `artifacts/remarks-ui/two-column`.

Согласованный follow-up концепта (ITR-015/016): `unified-installed.mjs` также
проверяет расстояние local actions→metadata<=12px и отсутствие paragraph margin
в wide/narrow/125%, сохранность пути и шрифт>=14px. `two-column-local-footer-wide.png`
и `two-column-local-footer-narrow.png` показывают итоговые metadata/editor.
Placeholder textarea проверяется отдельно от прежнего aria-label и пустого draft;
native `browser.mjs` проверяет прежний Reply/Reject/Accept с тем же placeholder.
Для нового результата используйте output `artifacts/remarks-ui/concept-followup`.

## Единый локальный диалог рядом с комментарием (ITR-017)

`browser.mjs` и `unified-installed.mjs` проверяют, что local discussion/composer
находятся в answer column, а не в полноширинном footer. По уточнению человека default —
«Текущее состояние»: последний разбор и последнее исправление, без всех старых попыток.
Явная кнопка «История диалога · N» показывает полную адресную цепочку; это не accordion.
В истории каждый сохранённый AI answer показывается один раз в группе
`data-reply-sequence`; Reply/Reject/Accept/results проверяются по исходному
request.replySequence/RequestId. Группы хронологические; composer следует за ними,
старый details с цитатой ответа отсутствует. Последний ответ проецируется в current
group без дублирования; недостающие ответы не сочиняются. Исполнение — отдельное
«Агент-исполнитель» внутри адресного решения: status/error/summary/evidence и прежние
stop/reconcile, не только разбор ИИ. API запуска по-прежнему прежний Accept.
Полная необязательная история всех разборов остаётся по прежнему подписанному действию.
Предыдущие методы и native recovery/real bounded edit проверки не заменяются DOM-only.
Новый installed output: `artifacts/remarks-ui/inline-dialogue`.

`dialogue-state-test.mjs` проверяет настоящий ViewModel на controllable read data:
три старых принятия/остановки → последнее текущее исправление, history сохраняет всё;
старое Running/Uncertain и запрос без подтверждения не скрываются новым ответом;
старое terminal после подтверждения уходит в history; изменение latest reply не
переадресует старое исправление. Переключение сохраняет draft и не вызывает write.
Это projection test, а не замена real-host Chrome/native acceptance проверки.

Test host bootstrap (ITR-018): application workers удаляются **до** PluginCatalog.Discover
для controlled transports. После discovery повторный RemoveAll<IHostedService>
запрещён: он удалял host-owned isolated lifecycle и давал404 на реальном review API.
Плагин запускается штатным host lifecycle без изменения runtimeMode или старых DLL.

## Рабочая инструкция о выводе и самостоятельное сообщение исполнителя (ITR-019)

В `Program.cs` проверяется сохранённый row.Contract и реально переданный в
IDevelopmentExecutorAgent.RunAsync contract **до** записи fixture: новые принятые
исполнения получают требование evidence-based «Вывод по замечанию» и прежний запрет
автоматического закрытия/stage/commit/push. Это не подтверждение качества live LLM.
Browser проверяет sibling message «Агент-исполнитель» (не descendant human Accept),
цвет отличается от analysis; текущий режим/история, черновики и guards прежние.

Полная воспроизводимая подготовка без изменения установленного приложения:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/CommentReviewWorkflowSmoke/verify-prepared-verdict.ps1 -PlaywrightModule C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs -PackageDirectory artifacts/remarks-ui/prepared/git-changes-1.0.2-repeat-own-id'
```

Скрипт отказывается перезаписать уже подготовленный immutable package. Сборки и
package snapshot удерживают одну verify lock; никакой установки/обновления API.
Не выдавайте изменение prompt за исправление отдельного action-guard BSR-000447.

## Чат замечания с сохранением исходной реплики (ITR-022)

Этот срез заменяет прежний current/history default: короткий диалог показывает все
сохранённые реплики. Авторы явно подписаны «Вы», «Координатор» (read-only разбор),
«Исполнитель» (принятая правка). Системные состояния не изображаются репликами человека.
Исходное замечание/code слева не меняются; первый сохранённый разбор остаётся видимым.
Для длинного чата — первый turn, последние6предыдущих групп и текущая; старые группы
доступны через «Предыдущие сообщения». Все live/uncertain/unconfirmed операции и
последнее исполнение видны независимо от окна. Это presentation-пагинация, не новые
API и не доказательство малой latency журнала64МиБ.

`dialogue-state-test.mjs` проверяет реальные Angular ViewModel signals на40группах:
initial/human text, chronological grouping, paging, draft, live/uncertain/unconfirmed,
отсутствие writes. `browser.mjs` проверяет exact human message до и после нового
ответа/reload/lost-ack, сохранение исходного comment и первого сообщения после edits;
вопрос после correction дожидается нового read-only ответа, не только receipt.
Wide/narrow/125%/typing/explicit Accept/Stop/replay/native guards остаются обязательны.

Проверка с уже подготовленным immutable1.0.3, без пересборки/установки плагина:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'node tests/CommentReviewWorkflowSmoke/dialogue-state-test.mjs; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; npm.cmd run build:todo-graph; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet run --project tests/CommentReviewWorkflowSmoke -- --browser --unified --git-changes-package artifacts/remarks-ui/prepared/reply-after-correction-1.0.3-6cf21a/git-changes --playwright-module C:/Users/denis.aktuganov/AppData/Local/Temp/opencode/sidebar-concept-browser-82d47/node_modules/playwright/index.mjs'
```

После host-only static UI deploy — `unified-installed.mjs` с новым output. Он проверяет
первую сохранённую группу/default window/загрузку всех предыдущих реплик, exact human
text/author, composer identity/draft, исходное замечание и прежние source/read-recovery
сценарии без production model prompt или команд изменения пользовательского проекта.

## Короткий чат и оформленное исходное замечание (ITR-023)

`chat-presentation.mjs` переиспользуется main/installed scripts: role icons,
human-right/agents-left geometry, bounded transcript min(22rem,45vh), отдельные
composer/видимые decisions без скрытых меню, textarea2rows/16px на wide/narrow/125%.
Исходная local реплика оформлена note-card «Замечание» без изменения текста/абзацев
или выдуманной атрибуции неизвестного автора. Перед note остаётся точный код.
История доступна в собственном scroll-region с tabindex0; first saved turn не удалён.
ResizeObserver следует за ростом содержимого только у конца; ручное чтение вверх
не прерывается refresh, возврат — явная «К последним сообщениям». Номер последнего
предложения подписан у decisions; читая старые реплики нельзя принять старый ответ
как новый. Active Stop/reconcile не спрятаны в scroll-region.

Main browser сохраняет `chat-composer-wide.png`, `chat-composer-narrow.png`,
`chat-conversation-narrow.png`; installed — свои composer и original wide/narrow.
Операционная проверка UI обязательна: Angular build/state не заменяют её при
несобирающемся host. Independent compile blocker BSR-000454 не чинится UI-задачей.
