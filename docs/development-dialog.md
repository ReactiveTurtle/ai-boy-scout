# Чат разработки TodoGraph

## Пользовательский сценарий

Целевой source-срез1.3.0 по уточнению11.12.2026: **Чат разработки** — основной интерфейс существующей пользовательской сессии OpenCode. Это тот же разговор и его текущая native-история, включая сообщения других клиентов, а не второй модельный диалог. Подключение сохраняет действующие инструменты, инструкции репозитория, модель, права и происхождение сессии. «Координатор» — назначение этого рабочего разговора, без принудительного превращения в deny-all JSON-dispatcher.

Пакет1.3.0 установлен11.12.2026 scoped Update `cfde5973-1454-46da-8a8b-87945717f96b` без host restart. Controlled isolated HTTP/SQLite/restart/Chrome PASS: `artifacts/external-chat/0f7b79c051364c1b873250885f818264/`; installed native preview/keyboard/typography PASS без attach/prompts/API writes: `artifacts/external-chat/installed-native-1796983527143/`. Подробные границы — ITR-009 `attach-existing-opencode-chat`; нового live model call не выполнялось. Описанный ниже прежний product coordinator остаётся доступен через **«История и процессы TodoGraph»** для сохранённой переписки/операций и штатных процессов. Его история, черновики и pending не удаляются и не становятся новыми native-поручениями.

Координатор отвечает на вопросы либо по настоящему поручению человека передаёт текущему этапу оставшуюся работу или создаёт отдельное поручение исполнителю. В чате видны связанный результат, состояние и блокировка. Ответы ИИ отображаются как **Markdown**: заголовки, списки, таблицы, ссылки и код; raw HTML не исполняется.

Это реализация общего плагина `development-chat`, **не мастерская разработки/установки других плагинов и не автоматическое самоулучшение**. Назначение пакетов и отдельное разрешение на подключение описаны в [целевой архитектуре](plugin-development-and-self-improvement.md). Сборка/проверка не разрешает устанавливать или включать пакет. До явного подключения проверенный исходный код не следует объявлять доступным в локальном приложении.

## Пакет и границы

- `src/Plugins/DevelopmentChat` — самостоятельные manifest, DLL с endpoints и Lit UI; ABI v1. Слот `development.dialog`, элемент `tg-development-chat`.
- `IDevelopmentDialog` в ModuleContracts — граница продуктовых данных/действий. Host adapter владеет существующими supplements и ProcessRun lifecycle; native transcripts не становятся продуктовым чатом.
- Глобальное/project отключение учитывают API, UI и фоновые admission. Старый composer не подставляется вместо отключённого плагина. История не удаляется. Незавершённые поручения/разбор сообщений нужно завершить или остановить перед project-отключением.
- Чат не отвечает за Inbox, Telegram или состояние ответов: они принадлежат AInbox. Ссылки на «Входящие» открывают штатный адресный ответ; текст чата не подменяет permission.

## API

Префикс обоих режимов: `/api/plugins/development-chat/projects/{projectId}`.
Host проверяет проектную доступность до обработчика.

### Подключение существующего чата как координатора (1.2.0)

**Историческое поведение1.2.0, не цель нового подключения1.3.0.** Ранее преобразованные сессии не разблокируются автоматически; новый UI использует внешний пользовательский чат без перехода роли. Старые API/журнал нужны для прежних операций, не являются обходом новой пользовательской формы.

Локально опубликовано04.12.2026: штатный host update и scoped development-chat1.1.0→1.2.0.
Финальные controlled HTTP/Chrome evidence: `artifacts/development-dialogue/de69cfd9db23458aa516c294b4958941/`;
installed readonly preview wide/narrow/125%: `artifacts/external-chat/installed-coordinator-1796372019636/`.
Один отдельный native model test подтвердил использование прежнего контекста в той же
сессии; рабочие чаты автоматически не подключались. Статус согласований/границы — ITR-004.

Смысл подключения исправлен по уточнению пользователя: выбранная сессия становится
чатом координатора данного рабочего контекста, а не отдельным каналом в обход него.
Форма в шапке проверяет ID без побочных эффектов и предлагает явное действие
**«Сделать чатом координатора»**. До действия показано, что прежняя история сохранится,
а прямые инструменты выбранной сессии будут запрещены, включая открытие из OpenCode.
Поручения выполняют отдельные исполнители через прежние host admission и human gates.

Привязка хранится в SessionManagement отдельно от кода и browser preferences.
Штатный product send закрепляет ChatId привязки; координатор продолжает именно эту
сессию с её native контекстом, а актуальный процесс/поручения получает прежним
контрактом. Не создаёт новый чат на каждый ход подключённого разговора. Политика
deny-all проверяется перед/после обработки; внешнее расширение прав не принимается
и не перезаписывается автоматически. Подключение само не вызывает модель, не меняет
createdBy и не объявляет старые реплики человеческими поручениями/approval.

В UI остаётся один composer координатора. История OpenCode загружается независимо
в той же ленте как контекст, без импорта в supplements; новые product exchanges,
поручения и ответы показываются прежним путём. Native-проекция показывает историю
до сохранённой точной границы подключения; служебные prompts/replies новых ходов
не смешиваются с ней. Это не фильтрация по угадыванию автора/префикса/содержимого.
Модель продолжает ту же сессию с её реальным контекстом, а не с копией этой проекции.
Ошибка native history не скрывает готовую product
переписку и не блокирует независимый ввод. Черновик не теряется при открытии формы.

Публичный plugin-контракт: `IDevelopmentDialog.ConnectCoordinatorAsync`,
`CheckCoordinatorAsync`, `CoordinatorHistoryAsync`; host-only
`ICoordinatorChatSessions` не импортируется в DI плагинов. Агентам запрещено самим
присваивать сессию координатору или считать старый текст разрешением перехода роли.
Отсутствие capability требует совместимого host, не direct-native fallback.

- `POST coordinator/connection` — `{requestId,ownerId?,directory?,sessionId,acceptCoordinatorRole:true}`;
- `POST coordinator/connection/check` — `{requestId,ownerId?,directory?,option:"check|retry|defer|cancel|resume|repair",decisionId?}`;
- `GET coordinator/history?ownerId=…&cursor=…` — независимая native история;
- прежние `dialog`/`assignments/control` — новые сообщения и штатные действия.

