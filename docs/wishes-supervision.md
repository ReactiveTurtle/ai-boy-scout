# Диспетчер пожеланий: восстановление и наблюдение

## Перенос видимости в OpenCode — задача №11, выбран TUI

Пользователь согласовал сначала отдельный OpenCode-плагин с проектным ограничением,
временно сохранив установленный TodoGraph wishes1.0.2. Очередь, UUID, история и
dispatcher не мигрируются. Пользователь выбрал TUI; установлен OpenCode-плагин
boy-scout-wishes0.3.0 с компактными задачами, blocked/FIFO и переходом в существующие сессии.
11 тестов, build, actual installed RPC и полный TUI-сценарий после чистого запуска
прошли. Тестовый mouse/capture helper исправлен без рестарта общего сервиса.
Служебные строки в sidebar получили отступ по просьбе пользователя.
Web2.2.7 не загружает GUI; Desktop не проверен и не выбран для этой поставки.
Факты, ограничения и повторы — [OpenCode wishes](opencode-wishes.md).
Отдельного штатного uninstall TodoGraph wishes не найдено; отключение не удаление.

## Текущее локальное состояние —17Dec2026

Постоянный dispatcher работает независимо от TodoGraph, PID31836; очередь/сессии
сохранены. **Установлен wishes1.0.2**, API и полный installed Chrome сценарий
проверены после отдельно согласованного addressed restart repair. Исправлены
explicit DI binding и перенос подписи фильтра.1.0.1 не устанавливалась.

Исходная failed операция `62309aa4-1b6b-4faf-8fcb-0195e70e68b9` сохраняется как
Recovered/Abandoned до публикации; её не повторять. Новый checked repair journal
`artifacts/plugin-installation/542a781aa33048869a7a00eec4084d5a/update-state.json`
Confirmed/ExecutionPossible=true. File-only rollback запрещён, backups сохранены.
Host `/api/health` ok; SM-пакет остаётся локальным2.0.0.

## Владельцы и ограничения

Source 0.4.0 OpenCode wishes добавляет событийный guarded Idle consumer, не второй
dispatcher. Canonical queue owner хранит `IdleContinuations` и допускает только
active original task; ожидание человека и зависимости не возобновляет. При
`idleContinuation=wish-idle-continuation-v1` обновлённый `WatchWish` оставляет этот
сценарий ему, без legacy wait/native nudge. Доставка — только SessionManagement
conditional continuation, Unknown — original receipt GET. Контракт и source/installed
различие: [wishes-idle-continuation.md](wishes-idle-continuation.md).
Загруженные старые функции dispatcher не меняются от правки файлов: нужен отдельно
разрешённый Info/Stop/Start, без остановки workers и без retry прежних команд.

`scripts/wishes.ps1` владеет общей очередью основной копии; `wish-pool.ps1` —
единственный диспетчер с реальной singleton-блокировкой. Планировщик Windows
запускает его независимо от TodoGraph. Проектный плагин `wishes`1.0.2 только читает
публичный CLI владельца и previews сессий через `SessionManagement` /
`IExternalChatSessions`; не читает очередь напрямую и не создаёт/продолжает чаты.
Выключение плагина не выключает диспетчер или исполнителей.

### Локальное обновление результата без повторного согласования

Каноническое проектное решение владельца — **QUEUE-UPDATE-01** в
[AGENTS.md](../AGENTS.md), раздел «Постоянное разрешение на локальное обновление
результата очереди». Для текущих и новых задач boy-scout разрешены проверенные
штатные локальные обновления TodoGraph и уже подключённых плагинов в рамках задачи,
включая необходимый перезапуск API TodoGraph. Глобальные permissions не меняются.
Новые пакеты/активации, изменение прав/ownership/общего контракта, Recover/restart
repair, OpenCode/dispatcher/workers restart и push этим решением не разрешены.
Установочные проверки, FIFO, original Status при Unknown и операционная проверка
после обновления обязательны; явные ограничения конкретной задачи сохраняются.

