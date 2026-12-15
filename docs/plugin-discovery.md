# Публичные API плагинов и точки встраивания

Статус: связанная поставка опубликована локально26.11.2026: host-каталог/API и UI-точки,
владение комментариями в Diff1.1.0, независимые «Замечания»1.0.0. Реальный перенос и
owner GET comparison подтвердили12комментариев/32ответа/14квитанций без расхождений;
installed Chrome проверил24карточки двух источников, aliases и responsive UI.
Generic/actual package6collections и controlled workshop workflow прошли отдельно.
Это не обещание live LLM, произвольной сборки плагинов или исправности соседних пакетов:
команды, ограничения покрытия и известные блокировки — `.agent-work/tasks/plugin-discovery/`.

## Владельцы и идентичность

Плагин — отдельная папка с `plugin.json` в корне. `id` — уникальное стабильное
техническое имя, `name` — отображаемое название. Версия пакета, `apiVersion` ABI
и версия публичного HTTP-контракта — разные понятия. Manifest обнаруживается как
данные: его наличие не устанавливает, не активирует и не исполняет код.

Плагин владеет своими данными, их валидацией и прикладными действиями. Durable-данные
хранятся вне заменяемого кода. Чужой потребитель не читает БД/файлы/внутренние классы
владельца и не создаёт параллельную активную копию. Взаимодействие идёт через
публичный контракт владельца. AInbox — обращения к человеку, не транспорт данных.

Host владеет общим каталогом, обязательными проверками, UI-точками и lifecycle.
Optional-плагин каталога не подходит: эти границы должны действовать независимо от
пакетов и объяснять их отключение/недоступность. Host не приобретает бизнес-логику
обнаруженных операций.

Интеграция — **только динамическая**. Host не содержит связок вида «этот ID плагина
обслуживает такой экран/источник» и не импортирует implementation классы плагинов.
Потребитель находит совместимые декларации/публичный протокол, а не угадывает
назначение по названию. Конкретный ID передаётся как данные обнаруженного адресата,
не как условие прикладного поведения generic host/verifier. Data-only fixtures могут
содержать конкретные проверочные IDs, но runner не кодирует их смысл.

## Описание API

Необязательный раздел `api` в manifest — inert JSON, без CLR Type, delegate,
Endpoint/DI/serializer instances. Операция идентифицируется парой `(pluginId,id)`.

```json
{
  "api": {
    "contractVersion": "1.0",
    "description": "Локальные комментарии к Diff",
    "operations": [{
      "id": "comments.list",
      "description": "Прочитать сохранённые комментарии выбранного worktree",
      "method": "GET",
      "path": "/projects/{projectId}/review/comments",
      "context": "project",
      "readOnly": true,
      "parameters": [
        { "name": "directory", "location": "query", "required": true, "schema": { "type": "string" } },
        { "name": "before", "location": "query", "required": false, "schema": { "type": "integer" } }
      ],
      "responseSchema": { "type": "object" },
      "permissions": []
    }]
  }
}
```

Это фрагмент, не готовый plugin.json. Реальный владелец публикует содержательные
схемы данных своей операции. `path` относителен к `/api/plugins/<id>`; произвольный
host/port/URL, traversal, клиентские headers и commands не являются частью вызова.
`apiVersion:1` не означает `contractVersion:"1.0"`.

Каталог не выводит публичный контракт из всех внутренних маршрутов. Старый плагин
без декларации остаётся плагином без объявленного public API. Manifest и описания
должны укладываться в поддержанные лимиты; усечение схем/расширение лимита молча
запрещены. Схемы — описание данных; ограниченный primitive argument binder не
объявляется универсальным JSON Schema validator.

## Обнаружение и чтение

- `GET /api/plugin-catalog?projectId=<guid>` — лёгкий список доступности и UI-точек.
- `GET /api/plugin-catalog/<pluginId>?projectId=<guid>` — контракт выбранного пакета.
- SDK: `ModuleContracts.Plugins.IPluginPublicApi` — `CatalogAsync`, `DescribeAsync`,
  `ReadAsync(pluginId,operationId,contractVersion,projectId,arguments,token)`.

Лёгкий список содержит `contributionSlots`, чтобы потребитель мог выбрать совместимые
точки без чтения полных схем всех пакетов. Полные contributions/API читаются адресно.

Контекст проекта явный; отсутствие контекста не превращает проектную операцию в
глобальную. ID не является аутентификацией. Импорт SDK в isolated-плагин должен быть
привязан к вызывающему пакету, а не предоставлять чужой root provider.