Перед переходом проверяются проект/worktree, отсутствие незавершённых product
ходов/поручений, native idle, отсутствие pending inbox/forms/permissions и исходная
политика. Служебные/дочерние/архивные/чужие сессии не преобразуются. Журнал пишется
до restrictive PATCH; старый direct-send и выдача инструментальных прав через него
после начала перехода блокируются. Восстановление сверяет прежнюю сессию/политику,
не создаёт замену. Ошибка ведёт к адресному решению AInbox, видимому в форме;
отказ/отсрочка прекращают попытки, не восстанавливают уже ограниченные native права
и оставляют прежний product dialogue доступным. Возврат к операции требует нового
адресного решения. Внешнее расширение прав подключённого чата останавливает отправку
до сохранения нового product input и создаёт адресное обращение восстановления роли;
согласованный повтор заново фиксирует текущую политику и только ограничивает её,
не даёт новых прав. Сама проверка не заменяет политику без человеческого решения.
Инструкции роли записываются и сверяются до Ready, не только при первом сообщении.
AInbox остаётся самостоятельным HTTP-сервисом.

Проверяемый source-срез и фактическая публикация фиксируются в ITR-004 задачи
`attach-existing-opencode-chat`; версия в исходниках не означает обновления приложения.
Повтор controlled HTTP/SQLite/restart и Chrome:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command '& ./tests/DevelopmentDialogueSmoke/verify-coordinator.ps1 -Browser -NormalChrome'
```

### Основной интерфейс OpenCode (source1.3.0)

#### Компактная шапка разговора (source1.3.4)

По feedback пользователя о лишней информации и подтверждению «Можно» native-чат
получает одну строку названия/действий. ID, полные пути обеих рабочих копий и
пояснения находятся в видимых «Настройках» и остаются в preview до подключения,
не в постоянно раскрытой шапке. Обычный «Прямой чат» и повтор «Чат OpenCode» убраны;
Running/Archived, реальные ошибки/решения и время последнего успешного чтения
сохраняются на основном экране. Время — компактно рядом с refresh; ошибки чтения
не меняют его. Доступ к истории TodoGraph, fullscreen и host toolbar/process сохранён
через внутреннюю композицию parent/child этого пакета, без расширения host slots/API.
Публичные scope/idle проверки обоих каталогов не изменяются. Actual статус проверки
и установки — ITR-018 attach-existing-opencode-chat; source не доказывает UI PASS.

1.3.4 также сохраняет введённый, но ещё не подключённый ID при Settings/back/settings.
Пакет установлен scoped operation10eb6c5a-d02b-4a47-a91b-53a97b2199f2, без host restart.
Actual isolated HTTP/SQLite/restart и полный controlled maximized Chrome PASS:
artifacts/external-chat/ab94cd2f203349aa8879e209aecfee3c. Live1.3.3 header/settings
визуально подтверждены, но расширенные live state checks прерваны долгим чтением;
последующие live и controlled проверки не смешиваются. Задержки native reads сохранены
отдельно в BSR-45de5ade2a70322a2166d9278d21f3a2, причина не установлена/не исправляется
этой UI доработкой. Текущий installed1.3.4 --basic-header статус — ITR-018.

Финал14Dec: installed1.3.4 --basic-header не дождался native link/messages/permissions
за90сек, live PASS не объявляется. Actual current header screenshot —
artifacts/external-chat/installed-feed-1797253201692/failure.png; исходы/ограничения
и replay.ps1 находятся рядом/в ITR-018. Isolated browser PASS и actual1.3.3 main/settings
screenshots остаются отдельным evidence, не заменяют незавершённый live1.3.4 run.
Повторы остановлены, публикация1.3.4 не откатывалась; source/backend scope не расширялся.

#### Оформление native-сообщений (source1.3.2)

По согласованию14Dec native-лента development-chat использует нейтральные мягкие
блоки входящих сообщений и текстовые ответы без больших цветных карточек/полос.
Роль и время остаются видимы; native user по-прежнему подписан «Входное сообщение»,
не «Вы». Markdown, вложения, исходный текст и размеры основного текста сохраняются.
Инструменты показываются открытыми строками с настоящим name (либо прежним tool),
доступным объектом и статусом; неизвестный статус не превращается в успех.
state.metadata.error:true учитывается и при status=completed, доступный текст
ошибки виден без раскрытия. Нет новых regenerate/rating/скрытых controls.

Это presentation пакета, не изменение SessionManagement/API/прав/модели/отправки.
Legacy product-переписка не переделывается. Проверки и фактическая публикация —
ITR-015 attach-existing-opencode-chat; source-версия не доказывает установку/UI PASS.

Публикация14Dec: development-chat1.3.2 установлен scoped operation
bed801d4-8c28-4e49-949c-1d139e5435eb (Succeeded/Completed/Running), без restart host.
Build и controlled backend PASS. Installed API preflight сохранил прежнюю связь;
Chrome/CDP timeout до страницы, actual визуальная проверка не завершена/PNG нет.
Evidence — artifacts/external-chat/installed-feed-1797241937773; это не UI PASS.

Финальная проверка14Dec после адресной Chrome-диагностики: actual maximized
Chrome incoming/reply/tools/historical error **PASS**, без отправок/permission replies,
с сохранением exact link/revision. Evidence —
artifacts/external-chat/installed-feed-1797246997499/result.json и native-feed-incoming.png.
Исходный Chrome startup timeout не объявляется исправленным для всех запусков;
готовый own Chrome проверен и явно использован повторно. Детали — ITR-015/016.

#### Сессия main и открытый worktree (source1.3.1)

По уточнению пользователя11.12.2026 разрешено подключение между main и другим
доступным worktree **одного проекта**. `location.directory` — контекст native-сессии,
не доказательство cwd каждого инструмента. SessionManagement проверяет обе рабочие
копии через действующий host/Git scope, не по префиксу строк и не переносом сессии.
Другой проект, служебный/дочерний чат, отключение и legacy coordinator guards
по-прежнему не обходятся. Статус проверки/публикации — ITR-012 attach-existing-opencode-chat;
source1.3.1 не означает установленного host/пакета.

Публикация11.12.2026: host обновлён, development-chat1.3.1 установлен scoped operation
`6dc89aea-a2fc-4dcf-966c-f7a620b97ad2` по отдельному согласию с явно непроверенным UI.
Controlled cross-worktree HTTP/SQLite/restart и legacy backend PASS; actual установленный
API main→feature-worktree preview PASS: `artifacts/external-chat/installed-native-1796990342038/api-preview.json`.
Chrome navigation не завершена, нового PNG/визуального PASS нет. В процессе отдельно
зафиксирован fatal GitWorktrees serializer crash host (BSR-90eabcfe49e66ca55d41b2a4baf50803),
причина не установлена. После восстановления host API проверка прошла; это не подтверждает
исправление crash или браузера. Детали — ITR-012.

В `ExternalChatPreview` поле `directory` сохраняет смысл открытого/закреплённого
UI-worktree; additive `nativeDirectory` сообщает реальный OpenCode location.directory.
При различии UI явно показывает «Открытый worktree» и «Каталог сессии OpenCode» до и
после подключения. На старом host нет implicit cross-project/native fallback.
Подключение не переводит cwd, не меняет модель/права/инструкции и не вставляет скрытое
поручение работать в другом каталоге в пользовательский prompt. Агент получает ровно
прежний разговор и отправленный пользователем текст.

Перед новой отправкой/разрешением once проверяются idle обоих контекстов и заново
проверяются native identity/project scope. Изменение native-каталога во время admission
останавливает действие до адресного решения AInbox с прежним RequestId. Это не lease
для внешних клиентов OpenCode и не обещание определить все каталоги, к которым агент
обратится инструментами. Старые links/pending/drafts сохраняются, миграция БД не нужна.

Форма сразу предлагает session ID → проверку названия/сессии/worktree/модели → **«Подключить этот чат»**. Подходит доступный пользовательский чат, созданный вне TodoGraph; это не доступ к чужому аккаунту/проекту и не подключение служебного/дочернего исполнителя. Подключение не отправляет prompt и не меняет сессию. После настройки открываются native-лента и composer; **«Настройки»** доступны рядом с названием чата. Отдельный профиль модели TodoGraph на этот разговор не навязывается.

Используются прежние публичные операции IExternalChatSessions ниже. Выбранный LinkId — durable-настройка плагина по `(projectId, normalized directory)` в `Plugins:DataDirectory/development-chat/connections`, не реестр сессий или копия сообщений. Новые plugin endpoints:

- `GET external/connection?directory=…` → `{directory,linkId:null|UUID,revision}`;
- `POST external/connection` → `{directory,linkId,expectedRevision}` → тот же snapshot. Ссылка предварительно повторно проверяется SessionManagement; другой каталог/проект не принимается. Смена настройки требует актуальной revision, повтор того же LinkId идемпотентен.

Ошибка чтения настройки не означает first-run/пустой чат. Подключение возвращается после restart/нового браузера; draft и исходные pending остаются адресованы своим ссылкам. Неизвестная отправка сверяется прежним RequestId, не превращается в новую при смене выбранного чата. Первичная история/сведения о сессии/permissions читаются независимо; фоновое чтение сохраняет ленту, ввод и время последнего успешного чтения истории.

UI1.3.0 не добавляет stop/delete/fork, создание нового native-чата, вложения, смену модели/агента или ответы на native forms. Доступные read-only permissions и адресное восстановление отправки остаются через AInbox, не direct provider fallback. Ранее ограниченные координаторские сессии остаются на прежнем защищённом пути до отдельного решения по их миграции.

Это смена интерфейса пользователя, не новый контракт агентских действий: инструкции репозитория/инструменты OpenCode не переписываются, дополнительных прав агент не получает.

### Предыдущий native-срез 1.1.0: API и ограничения

Ниже — исходный срез ITR-002. Его SessionManagement API повторно используется1.3.0, но прежнее разделение режимов/локальная настройка выбора заменены основным native-интерфейсом и durable-настройкой выше. Прежние координаторские ограничения не обходятся.

В шапке плагина **«Подключить чат OpenCode»** открывает отдельный режим. Введите
`ses_…`, нажмите **«Проверить ID»**, проверьте название/каталог/модель и явно выберите
**«Подключить этот чат»**. Подключение не создаёт сессию, не отправляет prompt и не
меняет модель, права или происхождение существующей сессии. История читается из
OpenCode постранично; **«Отправить в OpenCode»** продолжает именно её. Входные native
сообщения не подписываются «Вы»: их мог отправить другой клиент или автоматизация.

**«Координатор TodoGraph»** возвращает прежний продуктовый диалог. Истории не
смешиваются и не копируются в supplements. Режим, выбранная ссылка и отдельный
черновик запоминаются в браузере по контексту; ссылка/журнал отправки хранятся в
SessionManagement. Служебные чаты workflow и дочерние чаты не используются как
пользовательский composer. Каталог сессии обязан совпадать с доступным worktree
выбранного проекта, в том числе после её переноса или изменения настроек.

SDK — `ModuleContracts.Sessions.IExternalChatSessions`. Владелец native доступа,
scope/admission, внешних ссылок и durable RequestId — SessionManagement. Ссылки
отделены от managed `chats`: подключение не объявляет внешний чат созданным TodoGraph
и не меняет правила AInbox completion. Изолированный host bridge закрепляет actual
plugin ID, не позволяет подставить другого потребителя. Перед prompt повторяются
scope/availability и штатная host-проверка idle worktree; подключение/чтение сами
по себе выполнения workflow не требуют и ничего не останавливают.

Idle — проверка допуска, не lease на весь срок native выполнения. Сессия остаётся
общей с OpenCode и другими клиентами: этот срез не обещает эксклюзивный mutex для
внешних агентов и не делает их участниками планировщика TodoGraph. Не запускайте
параллельных изменяющих исполнителей в одном worktree.

Пути относительно прежнего проектного префикса:

- `GET external/preview?directory=…&sessionId=ses_…` — проверка без записи;
- `POST external/links` с `{directory,sessionId}` — идемпотентная ссылка;
- `GET external/links/{linkId}` — актуальная сессия;
- `GET external/links/{linkId}/messages?cursor=…` — новые→старые, до30 записей;
- `POST external/links/{linkId}/sends` с `{requestId,text}` — текст1–8000 символов,
  без системного prompt, смены модели/прав и переадресации координатору;
- `POST external/links/{linkId}/sends/{requestId}/check` — сверка исходного результата
  и продолжение по уже полученному адресному ответу AInbox; это не read-only GET;
- `POST …/sends/{requestId}/decision` с `{decisionId,option:"retry|defer|cancel"}` —
  ответ на то же адресное обращение AInbox, не новое локальное разрешение;
- `GET external/links/{linkId}/permissions` и `POST …/permissions/{id}` с
  `{decision:"once|reject|reconcile"}` — прежний read-only permissions API AInbox
  для этой сессии; AInbox остаётся самостоятельным HTTP-сервисом.

При ошибке/потере подтверждения сохраняются текст, ссылка и исходный message ID.
Сверка сначала читает прежний результат, не посылает prompt повторно. Явный повтор
через AInbox заново проверяет предусловия и использует тот же message ID; другая
отправка до решения заблокирована. Отказ/отсрочка прекращают дальнейшие попытки,
но не отзывают уже доставленный ввод и не останавливают native агента. Содержание
запроса, последствия, адрес и недоставленное состояние показываются прямо в чате.

Native permissions не зависят от того, кто создал чат; ограничение provenance
устраняется в AInbox, не переписыванием metadata из TodoGraph. Прежние ограничения
read-only видов действий/once/reject/reconcile сохраняются. Отказ в OpenCode может
отклонить все текущие permissions этой сессии и прервать шаг; UI предупреждает до
действия. Произвольные shell/write grants, ответы на native forms, stop/delete/fork,
вложения и смена модели этим срезом не добавлены. Вопросы и остальные взаимодействия
остаются в AInbox/OpenCode; composer не является ответом на permission или form.

Проверки нового режима — `tests/ExternalChatSessionsSmoke/README.md`. Статус actual
проверок/публикации — `.agent-work/tasks/attach-existing-opencode-chat/`; наличие этого
раздела само по себе не подтверждает, что локальная установка обновлена.

### Read-only pending facts — source1.3.5, не installed-подтверждение

`IExternalChatSessions.PendingFactsAsync(consumer, projectId, linkId, token)` и
`GET /api/plugins/development-chat/projects/{projectId}/external/links/{linkId}/pending-facts`
возвращают `contract=external-chat-pending-facts-v1` только для существующей ссылки.
Consumer закреплён host bridge; HTTP не принимает native ID, directory или consumer.
Это operator/backend-срез без нового экрана; существующий сценарий очереди не меняется.

Ответ: projectId/linkId/sessionId/confirmedDirectory, nativeState (включая явный
Unknown), startedAt/finishedAt и три независимых источника questions/permissions/
queuedInput. Каждый содержит state (Observed/Unavailable/NotSupported/Unknown),
nullable pending/observedAt и ограниченный code без содержимого native-запроса.
Complete требует все три Observed и подтверждённое состояние/идентичность; иначе
`code=SourcesIncomplete`, `complete=false`, aggregate `pending=null`, не false/пусто.
При перегрузке/отмене/deadline — отдельный код недоступности и nullable identity,
не выдуманный snapshot. Scope/identity denial не возвращает чужие частичные факты.

SessionManagement до/после I/O проверяет проект, worktree, доступность потребителя,
native ID/location/project identity и прежние запреты служебных/дочерних чатов.
Адаптер сначала читает установленный OpenAPI: только узнаваемые V2 pending-list
contracts без дополнительной selection/pagination. Forms списка не имеют state;
permissions — native pending, не копия durable AInbox. Inbox включает все user,
synthetic, compaction, move, оба steer/queue. Непонятная схема/оболочка/тип/адрес
не фильтруется до пустого успешного результата. Отказ одного источника сохраняет
наблюдения соседей. Тела/поля форм, tools/resources/answers/history не возвращаются.

Один singleton owner допускает2активных/16ожидающих FIFO snapshots; deadline25сек
включает очередь и I/O. Три native-чтения последовательны под одним lease;
SessionCommandGate не захватывается, завершение/disposal ждёт фактические задачи.
Предел ответа адаптера2МиБ; превышение — недоступность, не усечение списка.

HTTP coverage — часть подтверждения: принимается только полный HTTP200 без
Content-Range/cursor/continuation/page/total coverage markers и pagination Link.
Неизвестные обычные headers не запрещены; non-pagination Link разрешён. Объявление
таких coverage headers у выбранного `responses.200` в установленном OpenAPI тоже
делает контракт неподтверждённым, даже когда текущий ответ не содержит header.
Само наличие альтернативного206 при известном полном200 не запрещает чтение.
Это применяется к schema, lists и обоим обязательным identity-read нового facts-пути.
Identity читает отдельный `ReadPendingIdentityAsync` provider seam с тем же лимитом
и полным HTTP-frame; legacy `ReadAsync`/NativeSessionBackend не меняются и не служат
доказательством полноты identity. Старый provider без этого seam даёт недоступность,
не fallback. При неподтверждённой identity чужие/частичные факты не выдаются.

Identity schema проверяется не по одному имени `$ref`: новый reader сравнивает
полный известный Session.Info и конечный20-definition reference closure с фиксированным
публичным V2 snapshot (21.12.2026), включая parentID, metadata/provenance, location,
ID/project и inline time. Missing/redefined/projected/unknown definitions дают
неподтверждённую identity, complete=false/pending=null, без sessionId/directory.
Сам HTTP-body также обязан соответствовать известным required полям/типам и
интерпретируемым safety-key типам. ParentID и metadata остаются OPTIONAL: отсутствие
их значений при известной полной схеме допустимо, не означает служебную сессию.
Это узкий owner identity-profile, не generic OpenAPI engine или защита от злонамеренного
same-user OS. Исторический legacy reader не ужесточается и не используется как fallback.

Snapshot **не является** разрешением, atomic native admission, canResume, ответом
на permission/form или основанием повторять прерванную команду. Перед действием
нужны свежая проверка и все прежние operation/delivery/identity/slot guards владельца.
Старый host/adapter — explicit NotSupported, без native fallback. При Unknown или
SourcesIncomplete задача остаётся blocked; восстановите источник/совместимый host и
повторите только read. Новый Attach для проверки автоматически не создаётся.
Прежний `/permissions` AInbox и его недоступность не изменены.

Host и development-chat обновляются раздельно; наличие source1.3.5 и fixture PASS
не доказывает установленный native-контракт. Команды/границы проверки —
`tests/ExternalChatSessionsSmoke/README.md`. Установка/перезапуск не входят в этот срез.

### Read-only work-turn boundary — source1.3.5, не installed-подтверждение

`IExternalChatSessions.WorkTurnFactsAsync(consumer, projectId, linkId, token)` и
`GET .../external/links/{linkId}/workturn-facts` возвращают
`external-chat-workturn-facts-v1`. Только существующая авторизованная ссылка;
consumer закреплён isolated bridge, native ID/directory/URL не принимает HTTP caller.
Нового UI нет. `Pending` повторно использует DTO identity/native-state/трёх pending
источников; `Terminal` содержит только state/code, idle ID/created/outcome,
preceding-assistant ID/completed/finish и observedAt. Native timestamp — миллисекунды.
Тексты, reasoning, tool arguments, metadata и ошибки native наружу не выходят.

Фиксированный профиль публичного V2 OpenAPI включает полный Message.Info union11
и его49 referenced definitions. Он сравнивается с фактически полученной схемой,
а не определяет ожидаемую схему по ответу сервера. Reader читает только
`message?limit=2&order=desc`, без type/cursor filter: newest idle и непосредственно
предшествующий assistant. Старые history cursors в известном envelope допустимы;
неизвестный newest bound/selection, partial HTTP/schema/header/frame — Unknown,
без поиска подходящего старого idle и без обхода истории. Тела ограничены2МиБ,
проверяются до неограниченного чтения; для нового message/schema пути нужен JSON.

Для Observed success boundary нужны succeeded idle, assistant.completed, finish=stop,
нет error/retry и незавершённых/error tools. Failed/interrupted outcome может быть
показан типизированно с TerminalNotSuccessful, но Complete=false/pending=null.
Перед/после проверяется весь ограниченный prefix (включая внутреннее содержимое,
без его экспорта), native identity и busy/idle/updated markers. Изменение — Unknown.
Нет искусственного равенства root idle timestamp и message.created или порядка по ID.
Схема не связывает idle с assistant/user request ID: boundary не доказывает успех
конкретной задачи, команды или исходного ввода. assistant.completed сам по себе
не означает завершённый рабочий ход.

Один owner lease охватывает identity-before → prefix-before → pending3 →
prefix-after → identity-after и post-scope checks. WorkTurnFacts и PendingFacts
совместно используют прежние2active/16queued FIFO и25сек (включая очередь),
tracked real-I/O drain, без SessionCommandGate. В текущем адаптере максимум10 GET:
две identity пары schema/root и один schema+две prefix+три pending-list внутри
нового provider seam. Read не делает Send/Check/Attach и не меняет сессии.

Complete — только согласованность необходимых наблюдений, НЕ Ready/canResume/jobDone.
Unknown terminal/identity/source делает Complete=false и aggregate pending=null;
соседние подтверждённые source observations сохраняются. Известный Running/Archived
остаётся видимым фактом, никогда не разрешением продолжить. Для будущего gate строго
Idle и все3 fresh pending-clear необходимы, но не достаточны. Snapshot не atomic lease;
перед отдельно разрешённым действием нужны свежие owner checks и прежние guards.
WorkTurnFacts сам не отправляет ввод. Его отдельный следующий G1-контракт описан ниже;
нет queue-intent/dispatcher/pool lifecycle правок.

После отказа исходного fixed-profile predicate поля `Code` могут уточнять причину
через `InboxContract.*`, `InboxSchema.*`, `TerminalContract.*`, `TerminalSchema.*`.
Это только первая несовпавшая часть известного профиля, без native значений/новых ключей;
NotSupported/Complete=false/pending=null и admission не меняются. До использования,
включая продолжение/восстановление, см. [диагностику и границы](workturn-contract-diagnostics.md).
Не трактовать такой код как доказательство отсутствия endpoint или разрешение обновить
OpenCode, ослабить profile, повторить команду либо отправить продолжение.

Новый default interface method старых host/providers отказывает NotSupported;
legacy messages/ReadAsync не fallback. Совместимость проверяется private fixtures
и прежним immutable consumer1.3.4; source1.3.5 не установлен автоматически.
Проверки — `tests/ExternalChatSessionsSmoke/README.md`; full SDK512KiB, installed
native completeness, Windows nativeJobs, real16/24 admission и UI не подтверждаются
этими backend/HTTP/collection fixtures.

### Conditional FIRST continuation / pure original receipt — G1 source1.3.5

Read-only inspection native contract вынесен в отдельный source1.3.6 метод
`InspectWorkTurnContractAsync` / GET `.../workturn-contract`. Comparison coverage
не является native session facts/Ready; установка1.3.6 и actual GET-проверки описаны
в [release record](workturn-contract-inspection-release-2026-12-23.md), не являются
готовностью нового native supported profile.
Детализация шести выбранных mismatches добавлена в1.3.7 и проверена public GET;
[доказательства и фактические отличия2.2.7](workturn-contract-node-details-release-2026-12-23.md).
Отдельный [fixed2.2.7 compatibility patch](opencode-227-compatibility.md) пока source-only;
он не меняет FIRST-only/receipt/Unknown правила и не разрешает отправку/очередь.
Перед использованием, включая продолжение/восстановление, читать
[контракт inspection](workturn-contract-inspection.md). Missing host/provider —
explicit NotSupported, без raw OpenAPI/native fallback.

SessionManagement владеет `external-chat-conditional-continuation-v1`. Operator/backend-only,
не новый экран: существующий bound development-chat API/SDK — точка обнаружения и вызова.
Actual plugin consumer закрепляется bridge; caller не задаёт native session/directory/URL/Ready/proof.
`SubmitContinuationAsync(consumer, projectId, linkId, ExternalContinuationRequest, token)`:
POST `.../external/links/{linkId}/continuations` с requestId, text1–8000, expectedIdleId,
expectedAssistantId (различные opaque msg_ IDs, максимум200, без control characters).
JSON только для этого route читается ДО binding максимум64КиБ/depth16, duplicates/unknown
fields запрещены; malformed/client scope errors остаются4xx. Старые endpoints body policy не меняют.
Source1.3.5 не установлен, новый API на работающем экземпляре не обещается.

Отдельная таблица `external_continuations` не попадает в legacy Advance/Decide/AInbox.
Immutable tuple включает consumer/project/link/session/подтверждённый каталог, request/text,
expected IDs, version и заранее вычисленный `msg_tg_cont_<requestGuidN>`; SHA256 fingerprint —
binding, НЕ permission/authority. Журнал не является вторым реестром сессий.
Миграция добавляет только таблицу/indexes/immutable-update trigger после coordinator binding;
старые rows не переписываются. PK/request collision и filtered unique native-session/boundary
резервируют первую попытку (кроме доказанного NotSent). Оригинальный GUID никогда не перезапускает
pipeline: тот же payload возвращает original receipt, другой payload/address — conflict.

Фазы: Recorded (может ещё исполниться), Submitting (durable перед первым POST), Sent
(exact validated ACK; может исполняться), NotSent (никакого возможного POST, handler drained),
Unknown (POST/ACK/persistence неопределённы, MayExecute=true). NoRow/404/timeout/malformed
не означают NotSent. После Recorded HTTP disconnect не отменяет durable fence; не создаётся
background retry worker. Один tracked handler с original25s queue+I/O deadline, bounded
finalization и реальным disposal/drain. После Submitting никакого auto retry, даже при native
idempotency. Старый NotSent immutable; новый GUID допустим только как новое адресное поручение
после known NotSent и свежих machine checks, не автоматический обход Unknown.

Новый admission1active/16queued FIFO консервативно ограничивает дорогую command pipeline,
не объявляет native capacity. Порядок command admission → общий SessionCommandGate → общий
read2/16 budget; public WorkTurn не вызывается рекурсивно с удержанным read lease.
Prepared plan создаёт ОДНО принадлежащее владельцу подключение и проверяет известные schema
profiles ДО final facts. На нём же preliminary identity/admission, затем final root-before →
prefix-before → pending3 → prefix-after → root-after и current scope/direct checks. Нужны
strict Idle, полный clear pending3/Observed с timestamps, succeeded/stop boundary и exact
expected IDs/session/directory. Final observation window ограничено5s монотонных часов и UTC
sanity; непосредственно перед POST повторно проверяются cancellation/window. Между последними
native facts и POST нет discovery/schema/native GET, только owner checks/durable Submitting.
Единственный POST queue/resume=true, без steer/force, permission/policy/service/session mutation.
Native protocol НЕ имеет compare-and-send CAS: локальный gate не блокирует внешний клиент,
новый input после последнего GET остаётся честно описанным residual race; snapshot не native lease.

`ObserveContinuationAsync(..., requestId, token)`:
GET `.../continuations/{requestId}` — только current allowed link/context и AsNoTracking journal.
Receipt содержит tuple IDs/fingerprint/state/staticCode/MayExecute/observedAt/proofSource,
не текст, native error, tool arguments или metadata. Valid durable bound ACK допускает historical
Sent fastpath без native I/O; observedAt — исходное время proof/journal transition, не фиктивная
свежесть native ACK при повторном GET. NotSent original receipt сохраняет то же время и поля.
Для Submitting/Unknown — bounded strict original-message GET,
при отсутствии original — известный inbox GET (не history scan), strict identities до/после;
exact user id/text/session-path, no attachments. Positive proof даёт только projection Sent.
Recorded не повышается по возрасту/наблюдению. GET никогда не вызывает SaveChanges/native POST,
legacy Check/Advance/Decide/AInbox или изменения роли. ACK после prompt409 допускается только
через exact original proof на том же prepared client, без повторного POST.

Legacy direct commands и coordinator adoption под общим command gate учитывают неопределённые
conditional rows по native session, включая alias links. Нет conditional rows — прежняя семантика
сохраняется. Общая сверка Take9/лимит8 последовательных unresolved receipts fail-closed при overflow,
без пропуска хвоста/неограниченного fan-out. Pure effective Sent может открыть GENERAL delivery fence,
но не разрешает второй POST на ту же boundary. Только последующий MUTATING caller может сохранить
отдельный monotonic ACK witness, НЕ переписав original Unknown phase/code; подтверждённые rows
не расходуют вечно unresolved budget. Никакой новый Resolve/retry/AInbox contract не вводится.

Проверки только на owned private HTTP/SQLite и isolated generations; команды и фактические границы
в `tests/ExternalChatSessionsSmoke/README.md` и external implementation evidence. Не installed proof,
не готовность реальных16/24/NativeJobs/queue. На handoff исходники останавливаются для whole-delta
independent rerun/review; G1 source не разрешает установку, реальный Send или автоматический retry.

### API диалога координатора

| Метод | Адрес | Данные |
| --- | --- | --- |
| GET | `/dialog?ownerId=<id>` либо `?directory=<worktree>` | Переписка, поручения, текущий этап/вопрос, события, наблюдения, наличие вопросов/permissions |
| POST | `/dialog` | `{requestId, ownerId?, directory?, expectedRunId, text, model, variant?}` |
| POST | `/assignments/control` | `{requestId, ownerId, assignmentId, action:"stop|reconcile", expectedRevision}` |

Вместо JSON сообщения допустим multipart: `payload` с тем же JSON и `images` (PNG/JPEG/WebP, до 10 МиБ каждый, всего 25 МиБ). Изображения получают координатор и назначенный отдельный исполнитель; при передаче этапу они идут по штатному supplement handoff. Содержимое не отбрасывается молча.

GET: `before` — числовой cursor сообщений (страницы по 20); `requestId` — проверка квитанции прежней отправки. Отсутствие процесса задаётся `expectedRunId:null`, не произвольным новым запуском. Не использовать одновременно чужой `ownerId` и путь как способ смены адресата.

Повтор того же RequestId с тем же текстом/профилем/вложениями возвращает прежнее сообщение; иной input отклоняется. Браузер сохраняет draft, исходный запрос и хеши вложений. Потерянный ответ сначала сверяется с квитанцией; изображения после перезагрузки выбираются заново только для повтора точно того же input.

## Координатор и исполнители

- Канонический контракт: `DevelopmentDialogCoordinator.Contract`, передаётся **до** запроса модели, включая восстановление сохранённого хода. Координатор — зарегистрированный deny-all chat; host проверяет фактическую permission policy до и после ответа. Он не получает shell, файлы или инструмент самоделегирования.
- Действия: `reply`, `assign`, `stage`, `reroute`, `cancel`. Host проверяет формат, владельца, актуальный запуск/revision, новые сообщения и допустимый этап возврата. Решение модели само по себе не является approval или permission.
- `TaskChat` — прямой пользовательский input; `Agent`, `Unknown`, executor reports и `CoordinatorObservation` не становятся цитатами человека и не дают новых прав. Исходный текст и происхождение хранятся в существующих `task_supplements`, без копирования или искусственных пользовательских реплик.
- `stage`/`reroute` идут через существующий `TaskSupplementCoordinator.ApplyPreparedAsync`: остановка прежней работы, подтверждение idle, сохранение выполненного и штатных human gates. Второй исполнитель того же этапа не создаётся. Итог штатного этапа связан с исходным сообщением.
- `assign` записывает отдельное поручение, затем host допускает его в существующий `OpenCodeProcessRunWorker`. Нового scheduler нет. Может работать без ProcessRun; не завершает/не согласует этап и не возобновляет Stop.
- Исполнитель создаётся через host-only `IExecutorChatSessions` с реальными project/agent permissions, без blanket allow. Публичные чаты остаются deny-all. Исходный native create содержит `metadata.ainbox.createdBy=todograph`.
- До native create/send сохраняются fences; после restart читается прежний ответ/наблюдается прежняя работа, не выполняется повтор неизвестной отправки. Неизвестное создание или неподтверждённый drain оставляют `Uncertain` и блокировку каталога. `reconcile` наблюдает прежнюю отправку, не создаёт новую.
- `stop` отменяет конкретное поручение и ждёт native drain. Нельзя снять блокировку неизвестного создания без подтверждения остановки. Поздний результат остаётся историческим, не применяется к сменившемуся запуску.
- Один нормализованный каталог используется последовательно общим mutex исполнителей поручений, штатных и tool-driven этапов. Другие каталоги не блокируются глобально. Это координация host, **не** sandbox или защита от внешнего ручного агента/алиасов symlink.
- Закрепляются directory/model/variant, инструкции, контекст и revision. Смена browser preference не меняет уже допущенное поручение. Контекст + инструкции исполнителя ограничены 96 КиБ UTF-8, контекст координатора — 1 МиБ, без тихого обрезания.
- Результат исполнителя: `{outcome:"Completed|Blocked",summary,evidence}`. Это отчёт с Markdown, не человеческое принятие и не ProcessRun transition. Поля approval/перехода/артефактов не принимаются. `executionAvailable=false` низкоуровневого view не предоставляет прямой кнопки повторного Run: admission выполняет координатор.

## UI и уведомления

Компоновка чата: модель и режим выбираются прямо в верхней панели рядом с обновлением,
уведомлениями и fullscreen; ниже — отдельная лента и единый блок ввода. Большого
раскрываемого блока профиля и шестерёнки нет. **Сохранить** появляется только после
изменения выбора; новая отправка до сохранения заблокирована. Меню **Параметры профиля**
(`⋯`) содержит источник профиля, наследование, ссылку на настройки проекта и короткую
справку о вложениях. Ошибка и повтор чтения видны рядом с выбором, а не только в меню.
Это opt-in compact-режим существующего `tg-ai-profile`; остальные потребители компонента
не меняются. Worktree открывается на первой вкладке «Чат»; «Изменения» и «Замечания»
остаются рядом. Журнал уведомлений этапов и наблюдения доступны отдельной кнопкой
**Уведомления этапов** в верхней панели. Активный разбор
координатора, поручения, ошибки и ожидающие ответы человека видны без раскрытия журнала.

Без готового AI-профиля отправка не выбирает случайную модель и не использует профиль
старого сообщения/этапа: выбор модели постоянно доступен в верхней панели, а подсказка
отправки объясняет необходимость выбора/сохранения. Дублирующего блока выбора над
вводом нет. После явного сохранения профиля существующий черновик можно отправить.
**Обновить чат** перечитывает переписку и профиль/каталог моделей, не отправляет сообщение,
не сохраняет выбор автоматически, не теряет черновик или профиль исходного pending request.

Проверка отправки с контролируемым координатором и настоящим HTTP/SQLite/worker
сохранена в `tests/DevelopmentDialogueSmoke/browser.mjs`. Из корня:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'node scripts/build-plugin-ui.mjs artifacts/plugins-development; if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }; dotnet run --project tests/DevelopmentDialogueSmoke -- --browser'
```