Начальное поручение, автоматическое напоминание, dependency continuation (включая
восстановление Prepared) и **новый** correction payload указывают абсолютный путь
к AGENTS.md основной копии, а не старой копии worktree. Исполнитель читает правило
до установочных действий при старте, продолжении и восстановлении и сохраняет
границы в контексте. Напоминание не подменяет собой новое согласие человека.
Уже опубликованный correction payload/fingerprint не переписывается ради нового
текста; восстановление/Unknown используют исходную доставку и прежние guards.

Это изменение инструкций не выполняет установок и не отвечает на pending-вопросы.
Живой dispatcher держит загруженные функции: изменение source не подтверждает
применение шаблонов в нём. Для их передачи нужен отдельно разрешённый штатный
Info/Stop/Start с проверкой исходного lease и без остановки workers. Уже работающие
или waiting-сессии не считаются получившими правило без подтверждения чтения;
после обычного ответа человека сохраняются их прежние wait/resume guards.

Проверка QUEUE-UPDATE-01 (24Dec2026): policy/parser и обычное dependency continuation
с восстановлением Prepared прошли; Q2 — 77 assertions/11 собственных сценариев PASS,
включая неизменность опубликованного текста/fingerprint при смене шаблона. В Q3
подтверждены 18 assertions, в том числе фактически сформированные initial/nudge
поручения, одноразовая доставка и waiting fence. Общий Q3-прогон прерван рестартом
OpenCode на slowpause: последующие сценарии и общий terminal result **не подтверждены**.
Исходная workspace operation `967efd7bc95f4dbfbbbefde17b502b22` сохранена Unknown,
не повторялась и не переписывалась. Пользователь выбрал «Применить с оговоркой»:
применение на основании завершённых адресных проверок, без заявления полного PASS.
Исходники тестов: `tests/wishes-update-policy-smoke.ps1`,
`tests/wishes-blocked-smoke.ps1`, `tests/wishes-correction-lifecycle-smoke.ps1`,
`tests/wishes-correction-dispatcher-smoke.ps1`; все запускаются через invoke-verify.

Применение 24Dec2026: source `f8c67705ba98cf63c625f1c1f1a60ffae99e4f29` локально
FF-интегрирован в main. После адресного согласия выполнены canonical Info → Stop →
Start; прежний PID75736 завершился и освободил singleton, новый PID215756 запущен
из той же основной копии с проверенным source, свежим heartbeat и удержанным lock.
Session/worktree/branch существующих задач сохранены, workers не останавливались;
пакеты не устанавливались, вопросы/permissions не отвечались и тестовые prompts не
посылались. Состояние Degraded из-за прежней Unknown-операции №41 сохраняется —
перезапуск не является её восстановлением. Шаблоны применены к новому dispatcher,
чтение правила каждым уже работающим исполнителем **не подтверждено**. Push не было.

Автозапуск работает в интерактивной учётной записи пользователя, при входе и
периодически каждые две минуты. Требуются PowerShell7.5+, Git, установленный
OpenCode CLI и доступный сервис OpenCode. До входа пользователя выполнение не
обещается. `RestartOnFailure` дополняет периодический триггер: на проверенной
машине восстановление после crash подтвердилось именно через периодический запуск.
Не называть новую задачу в Планировщике доказательством уже работающего обработчика.

## Управление

Из основной копии (или со ссылкой `-RepositoryRoot` на неё):

```powershell
pwsh -NoProfile -File scripts/wish-pool-task.ps1 -Action Info
pwsh -NoProfile -File scripts/wish-pool-task.ps1 -Action Install
pwsh -NoProfile -File scripts/wish-pool-task.ps1 -Action Stop
pwsh -NoProfile -File scripts/wish-pool-task.ps1 -Action Start
pwsh -NoProfile -File scripts/wish-pool-task.ps1 -Action Remove
```

Имя `TodoGraph.WishPool.<hash-canonical-root>` стабильно для основной копии.
Stop/Remove сохраняют `pool.paused`, отключают scheduled task и ждут освобождения
реального lock. Они не завершают дерево процессов и не останавливают сессии.
Start — явное возобновление после освобождения прежнего lease; только он удаляет
маркеры паузы/остановки. Периодическое восстановление не снимает явную паузу.
Таймаут остановки означает необходимость повторной проверки, не permission на kill.

