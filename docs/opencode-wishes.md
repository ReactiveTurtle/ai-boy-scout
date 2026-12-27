# Очередь задач в OpenCode

Компактные цепочки и лимит 40 символов: [изменение 0.3.12](opencode-wishes-compact-chains.md).

## Время последнего ответа — №40 (0.3.10)

Владелец — существующий `boy-scout-wishes`; категории №24 и Done-порядок №26
сохраняются. Внутри категории — старые подтверждённые ответы выше, неизвестное
время после известных; равные времена/Unknown сохраняют ID descending. В blocked
сначала соблюдается порядок подтверждённых pending-зависимостей, затем время среди
доступных строк. Выбор сохраняется по ID, не по прежнему индексу. Прокрутка —
отдельное исправление №41; его код не дублируется здесь.

Человек отдельно выбрал **«Ограниченное чтение»** вместо платформенного расширения
сводки. Новый read-only `answerTime(directory, taskId, offset)` получает сессию из
owner-страницы, проверяет Git/location, читает ровно одно окно
`message?limit=10&order=desc&type=assistant` через публичный OpenCode API.
Время — `time.completed` последнего текстового сообщения в окне. Reasoning/tools,
создание сообщения, session updated/idle/viewed и observedAt не заменяют ответ.
Незавершённый/невалидный новый текст не заменяется более старым ответом.

`lastAnswerAt=null` означает **нет подтверждённого времени в окне**, а не отсутствие
ответов в истории. Более старый ответ может оказаться за пределами10сообщений;
обход курсоров/всего транскрипта и дополнительная durable-история не создаются.
Неизвестное время и `r` видны рядом со строкой; подробности объясняют окно и показывают
ошибку/время последнего успешного чтения. Старые значения сохраняются как last-good,
но ошибка или возраст проверки >30s не дают им вид текущей подтверждённой сортировки.

Два последовательных UI-worker публикуют результаты независимо, не задерживая
очередь/status/details. Только отфильтрованные строки с сохранённой сессией получают
чтение; после скрытия sidebar новые элементы не запускаются. Все location-инстансы,
detail и answerTime делят прежний process-wide `sessions` Reads:2active,8waiting,
32cache entries/10s. Никаких новых native prompts, FIFO/status/slots/history writes,
host/SessionManagement/AInbox изменений или новых зависимостей.

История source-проверок: **31 Node tests**, TSX parse/build PASS (original verify
`14cdc74700b2432e8c47f8b9ff24e29d`). Actual source-owner public API read собственной
№40 PASS: `artifacts/wish40-source-rpc-r1/result.json`, получен настоящий completed
timestamp, writes0. Это **не installed RPC/UI proof**. Исторический source-only
артефакт `artifacts/wish40-source-package-r1` имеет baseline version0.3.8; не устанавливать
его как новый release. Поставленный далее0.3.10 уже включает результат №41.
Controlled TUI R1 остановлен на первом Capture:
foreground guard не позволил сфотографировать тестовое окно. PNG не получен,
чужое окно не снималось; это не UI PASS. Fixture session/repo сохраняются для
повтора. Режим `--renderer-only` проверяет оставшиеся renderer assertions без
снимков/OS-ввода, явно `visibleUiPassed=false`, и не заменяет видимую UI-проверку.

Renderer R3 **PASS** (`7acd3df514dc46129207abae0ac804ab`),
`artifacts/wish40-answer-renderer-r3/result.json`: порядок6,5,3,2,1,8,7,10,9,
равные/неизвестные даты, blocked edge7→8, новый ответ/сохранение выбора,
ошибка/recovery и подробности окна. Native user messages0. Это renderer-only:
`visibleUiPassed=false`, screenshots[]. R2 не PASS: runner проверял изменение
через фиксированную задержку; R3 ждёт конкретную новую/восстановленную дату.
На той контрольной точке установка/видимый UI/existing clients оставались
незавершёнными; source-срез сохранён отдельно до интеграции №41.

После №41 main включена локальным merge `8c19a8b`: по явному ответу человека
сохранены оба документационных раздела и все answerTime/operation fixture handlers.
Прокрутка/повторное открытие №41 не заменялись.69plugin/helper tests, TSX/build PASS
(`026f30777f274fbd80b8a111a8f2a8ff`). Дополнительный safety test подтверждает ссылку
на **последний фактический** client receipt той же fixture без переписывания старого
PID: Reused/Unknown/OwnedLive/foreign по-прежнему запрещены. Source039/installed
original и candidate0310/source/stage сверены побайтово.

Merged renderer R4 PASS (`a49df47f6be349d8bf79cf48c097ab7e`),
`artifacts/wish40-0310-renderer-r4`: прежние mixed-date/Unknown/dependency/selection
сценарии на объединённом коде. Это не visible UI PASS. Visible R2
(`081d87eea90d4a5ea5f031a8f5b818db`) остановлен strict FocusOwned **до** активации:
foreground observation unavailable.11helper tests PASS, cleanup ClosedExactClient,
чужие окна/процессы и pending decisions не тронуты, PNG нет.

Штатно установлен **0.3.10**, fingerprint
`ac5c94df2670343f73d041b41fae6746b54fdd91740a5b286ef5413c9c20f384`,
`%LOCALAPPDATA%/boy-scout-opencode/wishes/0.3.10-ac5c94df2670343f`.
Установка25Dec2026 08:25:18Z по QUEUE-UPDATE-01: update request
`ae2d56049aae40efae41e000864801a1`, verify child
`bd70178a726e4ed593579065a248620a`, оба Completed/0. Точный original0.3.9 и чистый
output проверены; immutable installer изменил только прежнюю запись пакета.
Receipt — `artifacts/wish40-installed0310-receipt.json`; **не переустанавливать**
при восстановлении. OpenCode/dispatcher/workers restart/reload/Recover не выполнялись.

Actual installed RPC PASS: `artifacts/wish40-installed0310-rpc-r1/result.json`.
Проверены status/detail/answerTime, caller location binding/foreign refusal,
точные version/fingerprint и sessionID. Получено настоящее время текстового ответа
`2026-12-25T08:25:09.805Z` при чтении08:25:45Z. Реестр между чтениями не изменился,
dispatcher Running96448, forms/permissions собственной сессии0; prompts не отправлялись.
Сам по себе это API proof, не подтверждение видимого UI или всех старых клиентов.

После свежего read-only подтверждения foreground132132/Unlocked выполнены оба
видимых сценария (`77dd5fd5645d4e18be1317f5e6191854`, Completed/0):
`artifacts/wish40-0310-visible-r3` и `artifacts/wish40-installed0310-ui-r1`.
**Восемь настоящих PNG просмотрены**, visual review —
`artifacts/wish40-0310-visual-review.json`. Native maximized fixture подтверждает
смешанные/равные/неизвестные даты, приоритет блокирующей задачи, Done последними,
обновление ответа/сохранение выбора, ошибку и recovery. Actual installed UI без
injection подтверждает новый header, время/Unknown, сохранение выбора при refresh,
настоящие клавиши и подробности окна10сообщений. Тексты и действия читаются;
существующие длинные причины не переписывались (это №28). PromptsSent0, cleanup
ClosedExactClient; FocusOwned/desktop/ownership guards сохранены. Подтверждение
человеком не выводится из этих проверок. **Применение в старых клиентах проверяется
отдельно**, новый тестовый клиент его не доказывает.

Проверка уже открытого WindowsTerminal12932 (`fd1bf66f8f684eea902b4199ff0060a7`,
Completed/0) подтвердила новый header **и настоящий timestamp ответа** во вкладке
`Wish16` без reload/restart: `artifacts/wish40-existing-tabs-r1/tab-1.png`
просмотрен. Исходная вкладка восстановлена, inputSent=false/reloadPerformed=false.
Пять остальных OC-вкладок не показывают очередь и не подтверждены как boy-scout.
WindowsTerminal41324 (`Windows PowerShell`) отдельно проверен read-only без
активации/ввода/снимка (`9c361510ac6248c3a87c841979253a6d`): одна вкладка
`Windows PowerShell`, OpenCode-потомков нет; по этой инвентаризации затронутого
OpenCode UI в нём нет. Evidence — `artifacts/wish40-second-terminal-scope.json`.
Это проверка применимости, не выдуманный UI PASS скрытого окна. Во всех
подтверждённых boy-scout клиентах новый UI показан без restart/reload; остальные
проекты не активировались. После включения свежей mainfb83717 повторены70tests,
continuation11clauses/26scenarios/27unsafe mutations и PS syntax — PASS; payload
плагина не менялся, повторная установка не выполнялась.

