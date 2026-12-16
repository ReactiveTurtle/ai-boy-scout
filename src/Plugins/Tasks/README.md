# Доска Jira — isolated-v1 plugin

Самостоятельный общий пакет `tasks` (меню «Доска Jira», `icon: view_kanban`).
Данные хранятся в `<Plugins:DataDirectory>/tasks`, отдельно от заменяемого кода.

## Текущий срез

## Чекбоксы показа статусов (0.1.28)

Над списком — открытая группа «Показывать статусы», можно отметить несколько
одновременно. «Все статусы» включает также будущие; «Снять всё» явно показывает
пустой выбор с подсказкой, а не все задачи. Сохранение выбора — только в браузере
(не policy Jira/проекта); при ошибке хранения выбор доступен и ошибка видна.
Устаревший сохранённый ID не пропадает молча. Порядок/цвета статусов прежние.

Private page GET поддерживает repeated`statusIds` до128ID, отсутствие=all,
`statusIds=`=none. Прежний`statusId` сохранён; смешивание old/new или empty/ID
отклоняется400. Union применяется ко всем сохранённым наблюдениям до slicing;
status counts — после assignment/query, до выбора статусов. Ответы ограничены
25строками UI, прежние cancel/epoch/polling защищают от поздних результатов.
Нет нового public agent API, host/SDK dependency, внешних запросов или прав.
Нативные checkbox+fieldset и прежние UI-003/statusBadge, без отдельной библиотеки.

Scoped update0.1.28 `a23e1617-499a-456c-86c1-5b7dfacbd6ee` Succeeded/Running.
20source/10Chrome-fixture/privateHTTP+restart PASS; actual installed read-only
Chrome выбрал Review2+INPROGRESS3, получил5из169, reload сохранил выбор и All
восстановил169. No writes/errors, реальные подписи/кнопки14px без обрезания.
Скриншот/повтор: `tests/TasksStatusSelectionSmoke/README.md`.
Это фильтр показа, **не** исключение завершающих статусов из Jira-загрузки или
автопоиска: отдельный следующий этапR003. Human acceptance ITR-007 ожидается.

## Адресное восстановление MR-чтения (0.1.27)

При ошибке inline-поиска можно создать обращение для текущих project/issue/
этапа/URL/worktree. Tasks сохраняет только контекст workflow/ответа, не вторую
копию Jira/GitLab или Inbox. AInbox через существующий IInboxChoiceRequests
владеет обращением и адресным ответом. Содержание/последствия видны до доставки;
без подтверждённого AInbox ответа локальное согласие не принимается.
Retry перечитывает только исходный контекст, rechecks account/link revision;
defer/cancel не возобновляются автоматически. Неизвестные publish/reply/resolve
сохраняют original ID. Ответ другого канала замечается worker и UI.
Это не право включить/установить плагин, сменить token или связать worktree.

Лимит восстановления:1active/0queue на generation, общий для API и worker;
worker обрабатывает один адрес за tick, bounded128 durable workflows, stop
завершает scopes/tasks и освобождает admission. Прежние MR2/Jira1 сохраняются.
Чтение status не создаёт обращений. Свои private UI POST не являются новым
agent API. Нет изменения host/dependencies/public API/SessionManagement.

Установлена0.1.27, operation `f4fb8b8c-977a-419e-98b7-44b3923a47e6`:
Succeeded/Completed/Running.19matching+29recovery source fixtures,11Chrome
fixtures, actual private HTTP/worker/restart/6collections PASS. Installed
read-only TRAVELLINE-35160→MR1023→existing exact link PASS, recovery GET loaded,
saved request absent, no real POST. Реальный AInbox/Telegram failure намеренно
не создавался: negative paths проверены на addressed fixtures. Повтор —
`tests/TasksMrLinkSmoke/README.md`.0.1.27 отклоняет неправильный MR URL до
сохранения и корректно завершает адресный retry при исчезнувшей ссылке Jira,
не подменяя это ошибкой доставки AInbox. Human acceptance ITR-006 ещё ожидается.