Installed readonly сценарий: `tests/DevelopmentDialogueSmoke/installed-browser.mjs`
через тот же wrapper с `-Command 'node tests/DevelopmentDialogueSmoke/installed-browser.mjs'`.
Для точного worktree перед запуском задать `TODOGRAPH_PROJECT_ID` и `TODOGRAPH_WORKTREE`;
скрипт не отправляет пользовательских сообщений и не сохраняет профиль. Скриншоты
и `layout-latest.json` — в `artifacts/development-dialogue/installed-<timestamp>/`.
Известное отдельное ограничение host: очень длинный заголовок ветки на narrow+125%
может вытеснять composer; **BSR-000417**. Не считать полный installed smoke успешным,
пока этот крайний случай не исправлен и не проверен.

Модель и вариант обработки закреплены при отправке: `messages[].model/variant` читаются из сохранённых DialogueModel/DialogueVariant, а `assignments[].assignment.model/variant` — из профиля admission исполнителя. Header preference меняет только следующие отправки. Read API сохраняет эти метаданные после restart; миграция не нужна. При неизвестном профиле старого сообщения UI пишет «Профиль не зафиксирован», не подставляет текущий выбор. Итог штатного этапа не получает профиль координатора: это отдельная обработка, исторический профиль которой не выводится из текущих настроек.