Финальные70tests/JS syntax PASS (`27222d97351a474db386463ec7966dae`). Web GUI,
другие размеры экрана и автоматические ответы/permissions не проверялись.

Перед штатным удалением worktree сохранены package, receipt, RPC proof,8native PNG,
visual review и существующий клиент во внешнем evidence:
`%LOCALAPPDATA%/boy-scout-opencode/evidence/wish-000040-0.3.10/`.
Индекс — `release-evidence.json`, verified source commit — `09d89f9`.
Результат сохранён локально, Git push не выполнялся.

Сохраняемые runners через `scripts/invoke-verify.ps1` со своим SessionId:

```powershell
node --test opencode/plugins/wishes/test/answer-time.test.mjs
node tests/OpenCodeWishes/answer-time-rpc.mjs artifacts/my-answer-rpc
node tests/OpenCodeWishes/answer-time-tui.mjs artifacts/my-answer-ui artifacts/my-staged-package
# Повтор использует ту же собственную empty fixture session/repo без prompt:
node tests/OpenCodeWishes/answer-time-tui.mjs artifacts/my-answer-retry artifacts/my-staged-package artifacts/my-answer-ui
# При повторном клиенте той же fixture указать его фактический последний receipt:
node tests/OpenCodeWishes/answer-time-tui.mjs artifacts/my-answer-retry2 artifacts/my-staged-package artifacts/my-answer-ui --client-proof=artifacts/my-answer-retry
# Только после установки: каталог/version/fingerprint и production UI, без injection:
node tests/OpenCodeWishes/installed-rpc.mjs artifacts/my-installed-answer-rpc D:/Projects/boy-scout-wish-000040 40 --answer-time
node tests/OpenCodeWishes/answer-time-installed.mjs artifacts/my-installed-answer-ui artifacts/wish40-package-0310-r1
```

Последние команды с own40/session40 относятся к периоду существования её worktree.
После `finish` не воссоздавать старую native location/сессию ради доказательства.
Повтор контролируемого сценария из основной копии с **новой собственной пустой**
fixture, без prompt/регистрации задачи и с новым output-каталогом:

```powershell
./scripts/invoke-verify.ps1 -SessionId '<своя-сессия>' -Command 'node tests/OpenCodeWishes/answer-time-tui.mjs artifacts/my-new-answer-check "$env:LOCALAPPDATA/boy-scout-opencode/wishes/0.3.10-ac5c94df2670343f"'
```

## Сохранение прокрутки — №41 (0.3.9)

Владелец — существующий OpenCode `boy-scout-wishes`, источник по-прежнему
`opencode/plugins/wishes`; перенос №38 и сортировка времени ответа №40 сюда
не входят. Host, controller/FIFO/owner, период опроса и порядок групп не меняются.

На неизменённой установленной0.3.8 воспроизведено: настоящая мышь прокрутила
native список к №57–52, затем refresh вернул №60–55 к оставшейся выбранной №60.
Причина — Sidebar effect прокручивал выбранную строку при любой публикации
состояния, а не только при явной навигации. Evidence: `wish41-baseline-r5`;
ранние попытки с ошибками test helper не доказывают воспроизведение.

Плагин использует публичные OpenTUI0.8.1 `anchor`/`afterLayout` для сохранения
читаемой строки до/после обновления. Если выбранная задача вне экрана, якорь —
первая видимая задача, не прежнее выделение. Явные ↑↓/смена фильтра используют
`scrollChildIntoView`; после повторного открытия восстанавливается сохранённое
место чтения, а не внеэкранное выделение. Только первое открытие без сохранённого
места показывает выбранную задачу. Обычный poll этот путь не вызывает.
Выбор по ID и обычная прокрутка мышью сохраняются. Якорь
освобождается после layout и при dispose. При keyed-перестановке native-якорь
может завершиться на временном detach: afterLayout дополнительно восстанавливает
тот же ID и относительную строку по окончательной геометрии, до paint. Колесо,
нажатие на свободную область/scrollbar, явная навигация и новая публикация отменяют прежнее
отложенное восстановление. Никаких обходов host tree/DOM, новых
зависимостей, отключения refresh или заморозки данных нет.

Сохраняемые runners через `invoke-verify.ps1` со своим SessionId (при вызове
canonical wrapper из main явно установить рабочий каталог своего worktree):

```powershell
node tests/OpenCodeWishes/scroll-position-tui.mjs artifacts/my-scroll-proof artifacts/my-immutable-package artifacts/original-owned-proof
# Только после адресно разрешённой установки, read-only production UI:
node tests/OpenCodeWishes/scroll-position-installed.mjs artifacts/my-installed-scroll-proof ses_existing_owned artifacts/my-immutable-package
```

Первый runner использует настоящий maximized native TUI с owned projection,
физическое колесо и клавиши; повтор использует прежние repo/session без prompt.
Проверяет середину/конец, ручной и автоматический refresh, добавление строк и
смену статуса/порядка, сохранение выбора, явный возврат к началу и клик подробностей.
Уточнение пользователя к №41: проверяет настоящее закрытие через публичный
`session.sidebar.toggle` и повторное открытие `/wishes`, два раза из середины
и после обновления конца списка. Сравнивает видимые ID и экранное смещение
первого заголовка; это не blur, не подмена DTO и не закрытие только подробностей.
Installed runner также дополнен закрытием/открытием в середине и конце.
Физические события ограничены собственным foreground-окном; guards не ослаблены.
`terminal.ps1` запускается только отдельным `pwsh -NoProfile -File` процессом
(как делают Node-runners), не через `&` внутри verifier: AttachConsole/FreeConsole
меняют консоль вызывающего процесса. Прямой вызов теперь получает явный отказ
до AttachConsole. Положительный отдельный `-File` и отрицательный in-process
пути проверены инертным Process probe без AttachConsole и управления окнами.
Unit tests или frame assertions без просмотра настоящих PNG не считаются UI PASS.
Общий reload/restart OpenCode/dispatcher/workers и push не выполняются.

Проверенный immutable пакет: `wish41-resumed-package-r1`, версия0.3.9,
fingerprint `47f585ef053399b745713bd5ccfcb4ab99acdee7d414b4e8b3e2d9d26b32a821`.
39 тестов плагина,23 helper safety/entrypoint tests, TSX/build PASS.
Оба полных native suites PASS (`wish41-reopen-native-dpi-r1`,
`wish41-reopen-done-dpi-r1`): середина/конец, ручной и автоматический poll,
добавление/перестановка, выбор по ID, клавиатура и физическая мышь, переход в Done,
подробности, ошибка чтения и восстановление. Шесть реальных PNG просмотрены;
наблюдения — `wish41-resumed-visual-review.json`. Исправлен DPI test helper:
логическая ширина/высота шрифта приводится к физическим координатам окна;
перед вводом проверяются фактическая console grid и остаточные отступы.
Окно/viewport не меняются, focus/ownership guards сохранены.

Отдельный собственный read-only font probe ошибочно вызвал console-helper в
процессе verifier; FreeConsole помешал его финальной Git/owner-публикации.
Original request `4c6314e8efdd47c1acdd00a78789c9f6`: receipt Completed/0,
registry ранее Executing. №43 выполнил адресное восстановление завершающей записи:
`transitionBasis=TerminalCallbackOwnerDecision`, `historicalScopeProven=false`.
Исходная команда не повторялась, outcome/receipts не переписывались. Подробный
исторический контекст — `.agent-work/tasks/wish-000041/index.md`.

### Уточнение: закрыть и повторно открыть список

Пользователь явно выбрал «После повторного открытия» и «Дополнить №41»;
это не новая задача/исполнитель и не разрешение на восстановление/установку.
Устранён найденный источник неверного поведения: каждый новый
scrollbox больше не получает безусловный `revealSelection`.

Последний отрисованный viewport сохраняется внутри текущего TUI-плагина отдельно
по исходному каталогу, native sessionID и фильтру: ID пересекающих экран строк,
их относительные смещения и абсолютный offset для fallback. Public `renderAfter`
сохраняет геометрию даже если при dispose дочерние renderables уже уничтожены;
`afterLayout` восстанавливает первое сохранившееся видимое ID до paint. При
неполной пагинации/ошибке чтения целевой anchor сохраняется для retry; при полном
удалении прежних видимых ID используется native-clamped offset, не другая
выбранная задача. Пользовательская навигация/колесо отменяют отложенное
восстановление. Cache ограничен32 контекстами и32видимыми anchors на контекст;
запись использует поиск по геометрии, а не полный обход истории на каждом кадре.
Cache не содержит DTO/renderables, не хранится в реестре очереди и не обещает
сохранение после перезапуска TUI/перезагрузки плагина. Controller выбора по ID,
сортировка, owner/FIFO и период обновления не менялись.