## Поиск по связанным MR (0.1.25)

На строке Jira — «Найти по MR», явный проект, remote links выбранной задачи,
затем «Найти worktree» у нужного MR. Публичный источник обнаруживается по
lookup/source и find; exact source branch и source repository (включая fork),
тот же connectionRevision. Jira key в названии ветки не является условием.
Кандидаты проверяются/показываются по одному, общий MR budget2 без очереди;
Jira дополнительно использует общий gate1. Автопривязки/remote writes нет.
«Привязать»/«Заменить связь» — прежний original UUID/CAS/receipt workflow;
«Уже привязан» не выполняет повторную запись. Старые данные/время сохраняются
при ошибке обновления; неподтверждённое критичное чтение блокирует сохранение.

Scoped update0.1.25 `c4e18a37-3f9f-49ac-b225-1c983a4a7c11` завершён, настоящий
read-only Chrome TRAVELLINE-35160→MR!1023→existing exact worktree PASS без изменения
связи.19source fixtures/6UI fixtures/actual private legacy-link restart PASS.
Команды/скриншоты: `tests/TasksMrLinkSmoke/README.md`;
факты/границы: `docs/research/wish-000006-jira-mr-worktree.md`.
В0.1.25 missing-owner durable AInbox recovery ещё не был реализован;
последующая0.1.27 закрывает этот срез в пределах описанных выше проверок.
Это owner UI endpoints, не новый agent API или право агента автоматически
привязывать/запускать поиск. Контракты host и зависимости manifest не расширены.

## Поиск существующего worktree и страницы (0.1.18)

Кнопка «Найти worktree с ИИ» требует явного выбора проекта, сохранённого профиля
и запуска. Context: только key/title задачи и ветки/пути каталога этого проекта.
Данные Jira/каталога не являются инструкциями; агент получает no-tools контракт
до первого prompt. Сессии только через SessionManagement. Нет файлов/коммитов,
Git/native tools, auto-link, создания worktree или начала разработки.
До5проверенных кандидатов с объяснениями; «Привязать» использует прежний Link/CAS
и актуальный каталог. Более новая ручная связь не перезаписывается.

Один активный поиск и до8ожидающих на весь tasks, durable create/submit fences,
оригинальные chat/input/model при recovery. Неизвестный create не создаёт другой
чат; если адресная привязка исходного чата не поддержана, доступны отложить/отменить
или отдельная доработка SessionManagement, не provider fallback. Ошибки идут через
сохраняемое ожидание/AInbox с локальными адресными ответами и outcome=applied.

UI доски использует `/board/jira/monitor/page?assignment=mine|previous&query=...&statusId=...&page=0&size=25`.
Поиск/статус/сортировка применяются ко всем сохранённым наблюдениям до slicing.
`page` содержит index/size/total/mine/previous/statuses (counts после поиска по
выбранному назначению, до фильтра статуса). Items/creations ограничены страницей.
Прежний полный monitor GET оставлен для существующих потребителей/диагностики,
браузер его не вызывает. UI не префетчит все страницы, polling обновляет текущую.
Это не lazy Jira polling: часовой worker и исторический registry сохранены.
Профили/слоты/API host не расширяются; новые owner endpoints не объявлены public
agent API. Агентам нет нового права запускать поиск или привязывать по своей инициативе.

0.1.18 установлена scoped updatef1877d05-47c2-440d-ae18-32f320e7a036;
owner API/managed SHA и visible maximized Chrome page/filter/recovery/candidates
проверены. Один live LLM поиск завершился в0.1.17,0.1.18 сохранила тот же результат;
автоматической production-привязки не выполнялось. Подробности/ограничения —
ITR-035/036/037; сохраняемый повтор — `tests/TasksSearchSmoke/README.md`.

## Восстановление опроса (0.1.16)

