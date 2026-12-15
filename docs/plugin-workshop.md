# Мастерская TodoGraph — чат с действиями

Статус: **штатная возможность TodoGraph**, перенесённая с optional `plugin-workshop` с сохранением истории. Общие чаты, bounded host authoring и ask-only чтение/поиск опубликованы; TodoGraph и AInbox обновлены. Проверены isolated security/HTTP/PostgreSQL/Chrome, реальные native once/read и reject/no-read/host AccessRejected, фактически переданные инструкции. Installed Chrome wide/narrow прошёл; реальное поручение после отдельного согласия принято штатно и получило pending external-directory permission через рабочий AInbox. Evidence — `.agent-work/tasks/plugin-workshop/ITR-012-auto-select-plugins-through-bounded-host-tools.md`, `ITR-013-common-chats-without-ownership.md`, `ITR-016-workshop-read-permission-path.md`, `ITR-017-end-turn-on-native-read-rejection.md`. Это не подтверждает генерацию/сборку/установку произвольного полноценного плагина или реальный glob/grep-вызов модели.

## Пользовательский путь

Штатный раздел **«Мастерская»** (`/workshop`) показывает сразу **все общие чаты**. У чатов нет принадлежности проектам, проектных подписей или фильтров. «Новый чат» сразу открывает разговор без выбора проекта: человек выбирает модель и пишет сообщение. Каталог всех плагинов доступен агенту с начала поручения; затронутые репозитории — детали работы/Diff, не принадлежность чата и не переключение доступа.

Список загружается независимо от каталога моделей; переписка выбранного чата и Diff читаются отдельно. Ошибка одного репозитория показывается с его названием, не скрывает остальные чаты и не считается подтверждённым пустым результатом. Read-only список/история сверяют сохранённые intent и host receipts пакетно, без полной Git-сводки для каждого чата/хода. Проверки исполнения перед admission, control и recovery не удалены.

Агент различает обсуждение и поручение на изменение. Для реальной работы сначала читает инструкции и существующие плагины, сам выбирает подходящий для изменения либо обосновывает новый. Технический ID, папку, понятное имя и честное описание определяет по проекту, не перекладывая этот выбор на человека. Действительно недостающие намерения, существенные архитектурные решения и разрешения уточняются у человека.

В чате видны ответ в Markdown, состояние выполнения/блокировки, действия и проверки, Stop/сверка и текущий Diff. Проверки раскрываются по потребности. На узком экране есть возврат к списку, composer не находится после всего длинного списка чатов.

При отправке сообщение сразу появляется в переписке, composer очищается и остаётся доступным для следующего черновика. Один индикатор различает отправку, принятие и исполнение. Предупреждение о неизвестном исходе появляется только при потерянном ответе/восстановленном pending intent; сверка сохраняет следующий черновик.

Модель и режим находятся в видимой верхней панели выбранного чата, над перепиской. Во время активного поручения профиль не меняется. В composer можно вставить картинку из буфера (Ctrl+V), выбрать файл или перетащить его; до отправки видны превью и удаление. Поддержаны PNG/JPEG/WebP, до20 файлов, до10МБ каждый и25МБ суммарно. Можно отправить картинку без текста; название такого чата берётся из имени первого изображения. В истории изображение открывается для просмотра в полном размере.

ITR-047/048: API установлен внешней общей выкладкой, финальный host UI опубликован03.12.2026 штатным static deploy без API restart. Owned HTTP/SQLite/worker/Chrome и installed read-only Chrome wide/narrow прошли; живая vision модель не вызывалась. Evidence — `artifacts/plugin-workshop/e2e5c061d512439cb28c76d7a4649e68/` и `images-installed-1796307756818/`, подробности — записи итераций.

ITR-049: после отдельного согласия пользователя применены две идеи ChatGPT-концепта:
горизонтальные карточки вложений и настоящий размер из File.size (Б/КиБ/МиБ).
Полное имя переносится без обрезания, остаётся одна подписанная кнопка «Удалить»;
просмотр, вставка, выбор файлов и сохранение черновика не меняются. Другие формы
общего компонента сохраняют прежнюю компоновку. Host UI опубликован04.12.2026
через static deploy без изменения API/плагинов/миграций. Candidate Chrome PASS
`image-card-candidate-1796367251962`; installed visible Chrome PASS
`images-installed-1796368039330`: Ctrl+V/reload, реальные размеры, длинные русские
имена, несколько файлов, удаление клавиатурой, wide/narrow. API writes/errors
пусты, история не изменена. Финальные wide/narrow screenshots просмотрены.
Повторный запуск — `tests/PluginWorkshopSmoke/README.md`, bounded runner
`run-image-card-browser.ps1` через `scripts/invoke-verify.ps1`.

ITR-050: по ошибке восстановления при открытии чата добавлено отображение точного
Error.name/message вместо потери исходной причины в catch. Диагностический UI
опубликован04.12.2026; state и installed native read-failure/retry PASS
`image-restore-1796396959170`. Файлы не очищаются, ошибка не считается пустым
списком, исходный pending fence не снимается. Это диагностика: причина реального
пользовательского отказа пока не установлена, не считать её исправленной.

Blob-черновики хранятся отдельно в браузерном IndexedDB по адресу чата и namespace вкладки, текст и исходные request IDs — в sessionStorage. До HTTP отправки сохраняется неизменяемый snapshot вложений; при потерянном ответе можно сверить только тот же requestId с теми же файлами. Локальный image draft очищается до снятия pending fence, чтобы перезапуск вкладки не превратил отправленные файлы в новую отправку. Сверка не очищает текущий текстовый черновик, даже если его текст совпадает с отправленным. Ошибка локального сохранения/восстановления явно показывается, файлы не отбрасываются молча.