Описанные выше проверки относятся именно к этой правке: native close/open дважды
в середине и один раз в конце подтвердили прежний первый видимый ID и его точное
экранное смещение. Штатный installer установил0.3.9 в23:36:11Z24Dec2026 по
QUEUE-UPDATE-01: original0.3.8 fingerprint, stage и source/stage bytes проверены
под deployment/build locks. Receipt — `wish41-installed039-receipt.json`;
original update `e8dafbbd344f49029c8054ff4ea95c95`, child
`f053d231a7d24167a9a41169c109bc5f`, оба Completed/0. Это не повтор установки.
Installed production proof `wish41-installed039-rpc-r1` и
`wish41-installed039-native-r1` PASS (operation
`3722105e46174f96b41a9f2af298c8c8`, Completed/0): actual status/detail RPC,
location binding/foreign refusal, ручной и автоматический poll, середина/конец,
реальное закрытие/повторное открытие и явная клавиатурная навигация.
Все восемь настоящих PNG просмотрены: прежние видимые задачи и положение
сохраняются; закрытая панель действительно отсутствует, возврат к началу доступен.
Production-задачи не менялись, promptsSent=0. Уже открытые клиенты проверяются
отдельно; новая проверочная CLI не доказывает применение обновления во всех окнах.

Инвентаризация уже открытого WindowsTerminal12932 в23:44:26Z
(`wish41-existing-tabs-r1`, operation `c1058f922d154b4f8816d1b0d5b36168`)
обнаружила шесть OC-вкладок. Вкладка `Wish 42: Восстановить SQLite native…`
показывает очередь, группы, фильтр «Все» и поэтапную историю. Inspector не
подтверждает версию TUI-кода и не проверяет в ней прокрутку; **применение0.3.9 в
этой прежней вкладке не подтверждено**. Остальные пять вкладок не показывают
очередь и не подтверждены как затронутые проекты. Второй Terminal41324 также не
проверен в foreground. Исходная вкладка восстановлена, input/reload/restart не
выполнялись. Обновление не объявляется проверенным во всех старых клиентах.

Сохранённые receipts, package, native/RPC proof и PNG находятся вне удаляемого
worktree: `D:/Projects/boy-scout/artifacts/wish41-final-039/`. Повтор установленного
сценария (из основной копии; существующая собственная sessionID, новый output):

```powershell
./scripts/invoke-verify.ps1 -SessionId '<свой-session-id>' -Command 'node tests/OpenCodeWishes/scroll-position-installed.mjs artifacts/my-new-installed-proof ses_existing_owned artifacts/wish41-final-039/wish41-resumed-package-r1'
```

## Операции Unknown — №29: установленный host 0.3.8

Существующий `boy-scout-wishes` предоставляет inspect исходной операции и отдельное
адресное решение `InterruptedUnknown`. Перед использованием — свежие capability,
owner/identity и guards, исходный request ID и контракт
[сверки операций](wishes-operation-reconciliation.md). Историческое решение владельца
не доказывает quiescence или успех исходной команды: `transitionEligible=false`
может сосуществовать с `transitionAllowed=true` / `OwnerResolution` и
`historicalScopeProven=false`. Для записи нужно отдельное явное решение человека;
после неизвестного ответа проверяют исходный ID, не повторяют POST или команду.
Ранее принятые решения по №16/21/24 не воспроизводить.

Raw owner до CLI принимает только предусмотренные ключи: для inspect `directory`,
`taskId`, `requestId`, для resolve дополнительно `expectedRevision`, `reason`,
`acceptUnknownScope`, `confirmed`. ID — 32 lowercase hex, revision — 64 lowercase
hex. Host schema проверяет типы и длины, но не hex pattern: в проверенном host
неверный тип/длина дают `rpc.invalid_input`, а nonhex правильной длины — отказ
owner. Дополнительные поля inspect в данном прогоне либо отклоняются, либо дают
полностью тот же смысл результата кроме `checkedAt`; где именно произошла
нормализация, не установлено. Это не доказательство wire-level strict rejection.

Actual FULL038: `artifacts/wish29-full038-runtime-01/result.json`, журнал
`artifacts/wish29-full038-runtime-01/journal.json`, независимая сводка
`artifacts/wish29-full038-runtime-01-review.md` и
`artifacts/wish29-full038-runtime-01-negative-proof.json`; original receipt
`artifacts/wish29-full038-runtime-01-terminal-receipt.json` — request
`a453582f41304b41b56fcbdcc47375f6`, Completed/0. Все 18 негативных resolve
имели сохранённый до RPC intent и ноль событий; кроме специально неверных revision
использовалась заведомо устаревшая revision. Задача и receipt не изменились.
Ровно одно положительное решение — на собственной инертной fixture-операции
`84ef910a429741b9ba716b1d9758261a`, с canonical owner session; original command
не выполнялась, History и receipt сохранены, outcome остаётся Unknown. OWN config
lease удалён; GLOBAL и 87 проверенных input hashes не изменились.

Проверен установленный immutable 0.3.8 с fingerprint
`c0c429d5f3a81088dbcce9a7a6612d06eb32843ebba9411a42231eb45e8ea678`;
его owner/RPC/index совпали с проверенным 0.3.6 после только CRLF-нормализации.
Рабочий source fingerprint `b05d64a9c659bfe9ca9af8eaeb90de78087850e68587e6f38183284317043927`
не равен установленному: выпуск всех его байтов как 0.3.8 не утверждается.
Установки или рестарта в этом прогоне не было; старые 0.3.6/0.3.5/0.3.4 сохранены.
UI для этого среза человеком исключён из gate и остаётся **непроверенным**;
применение во всех остальных клиентах также не подтверждено.

Сохраняемый FULL runner имеет default target `036`, `--target=038` выбирается явно.
Пример ниже — **историческая точная команда**, не инструкция повторить принятое
решение или автоматическая диагностика. Новый полный прогон создаёт OWN fixture и
записывает одно решение: нужны новое адресное разрешение человека, новый output и
свежая проверка владельца, baseline, guards и service identity. Не запускать его
как продолжение этого прогона и не выполнять npm setup ради него.

```powershell
pwsh -NoProfile -File scripts/invoke-verify.ps1 -SessionId wish29-independent-verify-91b7e6ac -Command 'node tests/OpenCodeWishes/operations-installed-rpc.mjs artifacts/wish29-full038-runtime-01 C:/Users/denis.aktuganov/AppData/Local/boy-scout-opencode/wishes/0.3.8-c0c429d5f3a81088/release.json --acknowledge-discovery-before-origin-check-and-redirects --target=038; if ($LASTEXITCODE -ne 0) { throw "FULL038 host proof failed; STOP, no replay" }'
```

Runner использует существующий официальный SDK 2.2.7 и публичный `Service.discover`,
не `ensure` и не запуск сервиса. В этом разрешённом прогоне managed discovery мог
выполнить health до проверки origin и следовать redirects; это не гарантия origin
до health и не разрешение другим агентам. Явное подтверждение этой границы обязательно;
URL `http://127.0.0.1:28894`, PID 220636 и версия 2.2.7 закреплены как identity
именно этого прогона, не постоянные значения. Не логировать секреты, не повторять
POST. Snapshot пяти committed CLI файлов сверяется с source и canonical до копирования;
сохраняются ancestor/common-Git и прочие owner guards. Перед каждым resolve нужен
durable intent; при неопределённости или ошибке включается STOP без повтора, известный
ACK сохраняется отдельно от Unknown. Прежняя unidentified offline-попытка без ID
остаётся Unknown и не переименовывается в результат этого прогона.

## Done в основном списке последними — №26 (0.3.8)

Владелец — тот же проектный OpenCode `boy-scout-wishes`; TodoGraph и dispatcher
не меняются. По умолчанию выбран видимый фильтр «Все»: выполнение → ожидание
ответа → блокировки → другие состояния → **«Завершены»**. Подпись результата
остаётся «В main»: только owner `done`, не native idle/окончание сообщения.
Внутри Done — стабильный ID descending, выбор сохраняется по ID при переходе.

Список больше не ограничивается одной owner-страницей: controller последовательно
читает `status(offset)` порциями по20, публикует каждую сразу и показывает
«Прочитано N / total». Поэтому старые Done доступны в том же списке, без фильтра
завершённых или ручного обхода страниц. Фильтры действуют на весь прочитанный список;
`p/n` заменены обычной прокруткой/`↑↓`. Нет параллельного обхода всей истории:
один status-запрос за раз, прежние process-wide lanes/cache/backpressure сохранены.
Повторные refresh coalesce; смена location/dispose отменяют исходную цепочку.
Native preview ограничен прежними тремя active и выбранной подробностью, а не
всеми историческими сессиями. Публичные RPC/owner projection/лимиты subprocess
не расширены; готовые SDK/Solid/Reads уже достаточны, новых зависимостей нет.

