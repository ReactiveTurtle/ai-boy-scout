# Git workspace/review smoke

Все команды выполняются из корня под общей блокировкой. Используется видимый
Google Chrome, start-maximized и viewport:null; мутации только в собственной
изолированной Git/SQLite fixture. Пользовательские репозитории не изменяются.

## Проектные разделы и панели worktree

Сохраняемый сценарий: `tests/PluginWorkflowSmoke/extension-surfaces-browser.mjs`.
Новая fixture `--extension-surfaces-only` создаёт собственные UI-only пакеты, включая
проект-владелец, чужой пакет и общую `/extensions` страницу; ничего не устанавливает
в пользовательский экземпляр. Требуются актуальные host UI и подготовленные пакеты
в `artifacts/plugins-development` (в том числе настоящий `development-chat` для
проверки доступности composer). Один защищённый запуск из корня:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'npm.cmd run build:todo-graph; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/PluginWorkflowSmoke -- --extension-surfaces-only }'
```

Проверки: несколько `project.tab`/`worktree.panel` одного пакета; видимая проектная
навигация, маршрут, breadcrumb/resume; global page; disabled/foreign без импорта JS;
медленный и ошибочный imports не блокируют соседнюю панель; адресный retry;
смена directory во время pending import, context/epoch/active и disconnected cleanup;
панели независимо от выбранного раздела; Chrome wide/narrow с реальным CDP resize,
125% typography, длинные русские подписи и достижимость настоящего chat composer.
Delayed/failed фоновые GET доступности отдельно проверяют сохранение уже
смонтированного DOM/черновика и прежнего времени успешного чтения; до новой
подтверждённой проекции новые project.tab/worktree.panel не импортируются.
Первичная неизвестная доступность остаётся fail-closed, подтверждённое отключение
удаляет содержимое. На narrow без панелей проверяется прежний overflow чата.
После извлечения встроенных «Замечаний» fixture не зависит от такой host-вкладки:
обычные `worktree.tab` имеют произвольные уникальные aliases `compat-view`/`global-view`.
Сценарий проверяет direct/late-load/reload/back/forward, явный отказ при неизвестном
и выключенном alias, отсутствие прежней Angular review/source композиции.
Реальный backend отвергает все конфликтующие пакеты до исполнения; defensive отказ
Angular от неоднозначной проекции отдельно проверяется в `tests/ProjectPluginsSmoke/view-model.cjs`,
не выдаётся за разрешённый backend-пакет или браузерный сценарий.
При одинаковом `order` (и обратном порядке деклараций) project tabs, worktree tabs,
panels и global menu проверяются на стабильный ordinal `(pluginId, slot, element)`;
pending import и re-enable не меняют относительные позиции.

Generic UI navigation проверяется тем же browser fixture: настоящий helper
`src/Plugins/UI/navigation.mjs` вызывается из вложенной кнопки shadow DOM и
передаёт произвольный alias + query/fragment. Проверяются одна history entry,
сохранность source input/остальных URL-параметров, явная причина/settings path
при недоступной или выключенной цели, запрет address overrides даже при прямом
обходе SDK, отказ скрытому и уже размонтированному источнику, отсутствие API writes.
Изолированная проверка helper/schema (не браузер):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'node tests/PluginWorkflowSmoke/navigation-sdk-test.mjs'
```

`tests/ProjectPluginsSmoke/view-model.cjs` отдельно проверяет независимую host
валидацию, `tests/RepositoryWorkspaceSmoke/view-model.cjs` — один router action,
query merge/fragment preservation, scope/epoch, unknown/disabled и in-flight guard.