`processing` — nullable `{id,status,model,variant}` текущего `Reviewing/Applying` координатора, независимо от cursor страницы истории. UI показывает выделенный статус «Координатор разбирает сообщение»/«передаёт поручение этапу» и индикатор работы; после подтверждённого завершения статус исчезает. Это не chain-of-thought, проценты готовности или автоматически созданный ProcessRun. При `Pending` сообщение ещё в очереди; обычный текст ответа не определяет фазу.

Нетерминальные поручения отмечаются компактным индикатором возле названия чата, не отдельной строкой над лентой. Нажатие переводит к карточке; отправки/остановки/повтора нет. Метка не объявляет Queued или Uncertain реально работающим исполнителем: точная фаза остаётся в карточке. Само выданное поручение — голубое, ответ исполнителя — отдельное зелёное сообщение.

Контейнер занимает доступную высоту рабочей области, не растёт от сообщений. Внутри прокручивается лента, header/composer остаются на месте; раскрытые вспомогательные панели имеют ограниченную внутреннюю прокрутку. Фоновый refresh отмечается в шапке без изменения её размеров. Лента автоматически следует вниз при первом чтении, новом ответе и изменении размеров/загрузке картинки, только пока пользователь остаётся у нижнего края. При чтении истории позиция сохраняется; плавающая стрелка вниз находится в правом поле, вне текста и composer. Подгрузка старой страницы сохраняет видимый фрагмент.