При ошибке следующей страницы сохраняются готовые строки и выбор, рядом видны
ошибка и локальный повтор `r`; частичный результат не выдаётся за полную историю.
На refresh прежние старые строки не исчезают до окончания чтения; удаление
подтверждается только полным успешным проходом. Время чтения — реальное owner
время первой порции, не таймер клиента. Подробности используют offset страницы,
из которой получена задача, и показывают опубликованные ветку/коммит. Открытие
существующей native-сессии остаётся явным, без prompt.

Сохраняемые runners (через `invoke-verify.ps1` со своим SessionId):

```powershell
node --test opencode/plugins/wishes/test/done-history.test.mjs
node tests/OpenCodeWishes/done-history-tui.mjs artifacts/my-done-proof artifacts/wish26-package-038-r3
# При повторе переиспользовать own fixture session/repo четвёртым аргументом:
node tests/OpenCodeWishes/done-history-tui.mjs artifacts/my-done-retry artifacts/wish26-package-038-r3 artifacts/my-done-proof
node tests/OpenCodeWishes/done-history-installed.mjs artifacts/my-installed-done-proof ses_existing_owned artifacts/wish26-package-038-r3
```

Fixtures содержат42строки/3страницы, mixed running/waiting/blocked/other/Done,
owner-переход выбранной задачи в Done, ошибку старой страницы/recovery, детали
старой задачи/commit, mouse/keyboard и отсутствие user messages. Production№18
используется только как read-only пример installed истории. Реальные задачи,
SM/delete/AInbox действия и решения29 ради проверки не выполняются.

R1 source-попытка не PASS: после восстановления чтения selected ID сохранялся,
но замена DTO-объектов пересоздавала строки и сбрасывала видимую прокрутку.
Строки теперь keyed по task ID, DTO читается реактивно отдельно; проверка повторно
использует прежнюю собственную пустую native-сессию без нового prompt/задачи.

R2 выявил обрезание группового заголовка над выбранной строкой; собственный scroll
anchor включает заголовок. R3 (`artifacts/wish26-done-tui-r3`, request
`04a6b988dfe54ebd8c8d2df0393b79cc`) прошёл весь controlled native сценарий;
5PNG просмотрены: читаемые полные названия, статусы и заголовки, commit в подробностях,
сохранённый видимый выбор после ошибки и восстановления.24Node tests/TSX/build PASS;
14recorded baseline036 owner/controller tests также PASS. R1/R2 не выдаются за PASS.

Штатно установлен immutable0.3.8 (`38d0750faa5240e0a740462d5c4dac61`):
`%LOCALAPPDATA%/boy-scout-opencode/wishes/0.3.8-c0c429d5f3a81088`, fingerprint
`c0c429d5f3a81088dbcce9a7a6612d06eb32843ebba9411a42231eb45e8ea678`.
Он совпадает с проверенным staging `artifacts/wish26-package-038-r3`.
Installer заменил только точную прежнюю запись0.3.7; index/RPC/owner/Reads сохранены.
Restart/reload OpenCode, dispatcher/workers и реальное решение29 не выполнялись.
Installed read-only status/detail RPC PASS (`artifacts/wish26-installed038-rpc`):
тот же fingerprint, caller location binding/foreign refusal, Running dispatcher
75736 без рестарта, ноль pending forms/permissions собственной сессии. Реестр
не изменился между чтениями. Installed TUI R1 не PASS: foreground guard отказал
до первого PNG. WTS подтвердил Unlocked; read-only HWND/PID-проверка установила
foreground Explorer7144, не тестовый maximized console. Guard не ослаблялся,
чужое окно не снималось. Повтор — та же native-сессия, без reinstall/prompt.
Финальные24Node+14baseline fixtures/TSX/build PASS, original request
`2c6833ac95264d9f9def512fb4f9fc44`. Применение в уже открытых клиентах ещё
не подтверждено; отсутствие foreground не выдаётся за ошибку плагина или LockApp.

Installed R2 (`6a451f025ba44a49a26293f4bb0847b4`) также остановлен тем же guard,
не timeout/Unknown и не UI PASS. Поддержан attended retry runner с дополнительным
`--wait-foreground`: до60s только read-only Inspect собственного окна, ожидая
его ручного выбора; никаких обходов SetForeground/lock screen или снижения guard.
На той контрольной точке оставались installed walkthrough и existing clients;
задача не завершалась. Installation повторять не требовалось.

После настоящего ответа «Готов — запустить проверку» canonical resume выполнен.
Installed maximized native TUI R3 **PASS** (`765ae83dc771455284998c6a18756ff9`):
`artifacts/wish26-installed038-tui-r3`;4PNG просмотрены. Все40задач доступны,
17owner-confirmed Done образуют последнюю стабильную группу. Проверены mouse,
реальная клавиатура, выбор после refresh и явный переход в исходную own-сессию
без новых user messages. №18 read-only: название/ветка/full commit видны;
native preview недоступен из-за удалённого worktree — честная адресная ошибка,
а не отсутствие истории/придуманный Done. Её сессия/worktree не пересоздавались.

Already-open WindowsTerminal12932: `wish26-existing-terminal-tabs-r2/result.json`
подтверждает новый default «Все» и «Прочитано» в существующей вкладке
«Установка и обновление плагина Transl…» без reload; исходная выбранная вкладка
восстановлена. В остальных4OpenCode-вкладках очередь отсутствовала. Read-only
inventory (`wish26-window-inventory.json`) нашёл ещё WindowsTerminal41324 только
с PowerShell, без OpenCode-вкладок; других окон OpenCode текущего профиля не найдено.
Непросматриваемые/скрытые сервисные установки и другие пользовательские профили
не объявляются проверенными. Перезапусков/закрытия вопросов/permissions не было.

Source release commit — `5a2ebc7` владельца этого репозитория; runtime файлы после
установки не менялись. Финальный сохраняемый комплект:
`%LOCALAPPDATA%/boy-scout-opencode/evidence/wish-000026-0.3.8`.
Runners остаются в Git, generated packages/runtime/секреты в коммиты не входят.
Push не выполнялся. Chrome/Web/Desktop и генерация концепта не проверялись;
поставка и UI-проверка относятся к выбранному native TUI, не TodoGraph.

## Группировка правой очереди — №24 (установлен0.3.7)

Порядок на существующей странице: свежеподтверждённое native-выполнение →
ожидание ответа/решения → заблокированные → прочие состояния. Назначение, idle,
ошибка или неподтверждённая/устаревшая активность не доказывают выполнение.
Подтверждения очереди и native должны быть не старше двух периодов опроса (30s).
Последнее успешное значение и его время сохраняются отдельно от Unknown/ошибки;
начало retry не снимает прошлую ошибку до успешного ответа.

В blocked используются только typed `pendingIds` владельца (`wish-dependencies-v1`)
для видимых строк этой страницы: блокер выше зависимой, равноправные доступные
строки сохраняют исходный порядок. Отсутствующие на странице, Unknown, legacy и
противоречивые циклические данные не создают выдуманного графа или готовности.
Новых чтений/проверок Git/изменения исходного `dependsOn` нет. Выбор сохраняется
по ID при обновлении, native-переходе и перемещении между группами. Фильтры,
история, страницы, FIFO, ownership, slots и исполнитель не меняются.

24Dec: после включения main46c48bc и разрешённого человеком устранения конфликтов
№22/24 —21 Node tests, TSX parse и build PASS. Controlled actual maximized native
TUI проверен сохранённым runner: мышь/клавиатура, running→idle→running, выделение
той же задачи, блокер5 выше зависимой8, native failure/stale/recovery, queue
last-good/error/recovery, ноль user messages. Evidence:
`artifacts/wish24-grouped-source-r4/`; четыре PNG просмотрены. Это source renderer
на own projection, **не** установленная сортировка или проверка production dispatcher.

```powershell
# Через invoke-verify со своим SessionId; четвёртый аргумент повторно использует
# уже созданную own fixture session, не создавая новую:
node tests/OpenCodeWishes/grouped-queue-tui.mjs artifacts/my-grouping-proof opencode/plugins/wishes artifacts/wish24-grouped-source-r1
```

R1/R2 PNG не засчитаны: DPI-unaware helper захватывал лишь часть экрана, вне правой
очереди. Test helper теперь использует физические координаты PerMonitorV2 и экран
собственного проверенного maximized HWND. Окно/viewport/DPI settings не меняются.
R3 диагностировал исправление, R4 повторил весь сценарий с настоящими PNG.