При передаче от ранее запущенного временного процесса: сначала Stop, затем
Install с `-NoStart`, затем Start. Дождаться свежего heartbeat, нового PID и
доказанного удержания lock. Сравнить IDs/статусы/сессии очереди до/после; назначенные
поручения повторно не создавать. Старое поведение WatchWish и его receipts не
мигрируются этой доработкой; восстановление не повторяет StartWish для active/waiting.

## Чтение состояния

```powershell
pwsh -NoProfile -File scripts/wishes.ps1 status -Json
pwsh -NoProfile -File scripts/wishes.ps1 status -Json -Limit 20 -Offset 0 -Status waiting
```

`wish-queue-status-v1` — UTF8 JSON независимо от Windows console codepage:
`observedAt`, `processor`, `supervision`/`supervisionError`, `counts`, `slots`,
`tasks`, `total`, `nextOffset`. Это проекция без описаний/секретов задач.
`list -Json` сохраняет прежний состав полей list; не передавать её секреты внешним
сервисам. Вызовы чтения не меняют durable-задачи. Queue snapshot снимается под
registry lock, а process/Task Scheduler читаются уже после его освобождения.

Running требует одновременно свежего heartbeat (не старше90секунд), занятого lock
и подходящего живого процесса. Старый PID/файл не доказывает работу. Ошибка доступа
к Планировщику — `supervisionError`, не «не установлен». Очередное наблюдение не
доказывает точной причины прошлой аварии.

## Плагин «Пожелания»

Исходники проекта: `.todograph/plugins/wishes`; `plugin.json` содержит стабильный
ID, `runtimeMode: isolated-v1`, project.tab и read-only `queue.status`. Обнаружение
manifest не разрешает исполнение. Устанавливать только явно выбранным штатным
путём с принадлежностью проекту-владельцу очереди.

UI показывает состояние диспетчера/автовосстановления, три слота и задачи.
«Назначено» — queue state, не доказательство выполнения native-сессии.
Сессии догружаются независимо, ошибка одной строки не скрывает остальные;
локальный повтор не отправляет prompt. Последний успешный список/время сохраняются
при ошибке обновления. Поллинг — раз в15секунд на открытой вкладке, без общего overlay.
Публичный backend owner budget: CLI1active/16waiting, cache3секунды/до32ключей;
previews4active/16waiting; UI — три ограниченных worker. Использованы готовые
`ConcurrencyLimiter` из framework и существующие Lit/Sass/UI-003; новых пакетов нет.

Подготовка собственного неизменяемого output (не установка):

```powershell
powershell.exe -NoProfile -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command '& ./.todograph/plugins/wishes/build.ps1 -ToolchainRoot D:/Projects/boy-scout -Output D:/Projects/boy-scout/artifacts/my-wishes-package/wishes'
```

ToolchainRoot — checkout TodoGraph с подготовленным UI toolchain. Output должен
быть новым и заканчиваться `/wishes`. Сохранить чистый пакет как original для
будущего scoped update. Installed output и source — разные каталоги.

## Повторяемые проверки

Через общий `invoke-verify.ps1` со своим неизменным SessionId:

```powershell
pwsh -NoProfile -File tests/wish-pool-status-smoke.ps1
pwsh -NoProfile -File tests/wish-pool-task-smoke.ps1
$env:WISHES_BROWSER='1'
dotnet run --project tests/WishesPluginSmoke -c Release -- '<готовый-пакет/wishes>'
```

Первые проверки используют собственные каталоги/задание Планировщика, реальный
dispatcher entry point и инертный crash fixture. Последняя — actual private
plugin host, настоящий CLI/Git в own fixture, caller-bound bridge с контролируемым
корневым SessionManagement service и видимый maximized Google Chrome (`viewport:null`).
`tests/WishesPluginSmoke/browser.mjs` сохраняет screenshot/ошибки/ответы/shadow DOM
при сбое. Результаты — `artifacts/wish-pool-status-proof`, `wish-pool-task-proof`,
`wishes-plugin/<id>/chrome`; реальные сессии не создаются и пользовательские worktree
не удаляются. Это не проверка установленного плагина или перезагрузки Windows.