Участники различаются не только цветом, но и подписью: **Вы** — синий, **Координатор** — сиреневый, **Исполнитель** — зелёный; явный host-вопрос/запрос ответа — янтарный, ошибка — красная. Источник сообщений не переопределяется по цвету/содержимому. Ответ исполнителя поручения и итог штатного этапа выводятся отдельными подписанными сообщениями, с прежними проверками/ограничениями и без превращения отчёта в согласование. Подробности клавиатурных сочетаний доступны в подсказке поля ввода; шрифт ради компактности не уменьшен.

В пустом Worktree:

- **«Запустить процесс»** открывает штатный выбор процесса и переводит в него фокус. Ничего не запускает и не создаёт сообщение; окончательный запуск выполняется прежней адресной кнопкой.
- **«Разобрать изменения» / «Сформулировать задачу»** только подставляют явно обозначенный черновик, без отправки/делегирования. Имеющийся непустой черновик не заменяется.
- Кнопки скрепки/изображения открывают прежний выбор PNG/JPEG/WebP. Кнопка кода вставляет Markdown fence вокруг выделения; не выполняет код. Ctrl+Enter отправляет, Shift+Enter добавляет строку.
- Полноэкранный режим использует браузерный Fullscreen API; выход не сбрасывает переписку, настройки или черновик. Неподдерживаемое действие недоступно, отказ показан явно.