Предыдущий установленный baseline **0.3.6**:
`%LOCALAPPDATA%/boy-scout-opencode/wishes/0.3.6-48e52d4c541a3844`, fingerprint
`48e52d4c541a3844694b18e3b77555991eefa3a325324718f52396c26ac1fd72`.
Его семь source/manifest файлов совпадают с сохранённым owner commit `ac3c8f9`
(с нормализацией CRLF), но этот source ещё не включён в main. Он содержит UI №29;
установка source №24 на базе main0.3.5 удалила бы существующие действия, поэтому
такое обновление не выполнялось. Человек через `question` выбрал **«Установить0.3.7»**:
сохранить установленную функциональность22/29 из ac3c8f9, добавить сортировку24,
разрешить соответствующее объединение файлов, без новых реальных решений29,
36production, permissions, перезапусков OpenCode/dispatcher/workers и push.

Установлен **0.3.7**: `%LOCALAPPDATA%/boy-scout-opencode/wishes/0.3.7-7b2fa9e4bee007f2`.
Fingerprint `7b2fa9e4bee007f2c4390c0708a87b7b7ee4334ca8031513b561f7c7362131c5`.
Перед штатной CAS-установкой проверен отдельный неизменяемый staging с тем же
fingerprint: `artifacts/wish24-package-037`, его native TUI — `wish24-package-037-tui`.
Owner/RPC/index/read lanes совпадают с прежним установленным baseline (CRLF-normalized).
14 записанных owner/controller fixtures0.3.6 из ac3c8f9 проверены на mock-данных;
controller fixture адаптирован только с индексного выбора на ID. Вместе с21проверкой
очереди, TSX и build — PASS (`wish24-baseline036-regression-r1`). Новые реальные
inspect/resolveInterrupted не вызывались; original Unknown не повторялся.

Установленные read-only status/detail RPC0.3.7 PASS: `wish24-installed037-rpc`.
Actual maximized installed TUI PASS: `wish24-installed037-tui`,4PNG просмотрены:
выполнение24 первым, затем waiting; стабильный обход blocked по typed pending edges,
реальная мышь/клавиатура, выбор после refresh, существующая сессия без сообщения,
обе страницы/исторический фильтр. Длинные исходные причины остались как есть —
это отдельная №28. Не смешивать installed proof с controlled fixture.

Уже открытый WindowsTerminal12932 проверен read-only UIA-инспектором:
`wish24-existing-terminal-tabs/result.json` и `tab-1.png`. Реальная существовавшая
вкладка Wish24 показывает новые заголовки групп без reload/restart; исходная
выбранная вкладка восстановлена. В остальных4просмотренных OpenCode-вкладках
boy-scout queue отсутствовала; другие проекты не изменялись. Скрытые/недоступные
сервисы или другие пользовательские профили не выдаются за проверенные клиенты.
Общий `/api/location/reload` **не вызывался**: фактический контракт отменяет pending
forms/permissions всех loaded locations, что не входит в разрешение №24.

```powershell
# Через invoke-verify со своим SessionId, новый proof-directory:
node tests/OpenCodeWishes/recorded-baseline-tests.mjs artifacts/my-baseline-regression
node tests/OpenCodeWishes/grouped-queue-installed.mjs artifacts/my-installed-grouping ses_d778488d0ffe54HRkVNDnG5euf
# Уже открытое maximized/foreground окно: только выбор вкладок/чтение, без ввода;
# ProcessId нужно получить заново, нельзя подставлять произвольное окно:
./tests/OpenCodeWishes/inspect-open-queue-tabs.ps1 -Output artifacts/my-open-tabs -TerminalProcessId 12932
```

Финальная main3449c4e включена без конфликтов после установки; повторены21проверка
очереди +14baseline mock fixtures, TSX/build, canonical dependency-view fixture и
installed status/detail RPC0.3.7 — PASS (request `8e207577860b42d68afcb369e9eb0d41`).
Плагин повторно не устанавливался, его runtime fingerprint прежний. Source release
record: `e240c35` (эта ветка); сохранённый комплект проверок/PNG/receipt:
`%LOCALAPPDATA%/boy-scout-opencode/evidence/wish-000024-0.3.7`.
Скрытые/недоступные сервисные экземпляры и другие пользовательские профили отдельно
не проверялись; общее обновление всех возможных установок OpenCode не утверждается.

Прежний interrupted request `1311643ccc724d7297e72695328edb3b` не повторялся;
original receipt и Unknown сохранены. Уже выполненное18Dec адресное решение владельца
не повторялось. Новые проверки относятся к исправленному source и собственным fixtures.

## Source-барьер единого выпуска №22 + №29

Адресным решением согласован порядок: проверенная активация №34 её владельцем →
локальная интеграция source №22 с сохранением №34/guards → **один** общий пакет
0.3.5 и одно штатное обновление владельцем №29. Отдельный candidate №22
`0.3.5-e3d85e6c64cfe8f0` **не устанавливать**. Нижняя история candidate/прежних
предложений не является разрешением на отдельную установку или restart.

Source donor №22 — `fd96fbdab8b7711f00efbc81f477dc72f06c750f`, feature commit
`4c164aa8b049a5512e35c5b0cf392f547e069561`. При включении main сохранены
`559de56bd55e2b4176cd925bb7174c659ec5c1e4` (№34) и
`cd2640e7663f89fbdfbedaa6692df7282a9e15b7` (status-independent guards).
Два согласованных resolution сохраняют оба правила AGENTS и оба уникальных
capability `dependencyObservation` / `executorAdmission`; остальные capabilities,
Unknown/transition/admission guards не заменялись. Diff `wish-pool.ps1` против
№34 отсутствует; diff `wishes.ps1` — только extraction dependency checker №22.

Полный guarded прогон после resolution — original request
`9723e0340de84f0e80d0f2636d19e4c1`, Completed/exit0: dependency-view
`569c6a1e9d824bf7aa8a102be6b57ae8`, transition guards **196 denials**
(`Temp/opencode/queue-transition-guards-fixture-ef0493414b064d65a7b2c1dbd48ab89d`),
slots `e9327be2ea7c472ea97da3624efbf134`, blocked
`6b3820fbeca64ab2b033b3a31e2f3a2f`, lifecycle `5cf6abf34c2f43e1a599ea948e99d844`,
status `dfd7ed23000d42a9a07d29cb8990d664`, reconciliation
`1b2847cb2cdd4c36ac008d25f3d98a00`, owner-resolution
`bad797a02c6a470da7a485d8ad520fce`, original wishes smoke, **18 Node tests**, TSX
parse/build и continuation (10 clauses/19 scenarios/17 unsafe mutations rejected).
Fixtures только собственные; реальные Unknown-команды не повторялись.

Это source-барьер, **не done №22 и не доказательство установленного UI**. Остаток:
владелец №29 включает approved operation UI в тот же0.3.5, проверяет готовый общий
артефакт, выполняет единственное разрешённое обновление и применимую runtime/UI
проверку обоих изменений. До неё №22 не завершать, отдельный пакет не ставить,
не создавать обратную зависимость №22→№29 и не менять барьер/статус №29 за владельца.
Сохранённые runners/предыдущий незасчитанный sidebar proof описаны ниже.

## Единый candidate 0.3.5: операции №29 и зависимости №22

Это source candidate существующего глобального OpenCode-плагина `boy-scout-wishes`
из `opencode/plugins/wishes`, не новый плагин и не TodoGraph host. Проверенный source
HEAD `427cddbd` включает source №22 `e6166fb` и guard `cd2640`, сохраняя активацию
№34. Последнее подтверждённое GLOBAL-состояние — 0.3.4 `ef1fe7cf8f474fe4`;
combined 0.3.5 не установлен и не признан готовым. №22 остаётся deferred до
проверки установленного общего результата, не done.

В исходниках подробности выбранной задачи показывают original UUID и команду,
Unknown и историческое решение с предупреждением: история не является свежим
допуском. `i` запрашивает свежий inspect исходной операции; при нескольких операциях
сначала выбирается UUID. При доступном `LegacyScopeIncomplete` клавиша `e` задаёт
непустую причину до 2000 символов, `c` открывает подтверждение именно этой задачи,
UUID, команды и причины с принятием неизвестного scope; отмена не отправляет запись.
Исход остаётся Unknown, не PASS и не Quiescent. Решение не останавливает процессы,
не повторяет команду, не меняет статус задачи и не отправляет prompt. При
неподтверждённом ответе записи доступна только проверка того же исходного ID;
повтор записи запрещён, даже если решение пока не найдено.