Перед вызовом повторяются актуальные проверки caller/target, ownership, effective
enablement/dependencies и применимые permissions. Controlled Read принимает только
операцию с явным `readOnly:true` и поддержанным GET; само слово GET не доказывает
отсутствие побочных эффектов. Неподдержанные условия не объявляются выполненными.

Вызов идёт через действующий HTTP/private pipeline владельца, с прежними project
guards и lifetime leases. Результат — ограниченный detached JSON. Отказ/ошибка,
недоступность и неизвестный исход не превращаются в успешный пустой список.

Каталог не является event bus: уведомления о новых данных требуют отдельного
контракта событий/подписок, не входят в эту поставку.

## Атрибуция чтения и увеличенный ответ

После проверки одноразового допуска установленного вызывающего плагина host
передаёт в `HttpContext.Features.Get<PluginPublicReadContext>()` его `CallerId`,
`OperationId`, `ContractVersion`, `ProjectId`. Для прямого HTTP и root-чтения
feature отсутствует. Владелец сам проверяет допустимые операции и область проекта.
Для project/worktree GET с `readOnly:true` владелец может объявить `largeRead:true`:
только при вызове из установленного плагина ответ ограничен 6 МиБ (включает JSON
и кодирование страницы до 4 МиБ в base64). В остальных случаях остаётся 1 МиБ.
Проверяются и Content-Length, и фактические байты. Команды эти лимиты не расширяют.

## Контролируемые команды (подготовка плагина «Задачи», ITR-002)

Additive SDK `IPluginPublicApi.CommandAsync(pluginId, operationId, contractVersion,
projectId, arguments, input, token)` — отдельный **caller-bound** путь установленного
плагина. `input` — `JsonElement`, не произвольный CLR-объект. Старые реализации SDK
по умолчанию возвращают unsupported; прямого HTTP/DI/native/shell fallback нет.
Состояние проверки и локальной публикации — `.agent-work/tasks/tasks-plugin/ITR-002-controlled-plugin-commands.md`.
Наличие этого раздела не объявляет готовыми «Задачи», Jira, создание worktree или research.

Первый срез поддерживает только проектный/worktree **POST** с явным `readOnly:false`,
пустыми `permissions` и отдельным `requestSchema` типа object. В его `properties`
обязателен `requestId:{type:"string",format:"uuid"}`, а в `required` — `requestId`.
Тело требует непустой UUID в формате D; предел64КиБ UTF-8/depth16, повторяющиеся JSON
ключи и top-level `projectId` запрещены. Путь/примитивные URI-аргументы — прежние;
projectId берётся из контекста SDK, не аргументов/тела. Прикладную валидацию и смысл
схемы обеспечивает владелец, это не полный JSON Schema validator. Старые POST
декларации без requestSchema остаются описуемыми, но не становятся вызываемыми.

Host повторяет caller/target ownership/disabled/dependencies и exact-version/declaration
проверки **после lease текущего поколения**, проверяет одноразовый admission и digest
точного тела до private handler. Реальный вызывающий пакет назначает private SDK,
не поле запроса. В `HttpContext.Features.Get<PluginPublicCommandContext>()` владелец
получает `CallerId/OperationId/ContractVersion/ProjectId/RequestId`. Это происхождение,
не разрешение: владелец обязан проверить актуальное согласованное действие/политику
и вести durable идемпотентные квитанции по RequestId; согласие нельзя вывести из
каталога, текста Jira или самого вызова. Host сам отказывает прямому POST на объявленный
requestSchema-маршрут без ticket до private handler, используя штатное ASP.NET
route-template сопоставление; контроль не зависит от самопроверки DLL. Владелец
использует host feature для своего admission, не похожий клиентский header/body.
Включение и native permissions не расширяются.

У транспорта **нет автоматического повтора**. После возможной отправки timeout,
отмена, потеря/не-JSON/слишком большой ответ или redirect дают
`PluginCommandOutcomeUnknownException` с исходными адресом и RequestId. Сохраняйте
payload/контекст и читайте адресную квитанцию владельца; не выдавайте новый ID и не
повторяйте POST автоматически. Host не реализует durable дедупликацию бизнес-команд.
Ответ содержит прежние `pluginId/operationId/contractVersion/statusCode/body` и
`requestId`; HTTP-успех сам по себе не означает выполнения команды, а HTTP-ошибка не
доказывает отсутствия её эффектов. Конкретный исход подтверждает квитанция владельца.