UI bridge: existing `pluginchange` с `development-start-process` обрабатывает только Worktree presentation layer, открывает выбор процесса внутри чата; это не workflow API, запуск, approval или новое разрешение агенту. В контексте задачи, где такого picker нет, пустое состояние эту кнопку не предлагает.

У Worktree нет самостоятельного блока «Работа» под чатом. Кнопки **Контекст / Процесс / Документы** в шапке открывают только выбранные детали; переключение и закрытие сохраняют несохранённый ввод ViewModel. Текущий процесс, ошибки, остановка/возобновление и адресные human actions остаются видимы без раскрытия истории. Документы, необходимые для согласования, остаются рядом с этим действием.

Host передаёт Angular-owned узлы через именованные light-DOM slots `toolbar` и `process`. `context.hostProcess=true` означает, что host сам показывает штатную карточку/вопрос/ошибку процесса: Lit не дублирует gateway `current`. Task embedding без этого флага сохраняет прежнюю gateway-карточку. Отдельные обращения AInbox и уведомления этапов не скрываются. Fullscreen включает и native controls.

При выключении/недоступности chat contribution host возвращает те же native узлы в собственный контейнер: core workflow и введённый контекст сохраняются, но чат и legacy composer не подставляются. Эти узлы не дают разрешения обойти отключённый plugin API. Новых действий агента/permissions или правил выполнения процессов эта компоновка не добавляет; backend-инструкции исполнителей не меняются.