Monitor подтверждает обработку сохранённого retry/defer/cancel через AInbox
`outcome=applied` по действующему API. Прежние RetryRequested/Paused не являются
допустимыми outcomes и оставляли опрос остановленным даже после записанного ответа.
`applied` подтверждает применение команды восстановления/паузы, не свежесть Jira:
время последнего чтения меняется только после успешного чтения следующего цикла.
Адрес обращения, ответ, история и guards/CAS сохраняются. Потеря resolve ACK
проверяется повтором того же адресного подтверждения, без нового Reply.
UI/API-контракты и отдельное восстановление native worktree в этой правке не менялись.
Проверки/статус установки — ITR-033 и `tests/TasksBoardSmoke/README.md`.

## Общая доска (0.1.15)

Jira-подключение, источник, статусы, наблюдения и квитанции принадлежат общей доске,
не выбранному проекту TodoGraph. Страница сразу открывает задачи либо первый
незавершённый шаг настройки, без запроса `/api/projects`. Проект выбирается только
после явного действия привязки/создания worktree; применяется настоящая проектная
адресация, ownership/disabled и форма публичного владельца worktree. Открытие формы
не запускает ИИ/Git/исследование. Ссылки/создания и их квитанции закреплены за native
project; повтор через другой project отвергается до возврата прежнего результата.

Owner-owned cutover создаёт `jira-board.json`. Единственное прежнее подключение
переносится автоматически; при нескольких (включая незавершённое с сохранёнными
настройками) пользователь выбирает одно. Аккаунты не объединяются, недоступные
источники не пропускаются молча. Оригинальные `<projectN>.json` не удаляются и не
переписываются; локальные задачи остаются в них, не появляются на Jira-доске.
История, токен DPAPI, исходные revision/receipts, ручные связи и pending AInbox
сохраняются. Прежние browser intents импортируются один раз, с исходным адресом
и без POST; ручной повтор глобального Jira-действия использует прежнее тело/ID и
новый owner route. Native worktree intent сохраняет исходный project route.

Private UI API: `/board/status`, `/board/initialize`, `/board/jira`,
`/board/jira/{check,setup,monitor,statuses,source/filter,source/sprints}`,
`/board/jira/monitor/reply`, `/board/receipts/{requestId}` под `/api/plugins/tasks`.
Проектные Jira settings/monitor мутации теперь отвергаются, старые GET доступны
как история. Проектные worktree endpoints остаются native адресами общего registry;
local task API не менялся. Общий worker один, прежний1active/0queue Jira gate,
порции50 и расписание раз в час/ручное обновление сохраняются. Проектное отключение
не отключает общую Jira-доску, но запрещает native worktree операции этого проекта.

Срезы ниже описывают историю прежних версий. Новые проверки/состояние установки:
`tests/TasksBoardSmoke`, ITR-030/031; наличие source не означает публикации.

## Восстановление и настройки (0.1.14)

Навигация «Задачи»/«Настройки» расположена под проектом. Настройки разделены
видимыми переключателями Подключение Jira / Источник задач / Статусы и цвета;
целевые действия ведут сразу в нужную секцию. Ввод сохраняется при переключениях.
Ошибки мониторинга показываются одним пользовательским сообщением и применимыми
действиями, без дублирующих технических плашек. AInbox остаётся владельцем решений:
повтор/отложить/остановить используют прежний адресный API, не локальное согласие.
Исходный pending сверяется автоматически только чтением.404сам по себе не удаляет
его и не запускает повтор. Ручной повтор сохраняет ID; superseded revision переносит
старый intent в историю вкладки без объявления успеха и без повторной отправки.

## Частота обновления (0.1.13)

После полного цикла следующий автоматический Jira-опрос запланирован через час
от его завершения. «Обновить задачи Jira» запускает проверку вручную, не ожидая
этого срока. Порции одного цикла продолжаются сразу; ограничения доступа/пауза и
адресное восстановление сохраняются. Частый UI GET читает локальный снимок, не
обращается в Jira и не меняет время последнего успешного чтения.

## Спринты на карточке (0.1.8)