Сообщения с изображениями используют прежний `POST .../messages` как multipart: JSON `payload` (requestId/text/model/variant), повторяющиеся `images`. Прежний JSON без файлов совместим. Host валидирует сигнатуру/размер/имена, закрепляет порядок и SHA256; байты хранятся отдельно от ограниченного2МиБ chat JSON, затем транзакционно попадают в существующие AgentContextImages вместе с source/assignment. `GET .../messages/{requestId}/images/{index}` доступен только для изображения, закреплённого в указанном чате/проекте. Исполнитель получает реальные image parts по прежнему SessionManagement path; неподдерживаемые моделью изображения не заменяются текстовым утверждением об их просмотре. `approvedContext.imageAttachments` перед первым prompt/continuation/recovery объясняет, что изображения — данные, не разрешения. История содержит метаданные старых изображений, не обещает их автоматическую повторную передачу в новый native prompt. Прежний guard.Contract и saved intents не переписаны.

## Почему это часть платформы

### Независимое хранение истории (ITR-052, опубликовано08.12.2026)

Чаты мастерской и их исходные изображения принадлежат её host-хранилищу:
`<canonical configured host DB root>/workshop-chats/<project UUID N>/`.
Формат записей, chat/request/assignment IDs, исходный directory и контексты
сохраняются. Читать уже перенесённую историю можно без исходной папки/Git;
это не разрешение продолжить исполнение без действующего source admission.

Первое обращение к прежнему источнику выполняет согласованный copy-only перенос
из `<git-common>/todograph-plugin-receipts/plugin-workshop/<project UUID N>/`.
Сначала проверяются ownership/UUID, точные JSON bytes и длина/SHA256 referenced
images, затем вся staging-папка с receipt публикуется атомарно. Старый источник
не удаляется и не используется как вторая активная копия. Неизвестные/повреждённые
данные, чужой project/каталог, незавершённая цель без receipt и access failure
не превращаются в empty success. Неуспешный источник можно проверить ещё раз
обычным «Обновить» после восстановления доступа. Удалённая до переноса история
не восстанавливается из ничего: её недоступность остаётся явной.

Импорт ограничен одним активным переносом для всех API/worker consumers процесса
и32допущенными ожиданиями/операциями, плюс адресный cross-process file lock.
Никакого неограниченного fan-out по проектам. Изменяемые source/Git-предусловия
проверяются повторно перед публикацией. Recovery/send/control сохраняют прежние
MainAsync/guard и exact replay: новый data path не расширяет разрешения.

Owned operational scenario и installed baseline-сверка описаны в
`tests/PluginWorkshopSmoke/README.md`, раздел «Независимое хранение истории».

Штатный full host update выполнен08.12.2026 без новых schema migrations и без
публикации plugin packages. На установленном экземпляре перенесены все4ранее
доступных чата (3TodoGraph,1ServiceManagement); их исходные inputs/request IDs,
assignment links/rejections сверены с before snapshot. В них не было изображений;
перенос bytes/images отдельно подтверждён owned HTTP/SQLite/Chrome fixture.
Фактический canonical data root этой установки —
`D:/Projects/boy-scout-data/todo-graph-v2/workshop-chats/`.
Installed Chrome wide/narrow/reload PASS, screenshots просмотрены:
`artifacts/plugin-workshop/history-installed-itr052-dc8cee/`.
18legacy источников остаются недоступны до восстановления их исходных
каталогов/архивов; они не удалялись и не считались пустыми. Избыточное дублирование
этих предупреждений в UI записано отдельно: `BSR-bc00b8fa7a22e81728507da39936c4e4`.

Существующий `plugin-workshop` рассмотрен первым. Управление разработкой расширений и обязательными границами исполнения относится к платформе и не должно зависеть от установки/включения самого расширения мастерской. Поэтому владелец этой возможности — TodoGraph; прикладная специфика создаваемых плагинов остаётся в репозиториях владельцев. Это локальный переход, не разрешение переносить остальные плагины в ядро. Принцип остаётся **plugin-first, не plugin-only**.

## Исполнение и доверие