- Штатный `tg-ai-profile`, purpose `chat`, использует серверные профили сценария/Worktree
  с наследованием общего профиля проекта. Старый browser preference — только кандидат
  для явного сохранения, не автоматическая запись настроек. Каталог проверяется без
  молчаливой замены недоступной модели; профиль текущего этапа и уже отправленные
  сообщения выбором модели чата не меняются.
- Draft и pending изолированы по проекту/задаче/Worktree. Поздний ответ другой страницы не заменяет текущие данные. История, результаты и pending сохраняются при reload.
- `PluginAction` — отдельное событие реального согласованного действия плагина,
  не TaskChat и не цитата человека. Общий supplements POST не принимает этот source.
  Host capability `IPluginApprovedAssignments` создаёт его только для ограниченного
  typed admission; исходный human text, согласованный контекст и инструкции разделены.
  Координатор не разбирает его как новое сообщение. Штатный worker/Stop/drain и
  project permissions сохраняются; plugin scope/enablement/guard проверяются перед
  новым input и при восстановлении. Одно лишь наличие Source не является разрешением.
- Начало этапа берётся из реального timing; завершение — из подтверждённого host-перехода, сохранённого в `development_stage_events`. Произвольный `StageConclusion` с вопросом **не** считается завершением. Старые timestamps не придумываются.
- Ошибка и ожидание человека выделены отдельно; фактический вопрос виден рядом со входом в штатные действия этапа/Входящие. Наблюдения координатора раскрываются отдельно как предложения, не поручения.
- События и новые индикаторы не запускают модель и не создают человеческих сообщений. Read marker — browser preference, не workflow action.
- Загрузка имеет визуальный `role=status`, область `aria-busy`, reduced-motion. Старые данные при обновлении помечены; ошибка не выдаётся за пустую историю. На ошибке зависимые действия блокируются.