По уточнению пользователя показываем название спринта и его состояние, без нового
фильтра. На карточке видимы active «Активный», future «Будущий», closed «Завершён»;
active идут первыми. Несколько memberships не подменяются произвольно одним.
Завершённый исторический спринт не означает текущую активность, состояние берётся
из Jira, не из дат или issue status. При подтверждённом пустом/null Sprint — «Без
спринта». Старые snapshots/null metadata — «Данных о спринте пока нет»; отсутствующая
v2/неизвестный формат — адресное объяснение рядом с задачей, не ложное «Без спринта».

Reader сохраняет all-assigned discovery и ID batch refresh. На порцию внутри прежнего
shared Jira gate1active/0queued выполняются pinned myself, bounded GET `/rest/api/2/field`
и один search/issue с выбранными base fields + schema-discovered Sprint custom ID,
`expand=versionedRepresentations`. Base поля читаются из версии1, Sprint из JSON2.
Custom schema `com.pyxis.greenhopper.jira:gh-sprint`; нет фиксированного ID, поиска по
переведённому label, зависимости от board или legacy Java-string parser. Неоднозначное
поле показывает unknown, не guessed field. HTTP/schema failure сохраняет прежний
monitor workflow/AInbox; UI GET не инициирует Jira запрос или автоматический retry.

Metadata принадлежит прежнему snapshot tasks, optional addendum;64sprints/issue,
имена512symbols, allowed3states, прежние8MiB/2000issues/50page/deadline15s. Нет новых
workers/dependencies/host контрактов и per-issue HTTP fan-out. Опрос обновляет sprint
state после переназначения, история/ручной порядок и цвета статусов сохраняются.

Новых агентских операций/research нет; public operation authority не менялась.
Сохраняемые проверки и реальные ограничения — tests/TasksPluginSmoke/README.md,
ITR-021/022. Реальное наблюдение не возобновляется ответом агента на чужое решение.

## Порядок и цвета статусов (0.1.7)

Задачи Jira сортируются по общему проектному порядку статусов до фильтрации страниц;
внутри статуса — natural issue key. Видимое «Порядок и цвета статусов» в задачах ведёт
в отдельную область вкладки «Настройки»: Выше/Ниже, native color picker, preview и
явное сохранение. Цвет badge не скрывает подпись, black/white text выбирается по
WCAG contrast (не менее4.5:1). Поиск и обе группы назначений сохраняются.

Порядок/цвета принадлежат tasks и проекту, сохраняются в existing atomic snapshot,
не в browser preferences. Identity — StatusId; rename сохраняет оформление. Все
замеченные ID остаются в каталоге даже при0tasks. Впервые замеченные статусы
добавляются перед известными, не сбрасывая их пользовательский порядок/цвета.
Начальный список и новые статусы одной порции упорядочены по имени, затем ordinal ID.
Прежний snapshot без этой настройки читается без destructive миграции.

Private owner API: GET/POST `projects/{projectId}/jira/statuses`; POST принимает
`{requestId, expectedRevision, rules:[{id,color}]}`. Только известные ID, полный
список без дублей, цвет #RRGGBB; Jira labels/statuses не редактируются. Monitor GET
возвращает rules в `statuses`. Worker синхронизирует каталог в snapshot той же
порции, без новых запросов Jira и без сброса manual settings. Конфликт ревизии
сохраняет draft; явное UI rebase добавляет новые ID в начало. Исходная квитанция
проверяется через прежний receipts API, новый RequestId после lost ACK не создаётся.

Коллекции конечны (до4096status IDs, прежние8MiB/project и64KiB command input), UI
рисует по50settings rows/100task cards. Нет новой зависимости, очереди/worker,
изменений host/public inter-plugin authority или автоматического ответа AInbox.
Проверки/статус установки — ITR-020 и tests/TasksPluginSmoke/README.md.