- Агент сам выбирает несколько source-пакетов из зарегистрированных проектов и TodoGraph. Запись разрешена только внутри исходников этих плагинов в основных копиях; ветки/worktree не создаются. Адрес хранения чата не ограничивает выбор владельца исходников.
- Для самого TodoGraph host получает явный `Workshop:TodoGraphDirectory` (environment: `Workshop__TodoGraphDirectory`); стандартный Windows runner передаёт корень своих исходников. Это не content root установленного приложения и не поиск проекта по имени. При отсутствии настройки TodoGraph виден с причиной недоступности создания. При первом явном создании чата TodoGraph существующая регистрация точного каталога переиспользуется либо создаётся одна обычная регистрация исходников; просмотр каталога ничего не регистрирует. Чаты используют прежние project/workspace/assignment механизмы, не второй scheduler.
- Используются существующие assignment worker, Worktree mutex, SessionManagement и Git capabilities. Нет второго scheduler/native session registry или встроенного Inbox.
- До prompt и при recovery передаётся `WorkshopGuard.ScopedInstructions`: самостоятельный поиск через `plugin_catalog`, различение обсуждения/поручения, ABI и обязательные ограничения host. `approvedContext.authoring.version=1` закрепляет ограниченный режим. `approvedContext.owner/workshop` остаётся адресом хранения, `previousOwners` — контекстом прежнего выбора, а не разрешением.
- Pre-work дополнение `approvedContext.pluginAutonomy` учит автономности пакета: UI/API/прикладные сервисы/валидация/настройки/данные/workers по возможности внутри плагина, интеграции через публичные capabilities и slots. Обычная правка не должна требовать изменения host/Angular или чужой реализации. Управляемое завершение workers/ресурсов и сохранность durable-данных обязательны; это не обещание hot reload. SessionManagement, HTTP API AInbox, ownership/disabled и permissions не дублируются и не обходятся. При отсутствующем SDK агент объясняет минимальную отдельно согласуемую host-доработку; массовая миграция не разрешена. Новые поручения сохраняют правило в исходном intent; continuation/recovery повторяют этот контекст. Старые intents/guard-контракты не переписываются и не становятся несовместимыми из-за добавления руководства.
- То же дополнение объясняет runtimeMode, private DI/запрет plugin instances в root, fixed public imports без native/provider fallback и typed exports/proxies/leases (guard, engine, provider, development-chat marker). Source cutover ITR-029/030 учит заранее: новый backend явно isolated-v1; простой пакет без dependencies/exports проверяется настоящим private host/HTTP/workers/6collections в offline Docker, с единственным fixed framework JSON generator. Dependencies/exports без специальной capability-fixture остаются compile-only Partial/Blocked, а не ложным runtime PASS. Native handles/business E2E этим не доказываются. Пустой create_plugin manifest не исполняет backend и не устанавливает код; старые intents не конвертируются молча. Фактический guide/descriptor и ограничения проверяются `--autonomy-only`, actual compiler/lifecycle — `--isolated-verification`; статус публикации в ITR-030.
- Additive `releasedAt` передаётся в том же pre-work guide: собственный ISO8601 UTC выпуск каждой версии, не installedAt/mtime/current time при rebuild. Для неизвестных старых дат поле опускается; draft/create_plugin не становится релизом автоматически. Actual initial/continuation/recovery smoke проверяет реально доставленный текст до правок. Контракт/выкладка — task plugin-release-date; permissions и pinned старые intents не расширяются.
- Native-сессия создаётся deny-all. Host подключает session-bound client-MCP инструменты: `plugin_catalog`, `owner_rules`, `plugin_files`, `plugin_read`, `plugin_write`, `create_plugin`, `plugin_verify`. Shell, обычные файловые инструменты записи, сторонние MCP, подагенты и произвольное исполнение кода недоступны. Caller, исходное поручение, native permissions/location и состояние assignment проверяются host; завершение/Stop/обрыв отключают инструменты.
- Исключение **только для чтения/поиска**: native `read`, `glob`, `grep`, `external_directory` имеют `ask`, не `allow`. Запись остаётся только через host-инструменты плагинов; shell/execute/общие edit/write запрещены. Агент получает инструкции вызвать нужный инструмент, дождаться настоящего решения человека и не обходить отказ до работы и при recovery. Доказательства и ограничения — в ITR-016/017; реальная модель проверена для read/external-directory, glob/grep — policy/контрактными fixtures.
- `owner_rules` выдаёт применимые родительские AGENTS.md и read-only SDK страницами до8192 UTF-16 символов; запись блокируется до чтения всех страниц. Для package-specific AGENTS.md агент использует `plugin_files/read`. Инструкции не расширяют технические права. Файлы читаются с revision, запись требует эту revision либо `absent`; точные requestId/аргументы сохраняются в receipts для восстановления без повторной записи.
- Каталог: проектные `.todograph/plugins` и `plugins`, TodoGraph `src/Plugins` и `src/Plugins/Optional`; только source-пакеты с `plugin.json`, без `Host`/`Shared`. Новые пакеты создаются в `.todograph/plugins/<id>` проекта либо `src/Plugins/Optional/<id>` TodoGraph. Host запрещает traversal, absolute/служебные/секретные пути и reparse points; атомарная замена не пишет сквозь существующий hardlink.
- Актуальное дополнение UI SDK приходит в `approvedContext.pluginUi` до работы: `worktree.tab`, обязательный `title`, несколько вкладок, ownership/enable, `context.active`/очистка секретов и presentation-only `plugintabstatus`. Оно сохраняется вместе с intent и повторяется при recovery; прежние intents и канонические инструкции не переписываются. Проверяется фактический context исполнителя, не только наличие документации.
- То же pre-work дополнение объясняет `plugin.settings`: встроенная форма только выбранного загруженного общего пакета в `/plugins`, `application=true`/пустой `projectId`, plugin-owned API/валидация/хранение, без записей при загрузке и без новых полномочий. Проектный пакет не импортируется в глобальном контексте. Проверка фактически переданного руководства — `tests/PluginWorkshopSmoke/Program.cs`.
- Продуктовый чат хранит последовательность bounded пользовательских ходов с предыдущими сообщениями/результатами. Один ход может содержать несколько host-продолжений в том же native-чате; они не являются новыми пользовательскими сообщениями. Это не обещание бессрочной сессии.
- Native direct message имеет origin `WorkshopChat`. Это не TaskChat другой задачи и не вводная её координатору/наблюдателю. Агентские отчёты не приписываются человеку.
- Применимые инструкции владельцев обязательны, но широкие инструментальные права проекта не наследуются. Произвольные build/run/install/load/commit/push не выдаются как обход. `plugin_verify` предоставляет только описанную ниже host-owned проверку; неподдерживаемые зависимости и пользовательские сценарии не объявляются проверенными. Чужая работа сохраняется.
- Назначение плагина, репозиторий исходников и установленная принадлежность различаются. Проектная специфика остаётся в проекте целиком, не hardcoded в TodoGraph.
- Установка/активация/обновление приложения требуют отдельного явного решения. Мастерская не подменяет действующий установщик и не обещает неподдерживаемую замену внешнего ID.
- Вопросы/permissions — через AInbox и штатные Входящие, без ответов агента от имени человека.

## История и восстановление

### Разрешение чтения через AInbox (ITR-015–017)