## Проверка и повторный запуск

Целевая проверка компоновки чата, закреплённых профилей/активности/индикатора поручений и встроенных native process controls (HTTP/SQLite и видимый Chrome, без запуска пользовательских процессов):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command '& ./tests/DevelopmentDialogueSmoke/verify-ui.ps1'
```

Сценарии `tests/DevelopmentDialogueSmoke/browser.mjs` и `tests/WorkspaceProcessSmoke/browser.mjs` сохраняют PNG/JSON в `artifacts/development-dialogue/<id>` и `artifacts/workspace-process/<id>`. Первый открывает mobile commit editor только для проверки геометрии, без создания коммита/push; активный счётчик проверяет отдельной display projection, не подменяя ей проверку исполнения.

Все команды — из корня репозитория с общей блокировкой и уникальным SessionId:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command '& ./tests/DevelopmentDialogueSmoke/verify.ps1'
```

Предварительно соберите проверяемые пакеты штатным `scripts/publish-plugins.ps1 -Output artifacts/plugins-development -Configuration Debug` под той же блокировкой; это тестовый каталог, не установка приложения.

- `DevelopmentDialogueSmoke`: реальный HTTP/SQLite/Git/пакеты/host и controlled model transport, Worktree без процесса, task Stage handoff, stale input, restart/no resend, Stop, отключение без legacy bypass, human gates, completion facts.
- `--browser`: видимый Google Chrome, `--start-maximized`, `viewport:null`; сохранённый сценарий `tests/DevelopmentDialogueSmoke/browser.mjs`. Проверяет задержанный ответ, ошибку/recovery, draft/navigation/reload, модель, lost response без дубля, изображения, Markdown/безопасность, отключение, узкое окно и увеличенный текст. PNG и `browser-result.json` — в каталоге fixture под `artifacts/development-dialogue`.
- `--native`: отдельная БД/каталог, реальное сообщение → реальный deny-all координатор → project-policy исполнитель → edit/read одного `probe.txt` → связанный результат чата, без ProcessRun/ProjectTask. Модель — настроенного процесса установленного TodoGraph, не первая из каталога; свои native sessions удаляются после сохранения evidence.
- `DevelopmentAssignmentSmoke` и `DevelopmentExecutionSmoke`: upgrade исторической схемы с перепиской, provenance/scope/idempotency, общий worker/mutex, restart, surviving native loop, Stop/drain и поздний результат.

**Только после отдельного разрешения на подключение/обновление** выполнить штатный update. Затем:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'node tests/development-assignment-installed-smoke.mjs'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'node tests/DevelopmentDialogueSmoke/installed-browser.mjs'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'dotnet run --configuration Release --project tests/DevelopmentDialogueSmoke -- --native --installed-api artifacts/todo-graph'
```

Native-запуск требует SHA-256 совпадения исполняемых assemblies с установленными, но использует изолированные данные; рабочие поручения пользователя не создаются. Проверка установленного read-only API сама по себе не заменяет сквозной native/UI сценарий.

`installed-browser.mjs` открывает настоящий установленный пакет в видимом Chrome на широком/узком окне и проверяет модели/загрузку без отправки сообщений, изменения черновиков или активации отключённых проектов. Native-команда требует SHA-256 совпадения DLL; её данные и разрешённый тестовый файл изолированы от пользовательских задач.

Для проверки именно существующей переписки можно задать `TODOGRAPH_PROJECT_ID`; без него сценарий сначала выбирает доступный проект текущего репозитория. Пустая история не доказывает оформление карточек. Например, из корня в PowerShell:

```powershell
& ./scripts/invoke-verify.ps1 -SessionId 'development-chat-replay-20261124' -Command '$env:TODOGRAPH_PROJECT_ID = ''37db93da-0111-4b8f-ba22-db7b003d91bb''; node tests/DevelopmentDialogueSmoke/installed-browser.mjs'
```

Проверка сохраняет `installed-message-hierarchy.png`, если в реальной истории есть ответ исполнителя. Карточки имеют явные текстовые подписи, декоративные иконки и метки сохранённой модели/режима; неизвестное происхождение не становится пользовательским сообщением. Иконки/оформление профиля не меняют источник, исполнение или согласования.

Отдельная известная legacy-регрессия `TaskSupplementsSmoke` не доходит до HTTP: подготовка исторической БД обращается к ещё отсутствующей `WorkspaceId` (**BSR-000386**). Профильный новый smoke не подменяет её полным PASS; историческая fixture требует отдельной актуализации.