Нет глобальных команд, PUT/PATCH/DELETE, generic HTTP invoke endpoint или нового
инструмента мастерской. Root `CommandAsync` запрещён: реальный вызов идёт только из
bound SDK загруженного caller-пакета. `plugin_api_read`/ReadAsync по-прежнему разрешают
только readOnly GET, неподдержанные permissions отклоняются. Каталог отдельно
публикует `controlledCommandMethods`, `commandCallerBound`, `commandProjectRequired`,
`commandBytes`, `commandDepth`, `commandAdmission`; проверяйте фактический host.
Для автора актуальные SDK/ограничения передаются до работы и при продолжении/recovery;
старые pinned intents и tool grants не обновляются автоматически.

Actual DLL/HTTP/caller/target/receipt/6collections fixture —
`tests/PluginCommandsSmoke/README.md`. Существующий offline `public-read-json-v1`
этот POST-сценарий не доказывает и не разрешает устанавливать пакет.

## Необязательные источники

Локальные комментарии сохраняет Diff (`git-changes`), где происходит комментирование.
«Замечания» — отдельный UI-only плагин, который динамически обнаруживает совместимые
sources и объединяет их публичные проекции/панели. Общий источник UI объявляется
через `worktree.remarks`; данные и действия остаются у владельца. Он не импортирует
конкретный исходный пакет и не содержит ветви по ID Diff/GitLab. Public HTTP API
владельца также обнаруживается через общий каталог для backend/агентских потребителей.
Это **optional data integration**, не обязательная manifest lifecycle dependency.

Если Diff отключён, весь потребитель не отключается. Другие источники/навигация
продолжают работать; локально видны причина и путь восстановления. Прежний успешный
снимок может оставаться в текущем представлении с честным временем и ошибкой свежести,
но не становится вторым durable-хранилищем. Данные владельца не удаляются.
Полное отключение владельца не обходится чтением его БД или legacy endpoint.
Отдельное отключение UI при работающем read API требует отдельного поддержанного
контракта, а не подмены значения существующего disabled.

## UI-точки

### Адресный выбор объявленного действия (worktree-create-ui-v1)

`ContributionSlotController` дополнительно принимает optional
`selection: {pluginId, element}`. Это техническая адресация **уже объявленного**
contribution выбранного slot, не новая точка и не permission. Значения получает
потребитель из публичного owner API, не из догадки по названию пакета/элемента.
Host descriptor slot/scope, project ownership/disabled, same-origin entry и проверки
до/после import остаются обязательными; соседние элементы той же toolbar не монтируются.
Отсутствующий selection даёт адресную ошибку, а не успешную пустую панель.

Публичный `creation.ui` владельца worktree описывает `worktree-create-ui-v1`:
`{protocol,slot,element}`. Его UI реализует `openWorktreeCreation(input)` с JSON-данными
`bindingId,consumerId,consumerContract,description,previousRequestId?,nativeRequestId?`.
Mount/open не исполняют Git/ИИ. Одна и та же форма используется списком и потребителем.
Потребитель не импортирует исходники владельца и не вызывает его private endpoints:
ими пользуется собственный загруженный UI владельца в прежних host guards.

Перед native AI/manual submission UI вызывает owner tracking bridge; backend
владельца через `IPluginPublicApi.CommandAsync` обращается к объявленной операции
потребителя `worktree-creation.track` с `{requestId,bindingId,kind,previousRequestId,
model,variant}`. Actual caller связывает host. Потребитель проверяет binding/project/
owner/link revision и сохраняет original native RequestId до подтверждения tracking.
При отказе/unknown tracking native submit не отправляется. Ни callback URL, ни UI
event не являются разрешением/квитанцией успеха; произвольных callback операций нет.

Событие `worktreecreationchange` — только сигнал перечитать; связь подтверждается
серверным `creation.result` по точному project/native RequestId. Unknown/Question/
Failed не считаются созданным worktree. Original intents/receipts не мигрируются
массово, старый backend восстановления остаётся. Смена ручной связи даёт
CreatedUnlinked, не перезаписывает её. Нужен совместимый пакет обоих владельцев;
без него показывается адресный запрос восстановления, не запасная копия формы.

Границы/проверки/публикация: tasks-plugin ITR-026. Эта интеграция не добавляет инструмент
автозапуска агентам мастерской, права подключения кода или research/coding.

Плагин объявляет `contributions` в manifest. Host публикует фактически поддержанные
slots с контекстом, правилами размещения/активности и title/lifecycle requirements.
Произвольная синтаксически допустимая строка slot не доказывает поддержку renderer.

| Slot | Назначение |
| --- | --- |
| `page` | Глобальная страница и пункт навигации; не глобальный доступ проектному пакету |
| `project.tab` | Видимая вкладка проекта, route по plugin ID и element |
| `project.content` | Плагинное содержимое экрана `/projects/<projectId>/content`: заголовок, навигация и разделы принадлежат плагину |
| `worktree.tab` | Самостоятельный раздел выбранного worktree |
| `worktree.panel` | Открытая панель внутри worktree независимо от выбранного раздела |
| `repository.toolbar`, `worktree.toolbar` | Действия соответствующего контекста |