Пакет0.1.6 реализует наблюдение ниже и установлен scoped updater по отдельному
разрешению пользователя. Backend worker проверен actual private HTTP; first-cycle
real Jira evidence фиксируется отдельно в ITR-018. UI проверен частично: actual
start/pause/reload и wide fixture показаны, дальнейший Chrome заблокирован CDP.
Это не обещание full installed UI/narrow/error E2E; состояние — ITR-019.

## Наблюдение назначений (0.1.6)

Во вкладке «Задачи» отдельная Jira-область и явное «Начать наблюдение». После start
управляемый private BackgroundService читает все currentUser назначения, без
board/quickFilter/sprint/status фильтров. С началом сохраняются время и затем stable
Jira /myself key + base URL. В registry попадают только фактически замеченные на
этом аккаунте задачи, а не старая assignment history. Между опросами краткое
назначение может быть не замечено; changelog backfill не выполняется.

Каждая страница сохраняется сразу. Уже замеченные numeric issue IDs перечитываются
порциями до50 через search `id in (...)`, независимо от actual assignee. Назначение
другому/null обновляет task, не удаляет её; недоступная/пропавшая из batch задача
сохраняет last-good и адресную ошибку, а не guessed unassigned. «На мне»/«Ранее на мне»
показывают status/исполнителя/время чтения и ссылку Jira. Локальные задачи/worktree
links независимы. Ширина/поиск/страницы UI не ограничивают сохранённый registry.

Следующий автоматический цикл через час после завершения предыдущего; ручной
refresh не ждёт этого срока. Порция до50/1MiB,
registry до2000 + общий8MiB project snapshot. Пределы не удаляют историю и не
выдаются за full result. Queue не растёт: start/pause/refresh коалесцируют durable
desired state, worker глобально последовательный, прежний JiraReadGate1active/0queue
общий с check/preview/API. Scope/disabled/availability/project guards проверяются
до network и перед применением ответа. Pause/settings revision не принимают late
results; отмена/drain/reload принадлежат lifecycle, не открытой вкладке браузера.

Ошибка обязательного чтения или смена аккаунта сохраняет monitor Problem и
адресный запрос через host IInboxChoiceRequests (HTTP AInbox). Содержание и ответы
retry/defer/cancel видны в исходном UI; до доставки ответа нет ложного локального
approval. AInbox outage отмечается Undelivered с путём восстановления. Reply из
любого канала перепроверяет условия, не выдаёт новые права/не меняет pin аккаунта.

Private owner API (не новая межплагинная command authority):

- `GET /projects/{projectId}/jira/monitor` — monitor state + active portion, не start
  и не live freshness check. LastReadAt меняется только от успешного чтения Jira.
- `POST .../jira/monitor` — `{requestId, expectedRevision, action}`; action:
  start/pause/resume/refresh/publish. RequestId receipt долговечен; при неизвестном
  исходе сначала `GET .../receipts/{requestId}`, не новый ID. Повтор exact input
  idempotent. `publish` повторно доставляет прежнее обращение, не создаёт новое.
- `POST .../jira/monitor/reply` — `{requestId, expectedRevision, decisionId, optionId}`
  адресно отвечает тому же AInbox request. Согласие не заменяет настройку доступа.

Это не Jira writes, автоматическое исследование, создание веток или сессий.
Агенты исследовательских сценариев пока не подключаются к monitoring и не должны
принимать task/list или накопленный snapshot за поручение выполнить задачу.

- Явное добавление локальной задачи без обязательного worktree.
- Привязка/снятие связи с существующим worktree через обнаруживаемый публичный
  `catalog.read`, не через файлы или внутренние классы источника. Отключённый
  источник не отключает задачи; привязка недоступна, снятие связи остаётся доступным.
- Jira BASE_URL/TOKEN на той же странице. Project-scoped переопределение,
  fallback к `JIRA_BASE_URL`/`JIRA_TOKEN` окружения процесса, без изменения Windows env.
- Явная проверка **сохранённого** подключения: `GET /rest/api/2/myself`, Bearer PAT.
  Jira Cloud Basic/email + API token не поддерживается. HTTPS обязателен, кроме
  loopback HTTP для тестов; redirects отключены, тело ответа ограничено 64 КиБ.