Route helper сравнивает полный scope и все query values/multiplicity, не требуя
побайтного совпадения form encoding `+`/`%3A` с Angular-сериализацией `%20`/`:`.
Same-document navigation не ждёт общего `load`, поскольку sibling import в этом
сценарии намеренно остаётся pending. Регрессия без браузера:
`node tests/PluginWorkflowSmoke/navigation-url-test.mjs` через `invoke-verify.ps1`.
При ошибке дополнительно сохраняются `extension-surfaces-failure.html`, actual URL,
requested/matched route transitions, readyState/history, host tab/slot/context и
shadow DOM состояния в `extension-surfaces-failure.json`.
Отсутствующий настоящий `development-chat` теперь даёт явный preflight отказ до
Chrome, а не поздний timeout composer; подготовленный каталог должен включать его.
Смена проектного route размонтирует содержимое: удержание черновиков между
проектными разделами не обещается (в отличие от существующих worktree tabs).
Артефакты: `artifacts/plugin-workflow/<fixture-id>/extension-*.png`,
`extension-surfaces-result.json` либо `extension-surfaces-failure.json`.
Наличие сценария не означает, что он уже выполнен или приложение обновлено.

## Подтверждённый Push

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/publish-plugins.ps1 -Output artifacts/plugins-development -Configuration Debug; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/PluginWorkflowSmoke -- --push-only --browser }'
```

`PushChecks.cs` использует собственный local bare remote: подтверждение, stale local/remote
HEAD, non-fast-forward, новые/отправленные ветки, plugin disable, origin, hooks,
durable replay/Unknown, отказ на multiple URLs/credentials/неоднозначные URL rewrites.
Первая публикация проверяется с206уже опубликованными предками: они не входят
в новый состав; остаются отказ на >200 новых коммитов, stale advertised refs,
неизвестные локально remote tips и явное создание отсутствующей ветки с0новых коммитов.
Проверяет отсутствие force/тегов/upstream и сохранность config/index/working files,
в том числе при широких Git defaults mirror/followTags/autoSetupRemote.
`push-browser.mjs`: соседство кнопок, preview/явная кнопка отправки, реальный local push,
wide/narrow/125%, loading/reduced-motion, error/recovery, клавиатура.
Chrome также проверяет первую публикацию и создание ref без новых коммитов
с отдельным подтверждением, wide/narrow и реальной проверкой remote HEAD.
Результаты/скриншоты: `artifacts/plugin-workflow/<fixture-id>/push-*`.
Сеть и SSH/HTTPS credential helper на пользовательских remote не проверяются.

### Компактный Push и отдельное сравнение

В кнопке Push показана только оценка к отправке. Окно: сервер и ветка →
«Проверить перед отправкой» → конкретный список и «Отправить N коммитов».
Эта отдельная кнопка подтверждает состав/назначение без дополнительной галочки.
Открытие и preview не публикуют ветку; проверка expectedToken на сервере прежняя.
«Сравнить с родителем» и «Технические подробности» — подписанные вторичные действия.
Основная кнопка остаётся видимой при прокрутке; история не блокирует подготовку Push.
Fixture проверяет блокировку дубля отправки, закрытие/открытие во время команды,
отсутствие checkbox, independent parent delay, stale local estimate, retry,
wide/narrow/125% и создание ref без новых коммитов. Исторические требования к трём
цветным счётчикам внутри trigger и timestamp вне окна заменены этим сценарием.

Выбранный polish: первоначальные подсказки объединены в нейтральный блок;
полное имя ветки выделено и имеет подписанную кнопку копирования.
`push-copy-checks.mjs` используется source/installed сценариями: наблюдает завершение
настоящего Clipboard API write без чтения существующего системного clipboard,
проверяет отказ, повтор, клавиатуру, блокировку дубля и поздний ответ после reload.
Controlled long branch на narrow/125% проверяет переносы и отсутствие обрезания
(только presentation fixture; Git-ветка не переименовывается).
Итоговый реальный экран: `artifacts/plugin-workflow/push-installed/push-final-installed-wide.png`.

«У родителя» и «В ветке» — уникальные коммиты двух сторон относительно общей
истории; «В ветке» включает уже отправленные. «К push ≈N» — отдельная локальная
оценка по tracking refs выбранного remote (по умолчанию origin, иначе единственный).
Для существующей remote-ветки сравнивается её tip; для новой исключается история
остальных известных веток этого remote. Автоматического fetch/сетевого запроса нет.
При разных fetch/push URL, отсутствии refs/remote, неоднозначном выборе или shallow
истории вместо ложного нуля показывается «—» и путь к точной проверке в панели.
Явный серверный preview заменяет ≈N проверенным числом, но не является согласием
на публикацию. Подтверждение — отдельная кнопка отправки; серверная проверка актуальности прежняя.

`PushChecks.cs` дополнительно проверяет опубликованных предков, 3 коммита ветки
против 1 к push, ноль после push, stale cache, origin/несколько remotes, разные
fetch/push назначения и project-disabled. `push-browser.mjs` проверяет независимую
загрузку источников, задержанное/неудачное фоновое чтение без мигания,
сохранение времени последнего успеха, повтор и переход оценки в точное число.
Команда повторения — прежняя `--push-only --browser` выше; installed read-only
сценарий сверяет новый счётчик непосредственно с native Git и сохраняет screenshot
`artifacts/plugin-workflow/push-installed/push-inline-counts-toolbar.png`.
Source/installed Chrome проверяют timestamp соответствующих данных внутри окна,
отсутствие обрезания и видимость основной кнопки, включая125% размер шрифта.
Скриншот125%: `push-inline-counts-installed-125.png` в том же installed-каталоге.

Состав коммита Staged/Unstaged и его реальное итоговое дерево проверяются отдельно:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'dotnet run --project tests/PluginWorkflowSmoke -- --commit-all-only --browser'
```