Существующие специализированные slots сохраняют свои ограничения. Для новых
проектных вкладок и панелей обязательны понятный `title` и адресность по element;
один плагин может объявлять несколько contributions. Не требуется host-ветка по ID.

Вкладка может объявить bounded `aliases` для обратной адресации. Host разрешает alias
по декларациям, не содержит mapping на конкретный plugin ID. Конфликт/зарезервированное
имя отклоняется явно. Для пользовательских маршрутов применяется обычная совместимость
версии host; наличие aliases в manifest не делает их поддержанными старым host.

### Приоритет и позиции

Пользователь выбрал авторский приоритет, без интерфейса перестановки. Внутри каждого
slot сначала сортируется `order` по возрастанию, затем ordinal технический ключ
`(pluginId,slot,element)`. Порядок загрузки/регистрации, отображаемое имя или время
ответа не определяют позицию. У одного плагина может быть несколько элементов.
Host не выдаёт постоянный последовательный номер и не меняет order соседей при
отключении; после включения относительный порядок восстанавливается. Это не обещание
неизменного абсолютного номера среди скрытых/добавленных элементов.

Project tab использует обычный route lifecycle: уход снимает компонент, сохранность
необходимого nonsecret draft обеспечивает владелец. Worktree panel располагается
в companion-области на широком экране, последовательно с основным содержимым на
узком. У каждого contribution независимые загрузка/ошибка/retry; медленный сосед
не скрывает готовые области и навигацию. Панель не вытесняет composer чата.

Контекст передаётся свойством, не является разрешением. Плагин обрабатывает смену
project/directory/epoch/active, поздние ответы и final unmount; освобождает свои
listeners/timers/ресурсы и не сохраняет секреты после смены контекста.

### Экран проекта — `project.content` (ITR-097)

Это additive точка на отдельном адресе `/projects/<projectId>/content`, не
автоматическая замена `/projects/<projectId>`, установка или активация пакета.
Host предоставляет только маршрутизацию, generic loader и состояния недоступности;
плагин владеет заголовком, навигацией и разделами. Контекст — `projectId/epoch/active`,
без выдуманной directory. Порядок нескольких contributions — обычный order/ordinal key.
Публичный section/subroute/alias протокол этим не добавлен.

При отсутствии владельца/disabled/ошибке нет подстановки прежнего экрана. Повтор
чтения/импорта относится к этой области; загрузка/ошибка фонового чтения сохраняют
уже подключённый DOM/ввод и время последнего успешного чтения. Подтверждённое
отключение снимает contribution. При смене проекта прежний UI снимается, поздний
import не монтируется в новый scope. Чтение/подключение не выполняют запись.

В этом промежуточном срезе управление остаётся на действующих адресах
`/projects/<id>/settings#plugins` и `/plugins`; новый реальный плагин и переключение
основного экрана — отдельные итерации. Не удалять путь восстановления управления
при последующем переносе настроек. Состояние фактической проверки/публикации —
`.agent-work/tasks/service-management-launch-plugin/ITR-097-project-content-host-slot.md`.
Сохраняемый actual HTTP/Chrome сценарий — `tests/ProjectContentSmoke/README.md`.

### Context scopes v1 — общий SDK встраивания

В source SDK `todograph:ui/contributions.mjs` контроллер получает scope из фактического
descriptor выбранного slot: `context: "project"` требует только непустой projectId,
`context: "worktree"` также требует directory. Нельзя передавать выдуманный directory
ради проектной панели. Старый string/id-only descriptor консервативно остаётся
worktree-scoped; неизвестный/global scope этим контроллером не исполняется.

Descriptor может дополнительно объявить `requiredContextFields` — уникальные имена
из `projectId`, `directory`, `file`. Неизвестные требования не игнорируются. Это
поддержка SDK, **не объявление новых slots**: встраивание допустимо только когда
реальный host catalog объявил точку и действующий renderer-владелец её предоставляет.
Список worktree пока не перенесён по самому факту появления этого SDK.

Для выбранного файла передаётся необязательное data-only поле:

```javascript
context.file = {
  id: 'opaque-file-id', path: 'src/file.cs', comparison: 'Staged', // пример контекста Diff
  version: { id: 'opaque-version', kind: 'ContentFingerprint' }
};
```