- Windows Data Protection/DPAPI защищает токен и ключи. Без Windows сохранение
  нового токена отклоняется; допускается environment fallback без plaintext-store.
  DPAPI привязан к пользователю процесса: при смене учётной записи нужны прежние
  ключи/профиль либо повторный ввод. Это не защита от кода с правами того же пользователя.
- Токен не возвращается в GET/квитанциях. Browser storage содержит только
  project selection, несекретный task draft и RequestId/digest неподтверждённой команды.

## Предпросмотр источника

Видимый раздел «Источник спринта»: URL RapidBoard с одним rapidView/quickFilter →
проверка точного условия → отдельная загрузка активных спринтов. Это ещё не импорт,
не автоматическое открытие при запуске и не мониторинг. URL draft и last-good preview
живут в памяти страницы; с0.1.5 проверенный source URL и завершение настройки явно
сохраняются в проектном snapshot, но новые задачи не создаются.

Явно согласованный compatibility adapter `greenhopper-8.20-editmodel` использует
только GET: serverInfo → rapidviewconfig/editmodel.json. Поддерживаемая ожидаемая
модель с0.1.3: root.id и quickFilterConfig.rapidViewId должны численно совпадать с
выбранной доской; массив quickFilterConfig.quickFilters, числовой id, name и query
только у одного совпавшего ID. Nesting подтверждён actual Jira в ITR-011; query и
exact board58/filter3451 подтверждены installed owner GET в ITR-014 после публикации
0.1.4 (HTTP200). Это всё ещё version-bound внутренний API, не обещание совместимости
с другими Jira/версиями. Unknown shape/версия,403,
отсутствующий/повторный ID не заменяются currentUser/ToDo/другим API/пустым списком.
Фильтр не выполняется и не редактируется этим preview.

Список активных спринтов читается отдельно по20; есть явная пагинация и предел200
без молчаливого обрезания. Несколько активных спринтов не выбираются по догадке.
Filter/config response ограничен1МиБ, serverInfo64КиБ, sprint page256КиБ,
operation deadline15сек, HTTP request timeout10сек, redirects/cookies отключены.
URL формы не становится адресом отправки token: требуется совпадение origin/context
с сохранённым JIRA_BASE_URL и точный RapidBoard path/query. Только фиксированные
пути создаются на backend. Лимит общий для check/filter/sprints всех проектов:
1активная Jira операция,0queued, HTTP429 при конкуренции с локальным повтором чтения.
Cancellation/reload освобождают слот; нет worker/fire-and-forget.

Private UI API: `GET jira/source/filter?sourceUrl=...` и
`GET jira/source/sprints?sourceUrl=...&startAt=0` в прежнем project-prefixed route.
Они не объявлены agent command/public operations; агент не получает raw HTTP proxy
или token. Host project/ownership/disabled/Origin guard остаётся обязательным.

Иконка выбрана `assignment` и используется в принадлежащей плагину навигации задач.
Глобальное меню host пока рисует `extension` для всех пакетов: icon field в manifest
не поддержан. Для menu icon нужно отдельное generic расширение, не tasks-ID exception.

## Структурная диагностика editmodel (0.1.2)

При несовпадении ожидаемой модели тот же owner GET filter остаётся HTTP422
`JiraSourceCompatibility`, а error содержит маркер `jira-editmodel-shape-v1`.
В0.1.2 это только диагностика; с0.1.3 parser использует подтверждённый nesting.
Маркер ошибки сам по себе **не означает успех чтения фильтра**.
Для агента/поддержки: читать этот error через API tasks, не извлекать credentials и
не читать Jira напрямую с token. Не заменять источник/JQL по догадке.