При первоначальной подготовке установка нового ID была заблокирована managed SM
pair: нельзя было обойти exact restart admission неадресным restart ради стороннего
пакета. Пользователь выбрал сначала SM переход. После его проверенного завершения
и вывода старого engine из каталога blocker снят; подробности ниже.

## Локальное подключение supervision — 16Dec2026

Source checkpoint `010607e` сохранён и fast-forward интегрирован в чистую main.
Установлено задание `TodoGraph.WishPool.12FF4943075B` для `D:/Projects/boy-scout`:
graceful Stop временного dispatcher → Install -NoStart → явный Start.
Новый scheduled owner PID31836, свежий heartbeat, реальный lock, включённые
recovery policies и неизменность всех записей задач подтверждены.
Временный PID105892 завершился штатно; процессы сессий не останавливались,
TodoGraph не перезапускался, health до/после — ok.
Evidence основной копии: `artifacts/wishes-production-handoff/528a6a022f6b4f5f948d34f09636c523`.
Настоящая авария проверялась только на owned scheduled-task fixture, не production.
Перезагрузка Windows/повторный login не выполнялись.

На16Dec плагин ещё не был установлен. Private package `artifacts/wishes-package-r2/wishes`
и screenshots находятся в worktree `D:/Projects/boy-scout-wishes-supervision`;
итоговый private HTTP/Chrome proof — `artifacts/wishes-plugin/30b121a12da84243a228888e93f32cb9`.
Кириллица, независимая загрузка, local retry, сохранение last-good/time, пустой
фильтр, native keyboard activation и размеры16/14/16px проверены. Скриншоты
ключевых состояний просмотрены; установленный UI и реальные SessionManagement
previews этим fixture не доказаны. Не выдавать сохранённый пакет за публикацию.

## Установка и проверка1.0.0 —17Dec2026

Владелец source — этот репозиторий проекта TodoGraph, `.todograph/plugins/wishes`.
Source1.0.0 сохранён в `010607e491b6e71983b2405a235e48293fcc63ae`.
После FF current main23c822f пакет r2 проверен с актуальным host:
`artifacts/wishes-plugin/4436c288636443969cc0f5daf2822cce`, staging
`artifacts/wishes-compatibility/93f403a2a0a24fc7b3f009cfd4d9d69e`.
Original r2: `D:/Projects/boy-scout-wishes-supervision/artifacts/wishes-package-r2/wishes`,
fingerprint `4b671eae08bfdfe160defa892a2f562c6fd89f371d8f2d9b2511fad7c268ebaf`.

Штатный updater нового ID выполнен один раз для owner
`58fdc758-a4ff-41f7-b9c0-dae4ed019fc1`. Intent
`a701b676-fafc-4a66-95be-17e16962c33f`. Прежние пакеты/ownership и очередь не изменились;
PID31836 пережил host restart. Первое административное сравнение CLI/HTTP ложно
отказало из-за inherited OEM-декодирования native CLI в runner; отдельное read-only
чтение с `ProcessStartInfo.StandardOutputEncoding=UTF8` подтвердило точное совпадение.
Установку не повторяли и production transport не меняли.

Installed maximized Chrome1.0.0 PASS `artifacts/wishes-installed-r3/result.json`.
Проверены настоящая вкладка/навигация, real queue, независимая задержанная строка,
локальный read retry с last-good/time, фильтр, Enter,16/14/16px, отказ foreign API/UI.
SessionManagement: №4 Running, №3 Idle; №5–8 честно недоступны после удаления старых
worktree, №1/2 не previewed без рабочей копии. Сессии/решения не создавались/не отправлялись.
Скриншоты просмотрены: `wishes-final.png`, `wishes-history.png` в том же каталоге.
Они отражают состояние **до** последующего Blocked, не нынешнюю доступность API.
Повреждённые названия3/4 уже возвращает owner CLI; отдельный отчёт
`BSR-4b83e1bd29a737e3c09a60f7aa590d12`, данные не переписывались.