Typed RPC `inspectOperation` и `resolveInterrupted` адресуют canonical owner, а не
принимают caller session: проверяются location/root, задача, сохранённая session,
worktree/branch и original request. Возможности owner проверяются заново; перед
записью выполняется свежий inspect и сравнивается `expectedRevision`, окончательные
guards проверяются canonical owner атомарно. Один общий слот inspect/decision на
репозиторий не имеет очереди ожидания; при занятости следует дождаться результата
и повторить чтение. Полный контракт и ограничения —
[wishes-operation-reconciliation](wishes-operation-reconciliation.md). Исторические
`dependsOn` сохраняются отдельно от свежих `pendingIds`/`integratedIds`; last-good
остаётся историческим, а Ready не означает начало исполнения.

Сохранённые свидетельства, а не новый запуск: 30 Node tests, TSX parse и build —
`a66d3c3bde3e437bb7e57ae857906e0b` Completed/0; actual SDK 2.2.7 import и собственный
owner→CLI fixture — `f0f6145bc39b4c6084776f9cc9b483bf` Completed/0, одно решение
Unknown и неизменный original receipt. Runtime-safety helper — 10/10,
`e75fd5e003c14384b146be0d6186dab8` Completed/0; production/test review PASS,
четыре P2 замечания закрыты. Это не полный `tsc`, не actual host RPC/schema,
не native UI PASS и не проверка установленного 0.3.5. Native r1 показал диалоги
причины и подтверждения с отменой, но ввод `y` не завершил подтверждение и resolve
не было. R2/R3 завершились отказом foreground guard до ввода и PNG после одной
renderer assertion; собственные клиенты закрыты. Реальных resolve и повторов
Unknown-команд не было. Прежний пустой sidebar — историческое наблюдение
`BSR-a829fa3899958ff0821b40d4f30225a3`, не установленная причина этого отказа.

Для оставшейся native-проверки сохранён runner через `scripts/invoke-verify.ps1`
со своим SessionId: `node tests/OpenCodeWishes/operations-tui.mjs <NEWoutput> artifacts/wish29-native-91b7e6ac-r1`.
Он использует только существующую пустую fixture session
`ses_d70d554aaffemgV5aCNf8DOtvl`, без создания новой. Перед продолжением нужны
свежие подтверждения отсутствия точных предыдущих r2/r3 клиентов, native ID и
location, пустых сообщений/pending, idle, WTS/foreground и owner guards. Проверки
кода не заменяют визуальный UI PASS. `operations-host-rpc` — preinstall fixture probe,
остановленный duplicate ID, не готовый postinstall runner; полная изоляция private
host не установлена.

Решение человека «Перенести после обновления» (`artifacts/wish29-posthost-approval.md`):
после PASS оставшихся preinstall native UI проверок и свежей проверки baseline,
ownership и guards допускается одно ранее согласованное GLOBAL обновление 0.3.4 →
combined 0.3.5; actual host RPC/schema проверяется **сразу после него**. При ошибке
posthost остановиться, сохранить свидетельства и обе immutable версии, сообщить о
непроверенной установке; автоматические повтор, rollback и restart запрещены.
Отдельный candidate №22 `0.3.5-e3d85e6c64cfe8f0` не устанавливать. Этот текст не
является новым разрешением на выпуск или принятием результата человеком.

## Актуальные ожидаемые зависимости — №22 (candidate0.3.5)

Исходники0.3.5 добавляют потребление свежих read-only `pendingIds/integratedIds`
из canonical owner с capability `dependencyObservation=wish-dependencies-v1`.
Согласован только этот срез, не новый dispatcher/status/history contract.
Правый список показывает только ещё ожидаемые IDs; подробности сохраняют исходный
список и показывают подтверждённые интеграции отдельно. Ready не означает запуск.
Unknown и ошибка чтения не затирают последнее успешное подтверждение и его время.
Контракт и owned owner fixtures — [wishes-dependencies](wishes-dependencies.md).

18Node tests и owner/dependency/status regressions PASS. TSX parse/build PASS.
Контролируемый maximized native renderer проверяет автоматическое частичное
завершение, Unknown/last-good, отказ чтения и Ready без запуска. R1 не PASS:
после снимка не восстановился input focus. R2 assertions PASS и реальные PNG
подробностей просмотрены (partial/Unknown/Ready); sidebar PNG R1/R2 пустые, поэтому
визуальная проверка списка на этих попытках **не** засчитана. R3 повторил эти
renderer assertions и owner/status/build regressions; подробности видимы, но
снимки sidebar по-прежнему пустые даже после обычного hide/show. Итог визуального
саморевью сохранён отдельно: `artifacts/wish22-dependency-tui-r3/visual-review.json`.
Это не общий visible UI PASS и не основание объявлять задачу завершённой.

Это source/owned projection, **не установленное обновление**. В production пока
0.3.4 и прежняя canonical owner projection. Для проверки0.3.5 необходимы локальная
интеграция owner source и отдельно разрешённая immutable установка выбранного
пакета; ни установка, ни раннее завершение задачи не подразумеваются этим текстом.

Read-only baseline19Dec на установленной0.3.4 дополнительно воспроизводит исходную
ошибку на настоящей №35: details показывают «Ожидает №16, №21, №29», хотя canonical
owner observation сообщает Pending «Ожидается интеграция:16,29», а №21 done.
Снимок `artifacts/wish22-installed-baseline-034/panel.png` просмотрен; реальные
задачи не менялись ради проверки. Снимок sidebar этой baseline-попытки показывает
чат без списка, поэтому он не засчитан как видимая проверка очереди.
Повтор сравнения обоих host sidebar states также не показал список на PNG:
`artifacts/wish22-baseline-sidebar-states/{toggled-sidebar,restored-sidebar}.png`.
Наблюдение записано отдельно как `BSR-a829fa3899958ff0821b40d4f30225a3`;
причина не установлена, исправления host/sidebar lifecycle в №22 не добавляются.

Сохраняемые runners через `invoke-verify.ps1` со своим SessionId:

```powershell
node tests/OpenCodeWishes/dependency-view-tui.mjs artifacts/my-new-dependency-proof
# После неудачного теста использовать уже созданную empty fixture session/repo:
node tests/OpenCodeWishes/dependency-view-tui.mjs artifacts/my-new-retry opencode/plugins/wishes artifacts/original-proof
# Только после реальной установки и canonical capability, без test injection:
node tests/OpenCodeWishes/dependency-view-installed.mjs artifacts/my-new-installed-dependency-proof ses_existing_owned
```

Fixture создаёт только собственную пустую UI-сессию без prompt/назначенной задачи;
повтор использует её же. Реальные №17/18/19 и чужие решения не изменяются.

## Одна правая очередь — №21

Пакет **0.3.4**: `%LOCALAPPDATA%/boy-scout-opencode/wishes/0.3.4-ef1fe7cf8f474fe4`.
Fingerprint: `ef1fe7cf8f474fe4951ff8e2f5562821b9275004f6bb7f8433e794778f21c710`.
Установлен штатным immutable installer с точным предыдущим target; команда restart
сервиса не выполнялась. Исходники пакета после этой установки не менялись.

**UI 0.3.4 проверен на установленном пакете.** 16 Node tests, TSX parse, build и
actual installed RPC PASS (`artifacts/wish21-v034-rpc/result.json`). После настоящего
ответа человека WTS подтвердил Unlocked; guard не обходился. Controlled immutable
renderer PASS: 28 записей, все категории, delivery Unknown отдельно от native
Unknown, delayed/error/recovery, semantic colors, восстановление скрытого sidebar,
пять PNG (`artifacts/wish21-v034-projection-r2/result.json`). Actual installed TUI
PASS: реальные keyboard/mouse в maximized native console, фильтры, обе страницы
настоящей очереди с31записью, история, только выбранные подробности, переход в другую
существующую сессию и обратно, шесть PNG, ноль новых user messages
(`artifacts/wish21-v034-installed-r2/result.json`). Ключевые PNG просмотрены: одна
правая очередь, читаемые подписи, красные blocked+причина, независимые ошибки и
исторические записи доступны. Повреждённые source-названия №3/4 остаются прежним
BSR-4b83e1bd29a737e3c09a60f7aa590d12; плагин не переписывает их.

Сохраняемый evidence: `%LOCALAPPDATA%/boy-scout-opencode/evidence/wish-000021-0.3.4-verified-ui`
(`installed`, `projection`, `rpc`, `release.json`). Старые blocked/failed попытки
не подменяют этот PASS. Фильтры и повторный запуск — в runners ниже. Никаких реальных
SM/delete/AInbox команд ради проверки не выполнялось. Результат в Chrome/Web/Desktop,
другие размеры окна и собственно инфраструктурная сверка Unknown не проверялись.