Проекция содержит только code-owned фиксированные JSON paths, JSON kinds и размеры
объектов/массивов. Для известных filter arrays рассматривается один первый элемент
и только типы id/name/query/jql/jqlQuery/valid. Boolean не раскрывается как True/False.
Произвольные property names, scalar values, nested unknown data, сообщения ошибок
самой Jira и весь config не выводятся/не сохраняются. Проекция ограничена3500символами
с явным `[projection-limit]`, общий error меньше4096; ограничение не режет сам parser
или upstream response. Нет нового endpoint, HTTP proxy, agent operation или storage.
Прежние fixed URL/origin/project/disabled/shared admission/deadline/body bounds
сохраняются. UI/JS/layout не менялись: диагностика видна на прежнем месте ошибки.

## Первая настройка и отдельные настройки (0.1.5)

Только первая незавершённая настройка открывает «1. Подключение Jira». Поля «Адрес Jira» и
«Персональный токен» используют уже подхваченные/сохранённые настройки. «Продолжить»
сохраняет только изменённые настройки через прежний receipt workflow, проверяет
подключение и переводит на «2. Источник спринта». При ошибке/unknown outcome остаётся
на первом шаге с введёнными данными и адресным повтором/reconcile. Само наличие
token не разблокирует следующий шаг как якобы подтверждённое подключение.

На втором шаге — ссылка с exact board/quickfilter, затем filter/sprints результат
и явное «Завершить настройку». Private POST jira/setup повторно проверяет источник
на backend, CAS connection revision и сохраняет канонический URL/completion в
plugin-owned JiraConfig с прежними atomic snapshots/RequestId receipts. До проверки
не сохраняются произвольный URL/credentials из input. Старые snapshots читаются
с setupCompleted=false/sourceUrl=null; env credentials не означают completion.

После завершения, в том числе reload/другой браузер/restart, по умолчанию открываются
«Задачи», а отдельная вкладка «Настройки» показывает обычные формы подключения и
источника без stepper. Изменение подключения не сбрасывает onboarding. Сохранение
источника в настройках проходит ту же проверку/receipt/CAS. GET не завершает настройку
и не записывает данные. При неизвестном результате сохранения reload читает исходную
квитанцию, не отправляет новый POST. Локальные задачи остаются независимы от Jira.
При уходе/смене проекта/редактировании настроек поздняя проверка не переводит
пользователя на другой экран и не подтверждает чужой проект/старый draft. Непроверенный
URL draft остаётся memory-only; token не сохраняется в browser storage. Есть только
plugin-owned project completion/source, не настройка автоматического импорта. Используются прежние
SDK/Lit/иконки/типографика; state regression — tests/TasksPluginSmoke/setup-state.mjs.

**Не реализованы:** импорт/мониторинг спринта, фильтры Jira по assignee/ToDo,
автоматическое исследование, создание worktree и запуск чата. Наличие задачи или
связи не является разрешением на выполнение, реализацию, commit или push.

## API и восстановление

UI использует `/api/plugins/tasks/projects/{projectId}/tasks`,
`tasks/{taskId}/worktree`, `worktrees`, `jira`, `jira/check`, `receipts/{requestId}`.
POST create/link/save требует стабильный UUID `requestId`; link/save также требует
`expectedRevision`. Точный повтор возвращает прежнюю квитанцию, иной payload с тем
же ID отклоняется. После потери ответа сначала читается исходная квитанция;
автоматической повторной отправки нет. Секретный draft намеренно не переживает reload.

Другим плагинам/агентам объявлен только read-only `tasks.list` в manifest.
Использовать его через `IPluginPublicApi` после discovery, с выбранным projectId и
версией контракта; не читать JSON напрямую и не вызывать UI POST как публичную команду.
При disabled/недоступном владельце показать причину, не подменять её пустым списком.
Агент исследования ещё не подключён и не получает скрытого права запуска.

Snapshot ограничен 8 МиБ/1000 задач/4000 квитанций на проект; предел не обрезает
историю. Автоудаления и архивирования нет. Повреждение не заменяется пустым списком.

Сборка пакета не устанавливает его. Новый executable ID требует отдельного явного
согласия на установку/область подключения. Проверки: `tests/TasksPluginSmoke/README.md`.