Файловый контекст всегда требует directory, даже когда базовый descriptor проектный.
comparison и version.kind — opaque строки: общий SDK не содержит протокол конкретного
viewer. Плагин-владелец отдельно объявляет/проверяет свой набор сравнений и версий.

Не передавайте полный patch, содержимое файлов, credentials или команды. Контекст
проходит bounded JSON-detach (aggregate128KiB; projectId64, directory/path32768,
file id/version id4096, comparison/version kind128 символов; epoch — неотрицательный safe integer).
Caller и child получают разные объекты. Версия остаётся opaque evidence, не approval.
В адрес lifetime входят projectId/directory/epoch и file.id/path/comparison/version:
смена файла или версии снимает прежнее подключение и отбрасывает запоздалый import.
Обновление metadata/active при том же адресе передаётся в существующий element без
замены DOM; владелец element обязан сохранять черновики при применимых обновлениях.

Ошибка перечитывания каталога сохраняет последний подтверждённый UI/время с явным
error. Но подтверждённое исчезновение slot или ужесточение scope снимает устаревшие
actions; retry не обходит missing directory/file. Ownership/effective disabled и
same-origin asset проверки остаются; backend повторно проверяет адрес/expectedVersion
перед stage, сохранением комментария или другим действием. Discovery не авторизует.

This is not a background snapshot worker: SDK address/lifecycle не заменяет фон
плагина-владельца, snapshot API или проверку готового пользовательского сценария.
SDK bundled в JS потребителя при сборке: source-изменение не обновляет установленные
пакеты; нужен проверенный штатный package update, не host asset deploy.
`owner_rules` передаёт этот документ и фактический source SDK до работы и при recovery.
Проверки/границы: `.agent-work/tasks/worktree-loading/ITR-007-scope-project-and-file-contributions.md`.

### Навигация из содержимого плагина

`todograph:ui/navigation.mjs` предоставляет
`navigateContribution(element,{slot:'worktree.tab',alias,query?,fragment?})`.
Поддержан только текущий worktree: не произвольный URL или другой проект.
Host независимо проверяет исходный mounted contribution, scope/epoch/active,
bounded intent и актуальную доступность alias; защищённые адресные query keys
нельзя переопределять. Нет ветвей по конкретным alias, query keys или plugin IDs.

Возвращаемый `true` означает обработку совместимым host, включая видимый отказ
при недоступной цели, а не гарантированную навигацию. При `false` источник сохраняет
ввод и показывает локальную ошибку. Host не включает и не устанавливает цель,
не подменяет её вкладкой чата. Неуказанный fragment и прочие query сохраняются.
Пределы intent и точная семантика находятся в самом SDK; старый host без handler
не становится совместимым от одного обновления JS пакета.

## Разовый перенос прежнего хранилища

Согласован разовый назначенный snapshot через updater, не постоянное runtime
разрешение экспортировать legacy-БД. `IPluginImportSnapshots` привязан к caller;
плагин не выбирает recipient или путь. Назначение immutable, проверяется по
ownership/identity/SHA256/размеру; неизвестное или частичное состояние не считается
пустым архивом. Host хранит snapshot вне executable пакета, а владелец сам атомарно
импортирует поддержанный формат с сохранением истории/ID и fence повторного импорта.
Наличие исходников SDK не подтверждает production cutover; статус — ITR-008.

При переносе review worker native cleanup остаётся внутри SessionManagement:
[ограниченная остановка read-only запуска](session-readonly-cleanup.md).

## Мастерская

`plugin_catalog` отвечает «какие исходники можно изменить»; runtime discovery —
«какие публичные возможности доступны сейчас». Адрес хранения общего чата не
является целевым проектом и не даёт права использовать его runtime.

Новое поручение получает объяснение manifest, SDK, API discovery и UI slots до
первого действия. Руководство закрепляется в intent и повторяется при продолжении
и восстановлении; старые intents/native permissions не переписываются. Tool set
версионируется. Нельзя менять exact guard contract ради добавления подсказки.

Контролируемое чтение принимает plugin ID, operation ID, версию, явный контекст и
аргументы, не произвольные URL/методы/headers. Deny-all shell/write/native boundaries,
SessionManagement и AInbox human decisions сохраняются. Создание исходников,
проверка и подключение пакета остаются разными действиями.

Поддержанный integration verifier использует dedicated host-owned contract fixture
в прежнем offline Docker. В evidence указываются покрытые provider/operation/version
и синтетические данные. Такой PASS проверяет взаимодействие потребителя, не весь
реальный provider или browser/native E2E. Непокрытые dependencies/exports по-прежнему
не получают ложный runtime PASS; произвольные пакеты/production данные не монтируются.