История задержки интеграции18Dec: штатный `wait` после сохранения source отказал — старый test-wrapper request
`c997095b09ea4ccba719d6b7b0284e1a` был прерван внешним timeout и остался нетерминальным
`Executing`/projected Unknown. PID отсутствует, но это не доказательство исхода.
Сохранён BSR-e220e18ad24ca677424584f504d56336; queue/lifecycle guard не менялся и
не обходился. На той контрольной точке №21 оставалась **active**, не waiting.
Для штатного завершения требовалось адресное решение владельца очереди.
Для этого пользователь поставил отдельное пожелание №29 (проверено по canonical
list); дубликат не создаётся. Это отдельная инфраструктурная проблема, не UI patch.
После UI PASS в ветку без конфликтов включена main5df588e (изменения git-worktrees
№17). Повторены16tests/TSX parse/build и actual installed RPC0.3.4 — PASS
(`artifacts/wish21-after-main-rpc/result.json`); пакет/fingerprint прежние, повторная
установка не выполнялась. Canonical `finish` из основной копии **отказал** на том же
guard. Затем canonical `block -DependsOn29` также отказал до перехода. Интеграции
ветки №21 в main на той точке не было; состояние оставалось active, не done/blocked/waiting.
Из UI PASS не следовало ни определение исхода старой команды, ни разрешение на его исправление.

После отдельного адресного согласия человека исполнитель №29 применил штатный
`resolve-interrupted` к original request `c997095b09ea4ccba719d6b7b0284e1a`:
`OperationResolutions.sequence=1`, `resolvedAt=2026-12-18T15:13:20.1428422+00:00`.
Это policy-решение `InterruptedUnknown`, `outcome=Unknown`, `historicalScopeProven=false`,
не Quiescent/PASS, не повтор теста и не ручная правка receipt. Original lifecycle
сохранён. Задача перешла в waiting; после ответа человека агент дождался освобождения
прежнего pool-2 одним ограниченным one-shot wait/resume, без второго dispatcher
или изменения чужих назначений. Canonical resume подтверждён18Dec21:04:46UTC.
В ветку включена main da12e54 с owner API и публичной проекцией №29, без конфликтов;
правила CONT-08…10 и source UI0.3.4 сохранены. Повторное resolve не вызывалось.
После включения этой main повторены continuation contract/replay19cases,
16plugin tests, TSX parse/build, `wishes-reconciliation-smoke.ps1`,
`wishes-owner-resolution-smoke.ps1` и actual installed RPC0.3.4 — PASS.
Финальный RPC: `artifacts/wish21-final-main-rpc/result.json`; version/fingerprint
прежние. Инертные owner fixtures: `artifacts/wishes-reconciliation-proof/4109bcaa78bc460da45c6cf5c81df717`
и `artifacts/wishes-owner-resolution-proof/46335a768cd643e785bf333b11c610cb`.
Копии сохранены в external evidence как `final-main-rpc`, `reconciliation`,
`owner-resolution`; проверяемые source/runners находятся в Git владельца.
ИИ-концепт не генерировался: отдельного запроса на генерацию изображения не было;
в evidence представлены только настоящие захваты native TUI.

Владелец — прежний проектный OpenCode-плагин `boy-scout-wishes`, а не TodoGraph.
Список теперь один: в `sidebar.content`. `/wishes` переводит фокус в него;
при скрытой боковой панели используется публичная команда OpenCode
`session.sidebar.toggle`, без изменения host или второго списка.

- Фильтр виден над списком: текущие, все на странице и каждый статус отдельно.
  Страницы по 20 записей доступны мышью и `p`/`n`; фильтр действует **на странице**.
  Для старых задач выберите «Все на странице» или «Историческая проверка» и нужную
  страницу. Состав production-очереди и её история не переписываются.
- `↑`/`↓` выбирают задачу с прокруткой. Клик или Enter открывает **только её
  подробности** в существующем `session.panel`. Esc или `/wishes` возвращает к списку.
  Enter/подписанное действие в подробностях открывает прежнюю сессию без prompt.
- Одинаковые подписи берутся из `taskStatus`: «Назначено» — сохранённое назначение,
  «Ожидает ответа» — ожидание человека. Подтверждённая native-активность и время
  показаны отдельно; назначение не называется выполнением.
- «Заблокировано» и причина используют semantic error (красный), а не warning.
  «Ожидает ответа» остаётся warning, «Отложено»/«Отменено» — muted.
  Зависимости, причины, FIFO/Unknown, исходная команда и следующий шаг сохранены
  в подробностях. Исчезнувшая из страницы/фильтра задача не заменяется там другой
  автоматически: показывается предложение выбрать её заново.
- Ошибка чтения сохраняет last-good и настоящее время подтверждения; повтор локален.
  Медленный native preview не скрывает готовую очередь. Ошибка native preview
  показывает Unknown отдельно от последнего подтверждённого результата.

Публичные RPC/status projection, лимиты reads/cache/workers, project/worktree
проверки и dispatcher не меняются. Три assigned-preview остаются ограниченной
фоновой подсказкой, **не ограничением числа доступных задач**. Подробности выбранной
задачи читаются отдельно. SDK/Solid/OpenTUI уже имеются; новых runtime-зависимостей нет.

### Сохраняемые проверки №21

Через `scripts/invoke-verify.ps1 -SessionId '<свой-session-id>' -Command '...'`:

```powershell
npm.cmd --prefix opencode/plugins/wishes test
npm.cmd --prefix opencode/plugins/wishes run check:tui
npm.cmd --prefix opencode/plugins/wishes run build
node tests/OpenCodeWishes/single-queue-installed.mjs artifacts/my-new-installed-proof '<existing-owned-session-in-valid-worktree>'
node tests/OpenCodeWishes/single-queue-fixture.mjs artifacts/my-new-fixture-proof '<immutable-package-path>'
node tests/OpenCodeWishes/installed-rpc.mjs artifacts/my-new-rpc-proof '<existing-project-or-worktree-directory>' '<task-id-on-current-page>'
```

Installed runner использует существующую собственную сессию, настоящие keyboard/
mouse события и maximized native TUI; проверяет отсутствие новых user messages.
Projection fixture создаёт отдельный Git root и пустую native-сессию без prompt,
но **не** production wishes, второй dispatcher или реальные build/SM/delete/AInbox
операции. Контролируемые данные содержат 28 задач, все категории, задержки и ошибки;
renderer может загружаться из точного immutable package. Её результаты не выдаются
за проверку настоящего dispatcher или installed RPC. Если foreground guard блокирует
мышь/PNG, runner сохраняет это отдельно, а не объявляет visible UI PASS.

Старый `installed-current-tui.mjs` относится к компоновке 0.3.0 и не является runner
новой правой очереди. Наличие LockApp само по себе не доказывает заблокированный
desktop: безопасная WTS-проекция — `tests/WorktreeCatalogSmoke/read-session-lock-state.ps1`.

## Предыдущая установленная версия 0.3.0 — №13


OpenCode-плагин `boy-scout-wishes`0.3.0 остаётся read-only. Добавлены blocked,
deferred/cancelled, причина и номера зависимостей, FIFO position/time,
подтверждённый holder либо честный Unknown/last Shared entrant, исходные
request/command и следующий шаг. Очередь и продолжение принадлежат прежним
`wishes.ps1`/singleton `wish-pool`, не плагину. Полный owner/lifecycle контракт —
[ожидание зависимостей](wishes-dependencies.md).

Immutable package:
`%LOCALAPPDATA%/boy-scout-opencode/wishes/0.3.0-a0ee77b5a5e4fbf6`, fingerprint
`a0ee77b5a5e4fbf6c231fc90b13949f5f824aa32a85477b09542ef403cbf1644`.
13 Node tests, TSX parse и build PASS; actual installed RPC PASS, актуальная
очередь/границы/own session без writes. Actual installed maximized TUI PASS
18Dec (`artifacts/opencode-wishes-installed-tui-0.3.0-r5/result.json`): queue,
sidebar, новые фильтры, Escape и отсутствие нового user message. Три PNG
просмотрены. Предыдущие R1–R4 не PASS: Windows foreground был LockApp.

Новые blocked-состояния проверены отдельно настоящим renderer и own Git/CLI/
FIFO в `artifacts/wishes-blocked-tui-r3`, включая last-good/read retry,
независимую ошибку native preview, crash→Unknown, defer/cancel и7просмотренных PNG.
В production registry тестовые blocked не создавались; №9/10 за владельцев не
продолжались. Repo AGENTS и start/resume prompt прямо предписывают продолжать
доступную разрешённую работу той же задачи при LockApp, откладывая только UI.