## Незавершённая коррекция фильтра1.0.1

Саморевью выявило перенос слова «Задачи» из-за inherited `select width:100%` в flex
label. Только локальные auto width/no shrinking/nowrap, без нового общего UI-контракта,
зависимостей, host-правок или рефакторинга. Повторное использование UI-003 сохранено;
выделять компонент для одного native select не требуется.
Новый immutable package: `artifacts/wishes-package-1.0.1/wishes`.
Private HTTP/CLI/SessionManagement budget + maximized Chrome PASS
`artifacts/wishes-plugin/8bd19ff8111e477d8fe78bae6a37afda`.

Scoped updater Info Available, затем original operation выше: Failed, runtime
Blocked1.0.0, phase Prepared. Journal:
`D:/Projects/boy-scout/artifacts/.todograph-plugin-updates/AB784D7C3CB60EF63837322216AE5B1AF9BEC04E796579094D29FC3F98F9BD34/wishes/62309aa41b6b4faf8fcb0195e70e68b9/update-state.json`.
Новый package hash `35FAC4F26B2C6BA0F98E788E54C03F076A85027A8C04ED40B84FF015EED0AB47`.
Нет повторного Update, Recover, ручного swap, обхода guards или restart после отказа.
Installed1.0.1 и исправленная компоновка на production ещё не проверены.

Повторяемый installed runner и ограничения — `tests/WishesPluginSmoke/README.md`.
Он принимает ожидаемую версию; после восстановления/обновления запускать через
invoke-verify с новым output. Версия1.0.0 не проходит новую регрессию переноса label.
Перезагрузка/login Windows и настоящий crash production dispatcher не проверялись.

## Восстановление1.0.0 и диагностика1.0.2 —17Dec2026

Пользователь подтвердил адресный Recover и штатный restart для восстановления1.0.0,
затем отдельную диагностику. Recover исходного UUID завершился Recovered; journal
Abandoned, originalHash/deploymentHash null. После повторной проверки отсутствия
managed launch owners штатный **host-only** updater выполнен из clean main23c822f,
без PluginPackagePath/повторного Update. API1.0.0 вернулся, dispatcherPID31836 и все
queue rows совпали. Restoration intent/proof:
`.agent-work/tasks/wishes-supervision/wishes-runtime-restore-state.json`.

Installed Chrome proof `artifacts/wishes-restored-r3/result.json` — основной owner
сценарий, real queue/previews, failure/retry/filter/keyboard и foreign API403.
PNG `wishes-final.png` просмотрен в OpenCode. `filterLabelLines=2` — известный
неисправленный на1.0.0 перенос, не PASS новой компоновки. Foreign UI повторно не
подтверждён: r2 остановился на пустом host-экране «Плагины недоступны», причина не
расследовалась в wishes; r3 явно ограничен `--restore-only`, `foreignUiDenied:null`.
Первый restore runner также попал в гонку last-good timestamp с уже идущим poll;
после interception он теперь дожидается завершения допущенного чтения до сравнения.

Диагностика — только own fixture, без новых реальных сессий или повторного maintenance
installed пакета. Old1.0.0 cold collector PASS `bbc75e8782324fbab302c8fbdc8595d3`.
После первого missing-route404 он Blocked `37a627242f9944f48938de1270569667`; malformed
query400 до handler `edd148ac17f54db5821ed93ead599d5e`, invalid limit до CLI
`0b82d0d9babb4bc09a7ea209b4266d3a`, queue `add0c5194b054889a89dc90f3df8e070` и session
`153eceb464dd44a9b6e89587d6bdc71d` воспроизвели тот же отказ. CLI/SessionManagement
для воспроизведения не требуются. Первый matrix runner failed при подготовке5fixture
wait records с File.Move AccessDenied; это не результат reload. Для диагностики
оставлена одна задача без ненужного wait, original full fixture по-прежнему проверяет5.