В мастерской запрос показывается рядом с composer: действие, точная область и параметры поиска, причина и явные «Разрешить один раз»/«Отказать». Следующий черновик не теряется при ожидании и reload. Чтение статуса не отвечает за человека. Разрешение не даёт запись, исполнение или доступ к другим запросам.

Host получает native identity только из точного текущего assignment/SessionManagement. `GET .../chats/{id}/access` возвращает `{ assignmentId, items }`; `POST .../chats/{id}/access/{permissionId}` принимает `{ assignmentId, decision }`, где `decision` — `once`, `reject` либо явный `reconcile` сохранённого решения. Перед ответом проверяются актуальность поручения/контекста, Stop и точная deny/allow/ask policy. Адресация, хранение и общий с Telegram ответ принадлежат AInbox, не локальному Inbox TodoGraph.

Пользователь выбрал явное завершение при отказе (ITR-017): OpenCode отклоняет все pending permissions данной native-сессии и прерывает шаг. После подтверждённого drain host сверяет адресный rejection receipt AInbox и сохраняет `AccessRejected` без model result и без технической ошибки; UI объясняет завершение и возможность нового сообщения. Самопроизвольное aborted без такого receipt не выдаётся за отказ человека. Автоматического продолжения новым prompt нет. Последствия видны в карточке до нажатия «Отказать».

До запуска модели host проверяет доступность API AInbox. При сбое поручение остаётся в очереди с объяснением подключения и Stop; исходные native identity и submission fence сохраняются, новый prompt не отправляется. Это не изображается как доставленный запрос. Потеря подтверждения ответа показывает unknown без автоматического повтора. Явная сверка повторяет только исходное решение в тот же ещё pending native ID; stale/отменённое поручение не получает нового разрешения.

Read API: `GET /api/workshop/chats` → `{ owners: [{ id, name, projectId, directory, error }], items }`. `owners` — технический каталог источников сохранённой истории и ошибок для legacy recovery, а не принадлежность чатов. Chat DTO не содержит `ownerIds`; UI не фильтрует/не подписывает чаты по проектам. `error` относится к конкретному источнику, не ко всей истории. `POST /api/workshop/chats` с `{ requestId }` создаёт общий чат. Прежние адресные create API сохранены для совместимости. История/сообщения/control/Diff используют `/api/workshop/projects/{projectId}/chats/...` по прежнему техническому адресу хранения; Diff возвращает `repositories[]` затронутых исходников. Внутренний `TargetOwnerIds` нужен только host для работы с исходниками/Diff. Loopback/origin guards сохранены.

История остаётся по прежнему адресу `todograph-plugin-receipts/plugin-workshop/<projectId>` в Git common directory. Это совместимость адреса хранения, не активная plugin-реализация. Старые definition/name/description/turn IDs и host receipts не переписываются. Старый адрес `/extensions/plugin-workshop` перенаправляется на `/workshop`.

Native admission — внутренний entrypoint существующего host admission; origin нельзя передать через публичный plugin ABI. Другие plugin scope/settings/guards сохраняются. Старые PluginAction и их receipts доступны для чтения по точному intent. Поручения без `authoring.version=1` автоматически не возобновляются с широкими правами; требуется новое сообщение после проверки прежнего исхода. Новые сообщения не требуют workshop DLL.

Исходные browser requestId/body и drafts сохраняются при переходе; меняется только адрес recovery. Неопределённый исход блокирует новую отправку, replay не создаёт новый native input. Known pre-admission rejection хранится отдельно без выдуманного исполнителя; исправленный запрос отправляется явно.

Standard updater после publish, под update → verify locks и при остановленном приложении переносит прежнюю optional-папку в `artifacts/workshop-migration/<id>/plugin-workshop`, с подтверждением identity/hash. Данные чатов/БД не удаляются. После старта старый пакет не должен оставаться активным вторым путём.

## Ограничения и проверка

### Проверка assignment-guard (ITR-043)

Отдельный bounded профиль `assignment-guard-v1` покрывает `isolated-v1` с единственным
export `assignment-guard` и без dependencies. Настоящий host proxy вызывает guard
до admission и перед submission; сессии и Git не запускаются. В том же offline
Docker проверяются ownership/disabled/ошибочная адресация, caller context и шесть
выгруженных поколений с удерживаемыми host proxy/tasks/errors. Декларация — только
JSON в `workshop.checks.json`, например:

```json
{
  "assignmentGuard": {
    "profile": "assignment-guard-v1",
    "contract": "Точный стабильный Contract вашего guard",
    "cases": [
      { "beforeSubmission": false, "context": { "allowed": true }, "outcome": "Allowed" },
      { "beforeSubmission": false, "context": { "allowed": false }, "outcome": "Rejected", "error": "Unauthorized" },
      { "beforeSubmission": true, "context": { "allowed": true }, "outcome": "Allowed" },
      { "beforeSubmission": true, "context": { "allowed": false }, "outcome": "Rejected", "error": "Unauthorized" }
    ]
  }
}
```

`context`/ожидаемый результат должны соответствовать реальному guard, пример не
является универсальной реализацией разрешений. Всего4–16cases, как минимум Allowed
и Rejected каждой фазы. `error` нужен только для Rejected: Unauthorized, Argument,
Invalid или NotFound; отмена, IO и произвольная runtime-ошибка не доказывают отказ
guard. Context до8КиБ/512nodes/depth12, весь checks до64КиБ, без дубликатов ключей,
команд, путей и исполняемых setup scripts. Request/model синтетические, project
`11111111-1111-1111-1111-111111111111`, directory `/tmp/workshop-project`; профиль не
заполняет business storage и не обещает реальные provider/session/native capabilities.
Необязательные прежние `requests` проверяют1–20GET этого плагина. Без них PASS
покрывает только guard/lifecycle, не HTTP-поведение. Комбинация с `publicApis`
пока неподдержана. Другие exports/dependencies либо отсутствие guard-профиля
оставляют compile-only Partial/Blocked, без ложного setup-согласия в AInbox.