Fixture содержит staged-only, unstaged-only и один путь в обеих группах. В Chrome
проверяются оба счётчика/списка, затем native `HEAD:<path>` и чистый index/worktree.

После штатного обновления — отдельная read-only installed проверка (запрещает все
API writes и даже сетевой preview; сверяет HEAD/index/refs/config):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'node tests/PluginWorkflowSmoke/push-installed.mjs'
```

Скриншоты/результат: `artifacts/plugin-workflow/push-installed/`.
Проверка дополнительно сверяет опубликованные GitCommit/PluginSupport DLL с Release
сборкой. Для разрешённого read-only preview реального `origin` задайте
`TODOGRAPH_PUSH_PREVIEW=1`; worktree можно закрепить через `TODOGRAPH_TREE_DIRECTORY`.
Это разрешает только GET preview: publishing action не выполняется,
любые API writes по-прежнему запрещены. Без переменной network preview запрещён.
Единственное разрешённое POST-чтение — `git-changes/.../line-sources` с совпадающими
projectId/worktree для существующих замечаний; остальные POST заблокированы.
Preview-mode проверяет только Push, без зависимости от соседней загрузки состава
коммита. Проверки Staged/Unstaged остаются в исходном режиме без этой переменной.
Если история живой ветки разошлась с remote, проверяется явный409отказ fast-forward
и отсутствие ложного preview/отправки, а не успешная публикация. Другие ошибки не
считаются PASS. На сбое сохраняется `push-installed-failure.png`.

```powershell
$env:TODOGRAPH_TREE_DIRECTORY = 'C:\projects\service-management\.worktrees\34756'
$env:TODOGRAPH_PUSH_PREVIEW = '1'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'node tests/PluginWorkflowSmoke/push-installed.mjs'
```

## Изменения и замечания

Адресное сохранение без patches соседних файлов (реальные HTTP/Git/SQLite,
trace и сравнительные timings на одной fixture с80соседними файлами):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'dotnet run --project tests/PluginWorkflowSmoke -- --review-file-only --browser'
```

`ReviewFileChecks.cs` сверяет canonical file version/patch/цитату, отсутствие
соседних patches в Git trace, replay/конфликт payload, stale/address/cancellation
и неизменность Git. Затем выполняются `LineRangeChecks` и `FileContextChecks`
(Parent/Staged/Unstaged, Old/New, rename/recreated, скрытые строки, лимиты).
`--browser` добавляет видимый Chrome существующего сценария сохранения замечаний.
Результаты: `artifacts/plugin-workflow/<fixture-id>/review-file-result.json`,
`review-file-*.jsonl`, `file-context-browser-result.json` и `context-*.png`.
Замеры fixture не являются обещанием того же абсолютного времени на любом проекте.