В `WishesPlugin.cs` private DI параметры не имели explicit `[FromServices]`, требуемого
`docs/isolated-plugin-runtime.md` (HTTP/JSON/collection). Owner-local коррекция только
аннотаций, не host cache clearing/обход. Candidate1.0.2 включает и прежнюю коррекцию
фильтра. Все missing/binding/invalid/queue/session после правки прошли collection;
session6последовательных поколений PASS `08493ce85b3f4b29985430f4e2323059`.
Private HTTP/CLI/budgets/Chrome PASS `e850ff3da0a142968127fabdc35bd6cf`.
Это контролируемая A/B-локализация implicit binding, не dump-доказательство конкретной
цепочки GC roots. Новых библиотек/общих контрактов нет.

Готовый immutable candidate:
`D:/Projects/boy-scout-wishes-supervision/artifacts/wishes-package-1.0.2/wishes`.
Original1.0.0 остаётся r2. Не заменять этими исходниками installed файлы вручную.
На этапе ITR-012 рабочая1.0.0 и source/candidate1.0.2 различались намеренно; до
отдельного согласия/установки исправление не объявлялось доступным. Последующая
проверенная установка описана ниже. Push по-прежнему требует отдельного согласия.

## Установленный выпуск1.0.2 —17Dec2026

Пользователь отдельно подтвердил установку1.0.2 штатным восстановительным обновлением
с restart. Source `8b03590` FF-интегрирован в чистую main; runtime package собран до
этого коммита из тех же source/manifest. Владелец source — репозиторий TodoGraph,
не установленный каталог; проектная принадлежность58fdc758 сохранена.

Штатная команда `update:todo-graph -UpdatePlugin -RestartRecoveredPluginUpdate`
использовала original recovered UUID62309aa4-1b6b-4faf-8fcb-0195e70e68b9, external
originalr2 и готовый1.0.2. Проверка repair proof выполнена до stop и повторно после
host publication до swap. Новый journal542a781aa33048869a7a00eec4084d5a:
Confirmed/ExecutionPossible=true, PreviousVersion1.0.0, Version1.0.2,
RestartRecoveredOperationId исходный. Старый код/данные — `previous-installed`.
Обычный scoped Update после восстановления1.0.0 не повторялся; guards не ослаблялись.

Чистый original **для будущего scoped update**:
`D:/Projects/boy-scout-wishes-supervision/artifacts/wishes-package-1.0.2/wishes`.
Fingerprint штатного installer:
`fc20d0ab5104dd0d2512bdf565e7882b8f856e59dc6c3340d87c8399c0f9f50f`.
Не пересобирать этот output и не подменять original installed деревом.
Installed owner/version/API, неизменность других пакетов, task projection и
dispatcherPID31836 подтверждены. Intent/proof —
`.agent-work/tasks/wishes-supervision/wishes-1.0.2-repair-state.json`.

Full installed visible maximized Chrome (`viewport:null`) PASS:
`artifacts/wishes-1.0.2-installed-r1/result.json`. Настоящая вкладка, real queue и
SessionManagement outcomes, независимая задержанная строка, read failure/last-good/time/
retry, фильтр, Enter, корректные worktree links, foreign API403 **и foreign UI refusal**.
Подпись фильтра1строка, размеры16/14/16px, горизонтального overflow нет. PNG final,
history, controlled read-error/filter просмотрены. Видимый read-error создан только
interception браузера, не production сбоем/изменением очереди.
Runner теперь сохраняет bounded network diagnostics; ожидаемые native preview errors
для удалённых worktree и отдельный Inbox503 не означают ошибку загрузки wishes.
Другие источники и причины Inbox503 этим сценарием не исследовались.

Повтор:
`powershell.exe -NoProfile -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'node tests/WishesPluginSmoke/installed.mjs artifacts/wishes-my-new-proof 1.0.2'`.
Не проверялись reboot/login Windows, crash production dispatcher, реальные SM-команды.
Удержание старой1.0.0 и исправление проверены в own6collections; дополнительный
production reload ради теста после успешной установки не запускался.