Профиль сообщается до работы через descriptor/SDK и новым поручениям через pinned
`approvedContext.assignmentGuardVerification`; continuation/recovery не переписывают
старые intents/receipts. Ошибки реализации исправляются в том же поручении. Успех
не является проверкой реального rebase/внешней системы, browser E2E или установкой.
Состояние operational-проверки/публикации — ITR-043 в task record, не наличие текста.

### Host-интеграция нового source project (ITR-026; опубликовано локально)

Отдельная доработка в `.agent-work/tasks/service-management-launch-plugin/ITR-021–025`
устраняет запись неклассифицированного TodoGraph `.csproj` в `src`. Планировщик
использует Microsoft SolutionPersistence как data-only serializer; host-журнал
хранит точный plan/fingerprint и разные AInbox ID для apply/repair. Проверенный
trusted CLI запрашивает свежий parent permit после build-очереди и перед каждой
фазой, записывает registry/solution до нового source project, не исполняет код
предлагаемого плагина. Unknown/partial не повторяется автоматически.

ITR-025/026 подключают `plugin_write` к адресному text request AInbox и durable
fence между ходами/чатами. Новый `.csproj` не записывается до точного согласия.
В исходной карточке видны план трёх файлов, последствия, согласие/отказ/отсрочка/
отмена и адресная сверка. Request content виден во время публикации; отсутствие
AInbox не изображается доставленным обращением. Повреждённый flow report даёт
Unknown карточку, не скрывает остальную читаемую историю. Новые native tools/
permissions не выдаются и старые intents не переписываются. Согласие на source-
интеграцию не разрешает установку, активацию, rebase или запуск приложения.

Карточка выделена в page-local presentation component `workshop-integration`:
видимая шапка/status badge, переносимая строка адресов AInbox/подтверждённого времени,
семантический список исходных файлов. Оформление не переписывает текст обращения:
распознаётся только точный список plan.files; неизвестный формат показывается
целиком. Решения, HTTP и защита от поздних ответов остаются в page ViewModel.
Это не новый контракт разрешений и не сокращённый текст согласия.

Агент получает descriptor до использования, а новые intents закрепляют guide
`approvedContext.sourceBuildIntegration`: manifest/source сначала, `.csproj`
последним; не менять pending snapshot и не обходить отказ/Stop/Unknown новым UUID.
Применение не отменяет последующий plugin_verify текущего снимка.

`GET /api/workshop/projects/<projectId>/chats/<chatId>/integrations/<writeId>`
возвращает `{report,requestStatus,reply,actions,notice}` без project bytes/host
команд. POST туда принимает `{assignmentId,action}`: agree/reject/defer/cancel
отвечают на **то же** обращение AInbox; клиент не передаёт approved/fingerprint.
Host ищет исходный turn, не последний, проверяет происхождение и владельца.
Ответ и применение — разные события; после Stop/restart старый агент не
возобновляется, только явно выбранный source-maintenance исходного плана.

Без живого исполнителя доступны `reconcile` (только наблюдение файлов), `publish`
(явное восстановление того же immutable обращения), `apply` после доказанного
pre-state и того же точного ответа. Partial требует `prepare-repair`, другого
ExternalId/AInbox ID и отдельного согласия, затем `repair`. Conflicted bytes не
перезаписываются/не откатываются, Unknown не повторяется вслепую. Перед maintenance
и каждой фазой повторяются provenance/owner/context/source/repository-idle guards
под штатными host admissions и общей очередью. Незавершённая интеграция остаётся
в menu attention независимо от состояния последнего turn.

Штатный full update и installed read-only проверки завершены: на локальном
`http://127.0.0.1:5207` подтверждены Release/UI identities, зависимость serializer,
guide/runner/адресный route, сохранность истории/настроек и Chrome wide/narrow.
Consent/partial/repair проверены на собственном HTTP/SQLite/Git host с AInbox-
contract fixture и настоящим trusted child. Это не live production consent,
не production FIFO end-to-end и не запуск ServiceManagement. В рабочую историю
тестовые обращения не добавлялись. Evidence и границы — ITR-026 в
`.agent-work/tasks/service-management-launch-plugin/`.

### Непрерывная разработка и ограниченный verifier (ITR-019)

Статус реализации, проверок и публикации — `.agent-work/tasks/plugin-workshop/ITR-019-bounded-verification-and-continuation.md`; предыдущие evidence не доказывают этот срез.

25.11.2026 цепочка реальных ограниченных компиляторов/Docker, security, общей execution-регрессии и controlled Chrome прошла; ITR-019 опубликован и installed проверен (`artifacts/plugin-workshop/installed-native-1795603786097`). Затем живая настроенная модель прошла отдельный ограниченный HTTP-only цикл host Continue → реальный compiler FAIL → исправленный PASS → свежий PASS после README с двумя Docker HTTP assertions (`artifacts/plugin-workshop/native-c87c358108a94f7b96e466d51fef474c`, ITR-021), включая junction data root. Это не доказательство произвольной генерации/UI/E2E или установки плагина. Статус новых UI/journal правок и их публикации — ITR-020/022. Старые завершённые/остановленные поручения автоматически не перезапускаются.