После штатного update:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'node tests/PluginWorkflowSmoke/review-save-installed.mjs'
```

Installed-сценарий намеренно отправляет заведомо неверную версию: проверяет409
на настоящем capture/save пути, неизменность истории и Git, соответствие
опубликованных DLL итоговой Release-сборке. Успешное сохранение тестовых текстов
в пользовательскую историю не выполняет; оно проверяется в изолированной fixture.
Адрес задаётся `TODOGRAPH_REVIEW_PROJECT_ID`/`TODOGRAPH_TREE_DIRECTORY`, результат:
`artifacts/plugin-workflow/comment-save-installed/result.json`.

Повтор UI после уже пройденных native проверок:

```powershell
$env:TODOGRAPH_VERIFY_SYSTEM_CLIPBOARD = '0'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'npm.cmd run build:todo-graph; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; node scripts/build-plugin-ui.mjs artifacts/plugins-development; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet run --project tests/PluginWorkflowSmoke -- --browser-only'
```

`browser.mjs` проверяет навигацию и Git controls, range save/history, manual viewed
version mark, persistent inline comments, file index/filter и отсутствие Git reload
при сохранении. `review-experience.mjs` содержит проверки delayed/lost acknowledgement,
replay с исходным requestId и сохранения изменённого черновика, Markdown и геометрии.
Markdown reply — controlled projection изолированной fixture, не вызов живой модели.

`TODOGRAPH_VERIFY_SYSTEM_CLIPBOARD=0` явно исключает чтение системного clipboard
(BSR-000380); completed write basename проверяется, read/paste не объявляется PASS.
Без переменной требуется полноценный clipboard roundtrip.

Полный native+UI прогон: вместо `--browser-only` передать `--browser`.
Скриншоты, JSON результатов и собственные fixture repositories:
`artifacts/plugin-workflow/<fixture-id>/`.

После явного подключения изменений установленный экземпляр проверяется отдельно
через `installed.mjs` (тот же invoke-verify). Скрипт блокирует API writes и сравнивает
native HEAD/index/refs/config/worktree list. Source PASS не заменяет installed PASS.

Скрытые строки и актуальность комментариев (native HTTP/Git/SQLite + видимый Chrome):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'npm.cmd run build:todo-graph; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet publish src/Plugins/GitChanges/GitChanges.Plugin.csproj -c Debug -o artifacts/plugins-development/git-changes; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; node scripts/build-plugin-ui.mjs artifacts/plugins-development; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet run --project tests/PluginWorkflowSmoke -- --file-context-only --browser'
```

`FileContextChecks.cs` проверяет +20/full, Old/New Staged/Unstaged/Parent,
неизменность canonical v1, literal filenames, rename/recreated, ограничения,
stale/version guards и server-read range save/replay. `line-relevance.mjs` проверяет
реальные read-only источники и общий helper: другую правку, вставку выше, изменение,
удаление/разрыв диапазона, ambiguous duplicates и недоступный blob.
`file-context-browser.mjs` проходит loading/error/recovery, раскрытие, сохранение
и reveal после reload, сохранение draft/viewer, поздний ответ, stale fencing,
актуальность со сдвигом и неактуальность изменённой строки, wide/narrow/125%.
`POST line-sources` — чтение текста; installed check разрешает только этот точный
project/worktree read-only запрос, остальные API mutations блокируются.

После согласованного полного обновления targeted installed-проверка:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'node tests/PluginWorkflowSmoke/installed-review.mjs'
```

По умолчанию используется ранее указанный пользователем ServiceManagement worktree;
другой адрес задают `TODOGRAPH_REVIEW_PROJECT_ID`/`TODOGRAPH_TREE_DIRECTORY`.
Результаты: `artifacts/plugin-workflow/itr040-043-installed/` (либо
`TODOGRAPH_PLUGIN_INSTALLED_OUTPUT`). Раскрываются существующий Diff и история;
проверяются +20, точная версия, нерешённые карточки, обычный текст, разделение с ИИ,
relevance и wide/narrow/125%. Скрипт не создаёт замечания, не отвечает ИИ/не принимает
правки, не читает clipboard. Все API mutations кроме точного read-only line-sources
заблокированы; HEAD/index/refs/config/status, затронутые working files и история
сравниваются до/после.