Повтор installed проверки без новой сессии/prompt и без повторной установки:

```powershell
# Через invoke-verify со своим SessionId, command из корня сохраняемого checkout:
node tests/OpenCodeWishes/installed-current-tui.mjs artifacts/my-new-installed-proof ses_d7b7a0b96ffe8HBrjI3mTXaYy0
```

Source/evidence этой задачи сохраняются перед finish; финальный путь указан в
отчёте. Windows login/reboot, GUI/Web и настоящие пользовательские build/update
команды не проверялись.20 npm dev-toolchain advisories сохранены как
BSR-949970fbea7fc16115f53f4e3b2e062d; lockfile dependencies не обновлялись.

## Предыдущая установленная версия0.2.8

OpenCode-плагин `boy-scout-wishes` **0.2.8** принадлежит этому репозиторию:
`opencode/plugins/wishes`. Пользователь выбрал **TUI**. В боковой области сессии
показаны назначенные и ожидающие задачи, команда `/wishes` открывает список и
подробности с разделителями, цветами состояний и выделением выбранной строки.
Клик по задаче или Enter открывает её существующую сессию без отправки prompt.
«Выполняется» показывается только после подтверждения native-состояния сессии.

Установленный immutable package:
`%LOCALAPPDATA%/boy-scout-opencode/wishes/0.2.8-3a7364230fa454e3`.
Fingerprint: `3a7364230fa454e332c2a2614d1a5922f7df078e73d3053f5cee3a5248b51a20`.
После установки production-исходники не менялись; повторная установка не нужна.
Строки «Ещё ожидают» и «Проверено» отделены от задач пустой строкой и отступом
слева в две клетки. Это уточнение пользователя, не изменение состава очереди.

## Границы и безопасность

- Очередь, UUID, история и dispatcher остаются у `scripts/wishes.ps1` и
  `scripts/wish-pool.ps1`. Чтение — через `status -Json -Limit 20 -Offset N`.
  Плагин не создаёт вторую очередь и не отвечает/возобновляет задачи автоматически.
- Caller RPC location связывается с входным directory; общий Git common directory
  проверяется до чтения. Чужой проект получает отказ.
- Native preview проверяет сохранённый session ID и location, затем читает
  публичный API через `opencode api get`: нужных методов actual server-plugin
  context 2.2.7 нет. Credentials, provider files и БД не читаются.
- Общие process-wide lanes: Git 1 active/8 waiting, queue CLI 1/8/cache 5s,
  native preview 2/8/cache 10s; до 32 cache keys, single-flight и явный отказ
  с повтором при переполнении. Deadline subprocess/preview 20s, stdout до 2MiB.
  Последний lease отменяет работу; при reload разделяются lanes, не старые owners.
- TUI controller опрашивает только видимые contributions, сохраняет last-good
  результат при ошибке, ограничивает preview двумя workers и отбрасывает поздние
  ответы другого location. Компактный блок показывает до 3 assigned и 2 waiting.
- `review` 1–4 не исполняются и не previewed автоматически. Нет prompt/reply/
  create/resume/interrupt. Открытие сессии — только явное действие пользователя.

## Проверки — 17 Dec 2026

**11 targeted tests PASS**, build PASS, actual installed RPC 0.2.8 **PASS**:
binding/foreign refusal, сохранность очереди, native idle/последнее сообщение №9,
dispatcher Running с прежним PID31836. Результат:
`artifacts/opencode-wishes-rpc-0.2.8/result.json`.

Installed TUI 0.2.8 прошёл реальный сценарий после чистого запуска в maximized
native console, без искусственного viewport/resize:
клавиатура Down, mouse hover/open, фильтр, причина ожидания, переходы в сессии
№9/10 без новых сообщений, возврат в свою сессию, скрытие contributions на Home.
Проверены отступ и вертикальный промежуток служебных строк по реальному frame.
Результат: `artifacts/opencode-wishes-tui-0.2.8/result.json`.
Скриншоты `compact-summary.png`, `compact-hover.png`, `waiting-separated.png`,
`final.png` просмотрены: компактный блок читаем, hover выделен, список и подробности
разделены, рабочие действия сохранены. Строка «Ещё ожидают» в финальном live-прогоне
не отображалась: обе ожидающие задачи помещались. Она использует тот же inset-блок;
её live-появление при большем количестве ожиданий в этом прогоне не проверено.

Предыдущий блокер устранён без рестарта shared service. Тестовый PowerShell helper
оставался подключён к живой консоли при mouse/capture; его вывод мог перерисовывать
экран, а hover терялся между действиями. Теперь helper получает HWND собственной
консоли и отсоединяется **до** mouse/capture, не пишет текст поверх TUI. После этого
mouse hover/open прошли повторно, затем прошёл весь сценарий в новом клиенте.
Read-only `terminal.ps1 -Action Inspect` сохраняет selection flags/input mode/окно;
в новом диагностическом запуске selectionFlags=0. Причина прежнего пустого окна
PID41384 с заголовком «Выбрать» отдельно не доказана; его закрыли адресно.
Shared service, чужие процессы и native sessions не останавливались.

Runner начинает с собственной сессии и закрытой панели, отличает sidebar от
более широкой панели и не выбирает цитаты кода в левой части чата. Compact navigation
использует первую реально ожидающую задачу из read-only status, не предполагает,
что №12 обязательно waiting. Старый r7/result.json не удостоверяет текущие r7
frames/screenshots: папка содержит смешанные исторические попытки, не final proof.

Финальная копия evidence вне task worktree:
`C:/Users/denis.aktuganov/AppData/Local/boy-scout-opencode/evidence/wish-000011-0.2.8-final`.
`tui` — полный final PASS и реальные скриншоты; `rpc` — installed RPC PASS.
Предыдущий checkpoint0.2.7 сохранён отдельно, не подменяет финальные результаты.

## Воспроизведение

Все build/test/UI-проверки запускать через `scripts/invoke-verify.ps1` со своим
стабильным SessionId. Команды для `-Command`:

```powershell
npm.cmd --prefix opencode/plugins/wishes test
npm.cmd --prefix opencode/plugins/wishes run build
node tests/OpenCodeWishes/installed-rpc.mjs artifacts/opencode-wishes-my-rpc
pwsh -NoProfile -File tests/OpenCodeWishes/terminal.ps1 -Action Launch -StatePath artifacts/my-tui/client.json -ProofDirectory artifacts/my-tui
node tests/OpenCodeWishes/verify-tui.mjs artifacts/my-tui
pwsh -NoProfile -File tests/OpenCodeWishes/terminal.ps1 -Action Close -StatePath artifacts/my-tui/client.json
```

Live runner использует сохранённую сессию №9 и текущие строки 12/11/10/9;
после изменения очереди его fixtures нужно актуализировать. Он не создаёт задачи
и не отправляет prompt. Test-only driver включается лишь в owned client через
`OPENCODE_CLI_CONFIG_CONTENT` и `BOY_SCOUT_WISHES_TUI_PROOF`; обычный запуск
не должен их наследовать. Launch удаляет transient verify/update markers.
Оконные операции сверяют PID/start time/executable, foreground и maximized;
при потере foreground не вводят данные и не захватывают другое окно.
Черновик composer не очищается и не отправляется.

## Подключение и ограничения

Installer `scripts/install-opencode-wishes.mjs` создаёт собственный immutable
package и атомарно заменяет только свою точную запись глобального `opencode.jsonc`.
При несовпадении предыдущего packagePath или конкурентной правке config — отказ.
Повторная установка требует разрешённых границ; это не npm publish/TodoGraph updater.

Runtime npm dependencies отсутствуют, SDK предоставляется host. Build toolchain:
first-party MIT `@opencode/plugin` 2.2.7 и Vite 7.3.8. Runtime audit был 0;
transitive dev advisories SDK остаются, автоматический major upgrade не выполнялся.

OpenCode Web 2.2.7 в реально проверенном Chrome не загружает GUI contributions;
Desktop не проверен и не является выбранной поставкой. История с удалённым
worktree может иметь недоступный native preview; историю плагин не удаляет.

TodoGraph `wishes` 1.0.2 временно сохранён по согласованию. Отдельный штатный
uninstall не найден: existing retirement требует replacement TodoGraph plugin.
Отключение не выдаётся за удаление. Очередь и независимый dispatcher не меняются.
Push не выполнялся. Финальная интеграция задачи фиксируется штатным `wishes.ps1 finish`.