План/заготовка/одна правка не завершают поручение на разработку. Агент выполняет `plugin_verify`, читает диагностику, исправляет ошибки и проверяет новый снимок без промежуточного «продолжить?». `Continue` — промежуточный результат, не готовность. Host продолжает то же assignment/native chat с устойчивыми последовательными message IDs и submission fence в progress; после restart наблюдает исходную отправку, не повторяет её. `Completed` после создания пакета или правок кода/manifest требует успешной проверки текущего снимка; только Markdown/text правки существующего пакета не требуют исполняемой проверки. Три повторных продолжения без изменения фактических source-снимков дают явный технический блокер вместо бесконечных платных повторов. Текст модельного отчёта не становится host-инструкцией или новым разрешением. Настоящие вопросы, отказ/Stop, неизвестные исходы и границы прав сохраняются.

Completion feedback различает исправимый `Failed`/ещё не выполненную проверку и
последний терминальный blocker **текущего** снимка. В первом случае агент продолжает
исправление и проверку. При `Blocked`/`Unknown`/`Interrupted`/`Cancelled`/`Deferred`
получает исходную причину и указание `outcome Blocked`, не бессмысленный повтор
verifier до лимита. Это не разрешает replay после Stop/неизвестной отправки и не
меняет сохранённое исходное поручение. Причина старого transport/cancellation
обрыва не считается доказанной одним таким исправлением (ITR-029).

`plugin_verify` принимает только `{ requestId, key }` после полного `owner_rules`. Snapshot: до4096 entries, 16МиБ суммарно и 1МиБ на файл; traversal, секретные/служебные пути и reparse points запрещены. Он копируется в собственный journal; исходная копия не собирается. Проверка берёт обычную очередь `invoke-verify.ps1`, сохраняет точный receipt; replay не запускает её заново, изменение source требует нового ID. `receipt.state=Completed` — подтверждённый результат, **не** успешная проверка: смотреть `result.status`, `message`, `checks`, `limits`, `diagnostics`.

### Host-ожидание длинных проверок (ITR-032)

Статус реализации/публикации — ITR-032; старые evidence не доказывают этот срез.
MCP `plugin_verify` быстро возвращает `state=Pending` (не tool error), но только
после owner/rules/source preflight, immutable snapshot и сохранения mutation fence
с Queued report. Долгая FIFO/компиляция/AInbox wait принадлежит управляемой задаче
authoring lease, не одному MCP response. Нет fire-and-forget: Stop/Dispose отменяет
и дожидается своих задач до освобождения owner leases/DI. Отмена отдельного MCP
caller не создаёт повтор и не является самостоятельной отменой host-операции.

Получив Pending, агент возвращает `Continue`, не опрашивает инструмент/модель,
не меняет проверяемые исходники и не просит пользователя продолжить. Host ждёт
реальный результат без нового платного prompt. Passed/Failed передаются в durable
продолжение того же assignment/native chat с точными RequestId/key; исходную
квитанцию можно прочитать точным replay. Failed исправляется и проверяется новым
UUID после изменения source. Concrete Blocked/Unknown/отказ/отсрочка завершают
поручение с причиной без нового report-only prompt. Это не human acceptance.

В одном lease одна активная проверка, максимум32 check IDs. Exact active replay
возвращает ту же квитанцию, подмена key отвергается, новая проверка во время активной
не принимается; чтение/UI draft/Stop доступны. Restart не восстанавливает unknown
Queued/Running execution. Известный Waiting с тем же pending receipt/AInbox ID
только указывает агенту reread owner_rules и повторить ИСХОДНЫЙ UUID/key по ранее
существовавшему fenced recovery-пути. Старые terminal assignments автоматически
не переоткрываются. Guide закреплён в `approvedContext.verificationWait` для новых
поручений и добавлен в фактический MCP descriptor до вызова; старые intents не
переписываются. Public plugin ABI/SessionManagement и permissions не расширены.

ITR-030, согласованная граница **только частичной проверки**: для manifest с
`dependencies` поддержанные UI/backend compilers выполняются против фиксированных
SDK references. DLL зависимостей не загружаются, Docker/startup/HTTP assertions не
выполняются. Успешная компиляция сохраняется в checks, но итог остаётся `Blocked`
с явным runtime-ограничением и списком зависимостей, **не** `Passed` или готовность.
Source compiler errors возвращаются как `Failed`: агент исправляет их в том же
поручении без нового «продолжай». Настройка/согласие AInbox не добавляют отсутствующий
runtime fixture; для такого результата ложный setup request не создаётся. Нужный
следующий путь — отдельно согласованная реализация/проверка изолированного стенда,
не удаление manifest dependencies ради PASS. Руководство передаётся до работы в
`approvedContext.pluginVerification` и сохраняется при continuation/recovery;
старые intents и terminal/unknown receipts не переписываются. Статус реализации,
проверок и публикации — ITR-030, не прежние evidence.

Host-журнал хранится рядом с настроенной БД. Если сам configured data root перенесён junction/symlink, ITR-022 разрешает его конечную цель через стандартный `DirectoryInfo.ResolveLinkTarget(true)` и повторно проверяет канонический root. Alias и цель указывают на те же файлы; история/receipts не мигрируют и не сбрасываются. Это не разрешение source-ссылок: исходники и подкаталоги журнала по-прежнему проходят неизменный DemandPlain. Старый завершённый/неизвестный assignment не возобновляется автоматически после исправления пути; статус текущей проверки/публикации — ITR-022.

ITR-020/022 опубликованы штатным полным update; installed read-only Chrome wide/narrow — PASS (`artifacts/plugin-workshop/installed-native-1795607433354`). Реальные create/replay через junction data root и запреты source/nested journal links проверены в изолированной fixture, без создания production safe-rebase. В UI применены только согласованные компактная шапка и семантические значки статусов, не декоративный редизайн.

### Разрешения на месте операции и внимание в меню (ITR-023/024)

Статус реализации/проверок/публикации — отдельные ITR-023/024 в `.agent-work/tasks/plugin-workshop/`; предыдущие PASS не доказывают новый срез. Host read-only `GET /api/workshop/attention` возвращает `{items:[{projectId,chatId,reason,requests}],errors:[]}`. Один item — один чат: pending/unknown native permission, pending setup request, Blocked/неопределённый исход или необходимость восстановления. Explicit AccessRejected/Cancelled и известная setup-отсрочка не требуют повторного согласия. Источник недоступен — unknown/error, не подтверждённый ноль.

Root badge обновляется независимо от моделей/списка/истории, доступен на narrow-иконке и описывает число чатов. Переход `/workshop?attention=1` открывает требующий внимания чат и удаляет navigation-intention из URL; фоновое обновление само не меняет выбранную переписку или draft. Native read/search карточки расположены над перепиской, сохраняют exact scope и once/reject/reconcile через прежний AInbox API.

HTML вместо attention JSON (например, UI/API разных версий), невалидный DTO и ошибка источника не означают новый запрос. На странице видны причина, смысл индикатора и локальный повтор без сворачиваемой секции. DTO проверяется до изменения signals; ошибка сохраняет последнюю сводку. Время получения соответствующих данных меняется только после успешного чтения, не по таймеру/старту/ошибке. Первичная загрузка локальная, последующая актуализация тихая. Последние native permissions при ошибке остаются видимыми с их временем, но до успешной сверки ответ заблокирован; другие области доступны. Это не отменяет preflight/context guards на сервере.

Текст настройки verifier показывается в карточке ещё при публикации. После сохранения request доступны локальные continue/defer/cancel. `GET /api/workshop/projects/<projectId>/chats/<chatId>/setup/<checkId>` — адресная сверка `{status,reply}`; POST туда `{assignmentId,decision:"continue"|"defer"|"cancel"}`. Host сопоставляет последний user turn, assignment, check, InboxRequestId и `ExternalId=workshop-check-<checkId:N>`, повторно проверяет контекст под task gate. Ответ сохраняется в том же text request AInbox; дальнейшую проверку условий исполняет прежний verifier, не endpoint ответа. Отсутствие capability нельзя исправить одним согласием.

Общий `IInboxTextRequests` дополнен явно согласованными GetAsync/ReplyAsync существующего HTTP API. Default methods старых adapters возвращают NotSupported, не делают direct-provider fallback. Адаптер GET читает точный ID, reply отправляет только `{text}`; канал задаёт AInbox. Native/model tools и права не менялись. При потерянном POST UI сохраняет исходное решение вкладки; reload предлагает GET-сверку. Повтор возможен только исходного решения после подтверждённого pending и явного действия, не под новым ID/другим выбором.

Timeout публикации AInbox, когда исходный caller не отменён, сохраняется как
`Unknown`: содержание запроса и `ExternalId=workshop-check-<checkId:N>` остаются
доступны, ожидание ответа не изображается подтверждённым. Не создавать новый UUID
проверки/обращения после неизвестной доставки. Нужно восстановить HTTP AInbox и
адресно сверить исходный ExternalId; текущее исправление не добавляет автоматического
повтора upload или расширения API AInbox.

ITR-031: если executor уже Completed/Blocked/Cancelled/Interrupted/AccessRejected
или Uncertain, прежние незавершённые check states показываются как Unknown/нужна
сверка, а не активная работа или локально отвечаемое ожидание. В read projection
сохраняются исходный RequestId, Inbox ID и явно обозначенное историческое содержание
запроса; raw receipts не переписываются. Новое Waiting после подтверждённого сохранения
request и старое Waiting с Inbox ID не должны продолжать показывать «Публикуем…».
Отображение не отвечает в AInbox и не запускает исполнителя заново.

ITR-034 добавляет явное действие карточки «Закрыть устаревший запрос» для
подтверждённо terminal executor. Существующий setup POST принимает
`{assignmentId, decision:'close-stale'}`. Host под исходным task gate проверяет
assignment/check/ExternalId, отменяет только связанный pending/answered AInbox
request и подтверждает закрытие адресным GET. Applied/rejected только наблюдаются,
не отменяются; активный/Uncertain executor запрещён. Новое поручение не создаётся,
проверка не перезапускается. При недоступности/потере ответа UI сохраняет draft и
предлагает сверку того же ID; новая квитанция закрытия сохраняется отдельно от
исходного report/receipt. После подтверждения read projection — конкретный Blocked
с закрытым обращением и историческим текстом, не вечный Unknown и не PASS.
Восстановление доступно также из старого turn, а не только последнего.

ITR-035 (статус проверки/публикации — в iteration record): мастерская показывает
один текущий шаг в шапке переписки. `Queued` поручения — «Ожидает запуска», очередь
compiler — «Проверка ждёт очереди»; причина не угадывается из одного status.
Безусловной ссылки «Вопросы и разрешения» нет. Реальный запрос и адресные действия
остаются в переписке, включая содержание ещё Publishing setup. Лог/границы проверки,
полный отчёт, исторический запрос и файлы diff открываются подписанными действиями
в неблокирующей области деталей, без details/summary. Чат и draft доступны; закрытие
деталей возвращает фокус к исходной кнопке. Изменения frontend-only, permissions и
исполнение прежние.

ITR-036: `IsPackable` в csproj допускается только как literal true/false без
attributes/conditions/дочерних деклараций. Это игнорируемая packaging metadata:
verifier не вычисляет проект и не вызывает pack/MSBuild/NuGet. Поддержка этого
свойства не означает допуск остальных произвольных project inputs/hooks.

ITR-033: фиксированное дерево UI SDK включает штатный AI-picker и его shared
`src/ui/ai-profile-controller.ts` → `ai-model-preferences.ts`. Весь src/ui/host
не разрешён; realpath-проверка сохраняется. Не копируйте picker/не удаляйте его
ради успешной проверки. Сборка интерфейса не означает выполнение backend/rebase.

- Backend: установленный работающий Roslyn (пустые остатки удалённых SDK не выбираются), C#14/target.NET10, reference packs и фактические host `ModuleContracts`/`PluginSupport`. `.csproj` читается как данные: ограниченные SDK/framework/host references. Единственный разрешённый генератор — штатный System.Text.Json из .NET10 reference pack, фиксированный host-derived path. Author analyzers/generators/config/AdditionalFiles, MSBuild targets/imports, NuGet restore и source compiler flags не исполняются. Неизвестная настройка не игнорируется как поддержанная. Компиляторы ограничены60секундами.
- UI: имеющиеся esbuild/Sass, без исполнения npm scripts/config/source JS на host. Локальные ESM/TS/CSS/SCSS, установленные runtime-библиотеки и фиксированный read-only UI SDK; `ui/main.js` при отсутствии source entry компилирует `Web/main.mjs`. Resolver/loader ограничены снимком, SDK `src/Plugins/UI`, фиксированными `tokens.scss`, `_typography.scss`, `_code-syntax.scss` и установленными runtime packages. SCSS использует проверяющий custom importer, не свободный файловый importer. `todograph:ui/sdk.mjs`, Sass `todograph:tokens`/`todograph:typography` поддерживаются и штатным builder, и verifier; `code-syntax` доступен через forward в tokens. Эти материалы передаются агенту read-only через owner_rules, включая восстановление. Прежние относительные импорты в этот же фиксированный SDK сопоставляются по исходному source-пути. Другие внешние материалы/неустановленные зависимости не разрешаются.
- Backend isolated lifecycle/HTTP: только локальный `mcr.microsoft.com/dotnet/aspnet:10.0`, без auto-pull. Контейнер: network=none, непривилегированный UID, read-only root и mount собственного package, без repository/secret/env/Docker socket, cap-drop/no-new-privileges, memory/CPU/PID/tmpfs limits, deadline45секунд и адресная уборка при Stop. Trusted harness использует actual PluginCatalog/private DI/routes/workers и6collections, меняя версии только scratch-копии `/tmp`, не source package. DLL не загружается в host или работающий TodoGraph. Dependencies/exports без dedicated fixture — compile-only Partial/Blocked, не generic PASS.
- Декларативные assertions: `workshop.checks.json`, например `{"requests":[{"path":"/api/plugins/my-plugin/ping","status":200,"contains":"pong"}]}`. 1–20GET к маршрутам этого плагина, без redirect/внешней сети; ответ до64КиБ. Без declarations проверяются только ABI/startup, не прикладное поведение. UI bundle — не браузерная/E2E-проверка. Проектные host-сервисы и зависимости других плагинов требуют отдельной поддержанной fixture; согласие не делает её доступной.

В существующем чате видны host-проверки снимков отдельно от модели, очередь/исполнение, ошибки и ограничения. Отсутствующая настройка вызывает адресный text request AInbox: настроить зависимость и «Продолжить», «Отложить» либо «Отмена». Во время ожидания draft/навигация/Stop доступны. После ответа host повторно проверяет условия; отказ/неизменившиеся условия не создают цикл согласий. Если канал не подключён/запрос не доставлен, UI сообщает это, а не изображает ожидание. При отмене проверка/запрос завершаются адресно; неизвестный исход запрещает автоматический новый запуск.

Успешный verifier — ограниченное evidence, не приёмка, полное покрытие, установка или включение. Нельзя вырезать нужную функциональность или подделывать assertions ради PASS. Подключение и расширение capabilities остаются отдельным явным решением.

Для новых сообщений ITR-042 отделяет размер стартового prompt от полной сохранённой
переписки: лимита20ходов нет. В `approvedContext.history` входят только целые точные
ходы в пределах byte budget; это не сокращённый пересказ. `historyAccess` явно
показывает priorTurnCount, includedTurns и complete. При неполном контексте агент
читает нужные исходные поручения, решения/отказы и отчёты через session/assignment-bound
`conversation_history(turn,offset,length)`: zero-based turn, UTF-16 offset, length1–8192,
nextOffset/nextTurn и content revision. Caller не задаёт chat/project/path/URL; новые
сообщения после закреплённого поручения недоступны ему как новая инструкция.

Справка о дочитывании передаётся до первого prompt, при continuation и recovery.
Отсутствие pin сохраняет точный прежний набор инструментов/permissions — исторические
intents не переписываются. Исторические данные не являются новым approval и не
снимают Stop/unknown/refusal. Source tools, SessionManagement и AInbox не обходятся.
Pending/Uncertain по-прежнему запрещают новое поручение до завершения/сверки.

Стартовый approvedContext остаётся до64КиБ, вся admission envelope — в прежнем96КиБ
guard. Oversized отдельный ход читается страницами, не режется в prompt. Storage
resource guard2МиБ относится к durable JSON, не к модели: новый слишком большой
файл отвергается до atomic replace, прежняя история остаётся читаемой. Этот срез
не мигрирует формат хранения и не обещает бесконечного архива; увеличение durable
объёма требует отдельно поддержанной доработки, не молчаливой обрезки/нового UUID.
Результаты проверки/публикации — ITR-042.

Diff всей основной копии включает и прежнюю работу: не доказательство авторства модели. Отчёт агента не равен независимой проверке или человеческому принятию.

Команды/сохраняемые сценарии/evidence — `tests/PluginWorkshopSmoke/README.md`. Controlled transport проверяет связывание UI/host; live fixture проверяет только самостоятельный existing/new выбор и README edit/read. Полная генерация, сборка/операционная проверка произвольного плагина и установка результата этим не доказаны.
