# Плагины TodoGraph (ABI v1)

## Ошибки подключения UI — wish10

Владелец механизма — платформенный UI SDK; первый потребитель — список `git-worktrees`.
Отдельный плагин не может сообщить о собственном неудавшемся импорте. SDK не получает
Git/AInbox/бизнес-команды и не меняет manifest/backend ABI, ownership или disabled.
Общий контейнер и его граница согласованы пользователем в wish10.

```js
import 'todograph:ui/contribution-boundary.mjs';
import 'todograph:ui/contribution-slot.mjs';
html`<tg-contribution-boundary .projectId=${this.projectId}>
  <tg-contribution-slot-v2 slot-name="repository.toolbar" .context=${this.context}></tg-contribution-slot-v2>
  <!-- В том же контейнере — связанные строки/другие UI-точки владельца. -->
</tg-contribution-boundary>`;
```

- Контейнер размещается владельцем в обычной компоновке, перед связанной областью;
  нет portal, глобального DOM поиска или специального поведения по ID плагина.
- Ближайший контейнер принимает composed `contributionstatus` от своих mount-элементов,
  группирует общий каталог отдельно от конкретных владельцев и освобождает источники
  при окончательном disconnect. Это локальный UI lifecycle, не публичный API команд.
- Ошибка общего каталога не приписывается плагину. Для известного владельца используется
  `record.pluginName` из проверенного `summary.name`, не `record.title` отдельного действия.
- `discovery.errorKind=context` означает отказ контекста; `catalog` — ошибку чтения
  каталога. Подробная исходная причина доступна отдельной кнопкой, не основным сообщением.
  `discovery.updatedAt`/`record.updatedAt` отражают только успешную проверку своего источника.
- «Повторить загрузку» — UI-003 outlined/gray, один явный retry в контейнере за раз;
  затронутые mount-источники перечитываются последовательно, успешные соседи не remount.
  Кнопка ждёт чтение/монтирование, сохраняет ошибку до результата и не вызывает mutation.
  Каталог/объявления и guards до/после import по-прежнему проверяются controller-ом.
- Mount v2 нужен для сосуществования пакетов с разными bundled SDK: уже зарегистрированный
  старый `tg-contribution-slot` не переопределяется. Старые потребители автоматически не
  мигрируют. Без контейнера v2 даёт локальное понятное сообщение; группирование требует
  явного контейнера владельца. После установки нового JS обновите открытые вкладки.

Проверки, установленная версия и ограничения: [wish10](plugin-ui-connection-errors.md).

## Командный режим существующего каталога запуска — source ITR-048

Необязательный manifest `launchCommands` объявляет owner в **том же**
`IApplicationLaunchProviders.ReadAsync`/project selection/binding, без managed engine
или process handle. Это inert metadata, не исполнение/установка/consent и не второй
реестр native runs. Нужны explicit isolated-v1 backend, scoped
`worktree-mutation-guard-v1`, непустой ordered `launchPresentation` и собственный API.
Смешивать этот режим с exports `application-launch-provider`/`application-launch-engine`
нельзя; старый managed режим остаётся неизменным для прежних потребителей/истории.

```json
"launchCommands": {
  "contract": "application-launch-commands-v1",
  "apiContractVersion": "1.0",
  "resultContract": "owner-control-v1",
  "start": "launch.start",
  "stop": "launch.stop",
  "status": "launch.status",
  "observations": "launch.observations",
  "actions": [{
    "id": "build", "component": "Web", "title": "Пересобрать UI",
    "description": "Только явно запрошенная сборка, без перезапуска",
    "contract": "owner-build-v1", "command": "launch.build", "status": "launch.build-status"
  }]
}
```

Все ссылки — уникальные operation IDs ЭТОГО owner; имена/версии/структура проверяются
до исполнения DLL, не угадываются по package ID. `apiContractVersion` точно совпадает
с declared api.contractVersion. Start/Stop/action — project POST, readOnly=false,
`hostAdmission: application-command-v1`, required typed body `requestId` UUID,
`directory` string, `component` string, `expectedProfileVersion` string,
`expectedBindingRevision` integer. Status — worktree GET с required query strings
`directory/component/runId`; observations — `directory`; action status —
`directory/component/operationId`. Дополнительных URI bindings нет, кроме host
projectId; permissions должны быть пустыми (поддержка permissions не расширена).
До32 actions, только components из presentation; описание/название bounded. Actions
имеют собственный исходный operation UUID; Stop адресует lifetime UUID компонента,
не отменяет отдельную build operation и не запускается из Dispose.

`ApplicationLaunchProviderInfo.Commands` содержит detached metadata; для managed
режима поле отсутствует в JSON. Discovery проверяет actual Running/ownership/
disabled/dependencies, но не вызывает owner command callback. Public API Describe
тоже возвращает `launchCommands`; `limits.launchCommandContracts` сообщает поддержку
протокола, не наличие/доступность конкретного owner или разрешение на действие.

Команды вызываются прежним installed caller-bound `IPluginPublicApi.CommandAsync`;
root/model/raw HTTP не получают обход. Владелец проверяет UUID/input/context и хранит
native receipts; transport/admission не заменяют consent/idempotency. `resultContract`
позволяет потребителю сверить owner controlContract; договорённые адресные поля —
worktree/component/runId (для действия operationId), state/outcome. Native состояние
и его смысл принадлежат owner. Unknown/not-found/unreachable не означают stopped и
не разрешают повтор. Сначала сохраняется намерение/UUID, затем одна передача; при
потере ответа читается только исходная receipt/status, без повторного POST.

Old managed Start/component/action endpoints отказывают command-only owner ДО
создания новой managed attempt/instance; история и read-only original receipts не
переписываются. Нельзя реализовать «совместимость» фиктивным engine/handle или
Supported=true для старого интерфейса. Selection сохраняет прежний PluginId/Revision;
отключение/потеря пакета не очищает binding/durable guard requirement.

Изменение command-mode декларации — общий contract change: scoped publisher/installer
отказывают, применяется отдельно согласованный полный host/package путь. Та же
декларация с новой версией пакета допускает existing scoped path после проверки.
Canonical offline metadata preflight знает схему, но нового business-runtime profile
не получает: guard/dependencies без dedicated fixture остаются Partial/Blocked.
Это source catalog/selection этап, ещё не установленный SM adapter/UI/cutover.

## Consumer mutation lifetime — source ITR-045

`IPluginWorktreeMutations.ExecuteAsync(expected, callback, token)` — отдельный
caller-generation-bound import для **фактической awaited mutation**, не enqueue.
Expected содержит исходные ProjectId/RequestId/Repository/Directory. Host подтверждает
адрес, сам выбирает owner по host-only admission; потребитель не передаёт ownerId,
callerId или contract и не получает освобождаемый native guard. Это не consent,
journal, sandbox, permission на установку или право повтора неизвестного исхода.
Импорт привязан к immutable identity конкретного private поколения, а не только ID
пакета: Starting/Draining/Stopping/устаревшая identity отказываются до callback.

`IWorktreeMutationAdmission` и `IWorktreeMutationAdmissionScope` — host-only contracts,
**не импорты плагина**. Policy держит project/repository admission, возвращает исходный
подтверждённый context, выбранный binding owner и durable required contract, повторно
проверяет их после acquisition. Отсутствие policy — отказ до callback без fallback.
Runtime требует доступность выбранного owner даже до первого pin; если текущий owner
объявляет guard, он вызывается и при ещё-null durable requirement. Pinned requirement
не исчезает от missing export/owner/disabled; неизвестный contract отказывается.

Один host budget 4 active/0 waiting общий для прежнего owner seam и нового import,
API и workers; слот занят от admission до окончания async cleanup. Consumer и owner
generation leases удерживаются через callback/finally, guard/admission/DI cleanup.
После awaited acquisition повторяются policy/ownership/disabled/dependency/root
checks. Private exceptions передаются только как shared host errors без private
Type/inner exception; завершённый host task не должен удерживать private delegate.

Callback использует **переданный ему token** для вложенной работы. Full shutdown
сначала отменяет mutation token/закрывает новые admissions, затем выполняет прежний
последовательный slot drain: worker не должен ждать собственного stoppingToken,
который будет отменён только после drain. Отмена не освобождает guard раньше реального
callback/finally и async cleanup; нет WaitAsync(token) вокруг callback, process Stop
или принудительного завершения. Scoped reload ждёт completion или отказывает по
deadline без публикации, а не отменяет mutation ради выгрузки пакета.

ITR-046 подключает source production policy `WorktreeMutationAdmission`: прежняя
binding/root, ProcessRun idle observation, current targeted Git registration и общий
repository lease + project runtime admission. Normal/permanent/archive/missing
удаление вызывает import на actual execution, не enqueue. Host владеет единственным
repository lease; прежние incarnation/HEAD/content/absence/consent/journal checks
остаются у git-worktrees. Unknown/недоступный каталог не разрешает удаление: mode-specific
проверки обязательны. Чтение существующей normal receipt остаётся read-only и работает
после удаления регистрации, не запускает callback повторно.
Изолированная ITR-045 worker fixture с controlled policy сама по себе не доказывает
production admission; actual ITR-046 proof и deployment фиксируются отдельно. Это
ещё не установленный safe cutover SM. ProcessRun idle read не является атомарным
межсервисным start lock. Не возвращать второй PluginGit.Lease внутрь guarded callback.
Нет нового workshop tool/native grant/verifier profile/установки этого среза.

## Обязательная защита в launch binding — source ITR-043

Для declared `application-command-v1` host берёт guard contract из **текущего
manifest export**, не из input. Если owner объявляет `worktree-mutation-guard-v1`,
host до callback durable закрепляет в прежней project launch binding contract и
нормализованный repository root. Start здесь не захватывает exclusive mutation
guard (это запретило бы сам запуск): сохраняется только обязательность будущей
проверки. Native runs/UUID/state/cleanup остаются у canonical owner, второй таблицы
или launch registry не появляется. Это не installation/activation/consent.

Добавлены два nullable поля `WorktreeGuardContract`/`WorktreeGuardRepository`.
Upgrade старых строк сохраняет прежний PluginId/Revision и оставляет поля null:
просмотр каталога или старая история не фабрикуют requirement. Pin не меняет revision
пользовательского выбора; CAS Bind дополнительно сравнивает safety-поля, чтобы
параллельная старая запись не затёрла первый pin. Ошибка записи отказывает до callback.
Pin остаётся даже после отмены/ошибки ответа после dispatch, не доказывая native effect.

Requirement переживает restart/disable/missing package и удаление export из нового
пакета. Missing export на следующей команде — отказ, не legacy fallback/no activity.
Неподдержанный contract/повреждённая половина pin/несовпадающий persisted root —
ошибка без очистки requirement. Другого launch owner выбрать нельзя до отдельного
проверенного перехода/quiescence. В read selection возвращается причина ограничения;
автоматического clear/rebind/recovery, нового разрешения и workflow AInbox не добавлено.
Корень Project сейчас не имеет supported setter/update endpoint; несовпадение,
например после внешнего изменения БД, блокирует чтение binding/dispatch/rebind,
а не перепривязывает защиту к новому репозиторию. Это не защита от админского удаления БД.

Host-only `IApplicationCommandAdmission` имеет совместимый overload с manifest
contract: default старой реализации отвергает non-null требование, а прежний
null-contract путь сохраняет прежний API. Existing constructor binding не изменён.
Клиент не выбирает contract через body и не получает новый native scope.

ITR-045 добавляет consumer worker import/lifetime, ITR-046 — source production
policy и actual normal/permanent/archive/missing removal. SM export/
safe legacy cutover и установка остаются отдельными проверяемыми срезами. Обычная
смена owner/root при pin не поддерживается, согласие не делает recovery реализованным.
Не удалять/переписывать requirement или старые receipts вручную ради разблокировки.

## Guard владельца worktree — source ITR-042

Новый explicit isolated-v1 export `worktree-mutation-guard-v1` требует ровно одну
обычную scoped регистрацию `IPluginWorktreeMutationGuard`, matching PluginId и
Contract=`worktree-mutation-guard-v1`. Missing/undeclared/duplicate/keyed/singleton
регистрация, неверные metadata и неизвестные exports отказываются до старта workers.
Старый host/installer не объявляется совместимым; marker не разрешает установку.

`EnterAsync(WorktreeMutationContext, token)` возвращает private IAsyncDisposable.
Это НЕ plugin import/root service/public HTTP/model tool и не process handle.
Текущий source содержит host-internal execution seam: host выбирает owner,
проверяет ownership/disabled/dependencies и текущий repository, удерживает
IsolatedExportLease и guard до полного окончания awaited callback, guard.DisposeAsync
и private scope cleanup. После acquisition повторяет availability/repository checks.
Один host runtime допускает4active scope, очередь0, общий budget для будущих API/
worker. Переполнение отказывает до входа в private guard; это не автоматический retry.

Отмена не доказывает окончания callback/finally: раннего WaitAsync(token)/release
нет. После Enter отказ/cancellation освобождает guard без callback; после начала
действия результат не считается rollback. Ошибки private guard/callback/cleanup
выходят только как shared host error без private Type/stack/inner references.
Reload и full shutdown ждут tracked scopes; Dispose никогда не должен посылать Stop.
Не отдавать guard потребителю для добровольной проверки/раннего release и не
подменять этим authorization, Git identity, consent или mutation journal.

ITR-043 добавляет durable binding/root pin (см. выше); этот lifetime proof сам по себе
не доказывает consumer worker import ITR-045, repository mutation lock, реальное удаление или canonical SM adapter. Context содержит project/исходный
RequestId/абсолютные repository и directory, но сам по себе не подтверждает право
изменения. Host-only primitive не является законченной policy безопасного удаления.
Lifetime и durable requirement не заменяют будущую policy actual worker mutation.

Workshop получает SDK и ограничения в owner_rules до работы/при continuation/recovery;
native fixture не равна bounded offline verifier. Новый export без dedicated offline
profile остаётся compile-only Partial/Blocked, без shell/provider fallback или
удаления declarations ради PASS. Нет автоматического исполнения найденного source.
Проверки/границы/состояние публикации — unified-service-management-launch/ITR-042.

## Host admission независимой команды — source ITR-038

Публичная project POST operation может объявить
`"hostAdmission": "application-command-v1"`. Только controlled command с
`readOnly:false`/requestSchema; дополнительно обязательны input-поля `directory`
(string), `expectedProfileVersion` (string), `expectedBindingRevision` (integer)
и прежний `requestId` (string, format uuid). Маркер на GET/global/без этих полей,
неизвестное значение или иной регистр имени отвергаются до исполнения пакета.
Старый host этот source-контракт не поддерживает и не должен его молча игнорировать.

Используется прежний caller-bound `IPluginPublicApi.CommandAsync`, не новый агентский
инструмент и не raw HTTP. Host после проверки one-use ticket/body/current declaration
сам вызывает host-only `IApplicationCommandAdmission`; плагинам этот интерфейс не
импортируется. Отсутствие реализации — отказ до callback, без direct/shell/engine
fallback. `limits.hostAdmissionContracts` описывает поддержку parser/enforcement,
не наличие реализации, разрешение или доступность конкретного проекта.

Реализация TodoGraph проверяет текущий project/linked Git worktree, архивированный
RepositoryWorkspace, process idle, ожидаемый профиль/привязку и старый journal,
включая Unknown. Короткий scope использует прежний project admission и общий
`PluginGit.Lease`, удерживается самим host до завершения response callbacks/private
scope. Конкурентный profile/binding/legacy dispatch и Git mutation не обходят его.
После ожидания host повторяет caller/target availability. Текущая граница project-wide
консервативна: до32проектов, одна короткая передача на проект, явный отказ без очереди.

`PluginPublicCommandContext.HostAdmission` — только host feature, не значение из body.
Он подтверждает применённую проверку, не user consent, native ownership, завершение
команды или откат. Даже явный HTTP409 может прийти после эффекта; исходный UUID/input
сохраняются, автоматического replay нет. Native receipts принадлежат исполнителю.
Release scope никогда не вызывает Stop. После ACK scope не владеет долгой activity:
защита продолжающегося приложения/сборки и removal после host restart — отдельная
ещё не подключённая граница, не свойство этого marker.

Это source/fixtures этап, не installed cutover ServiceManagement. Старые engine/
provider/UUID/history и UI ещё не переключены. Полная постановка/проверки/ограничения:
`.agent-work/tasks/unified-service-management-launch/ITR-038-mandatory-command-boundary.md`.

## Необязательная информация в строке worktree — source ITR-041/042

В manifest UI contribution может объявить `"optionalInformation": true` только
для `repository.row-tags`; поле строго boolean и с точным написанием. Отсутствие
равнозначно `false`. Это presentation policy, не разрешение и не зависимость:
ownership, disabled, permissions, scope и повторная проверка перед import и после
него сохраняются. В каталоге `optionalInformationSlots` содержит slot только если
все contributions данного плагина в нём optional. Смешанный slot сохраняет
диагностику обязательной части. Необязательная запись может исчезнуть при
подтверждённой недоступности или при истечении заданного SDK срока ожидания.
Неоднозначный `TypeError` сам по себе не подтверждает недоступность: после такого
отказа импорта SDK уточняет доступность по каталогу и, если декларация всё ещё
действует, проверяет только тот же owner asset без redirect (`404/410` подтверждают
отсутствие). Общие ошибки каталога, нарушения контракта, ошибки синтаксиса и
вычисления, security/permission errors остаются диагностикой, если нет отдельно
подтверждённой недоступности. Некорректная декларация не импортируется.
Старый host нельзя считать поддерживающим этот контракт.

Только для `repository.row-tags` SDK объединяет одновременные чтения в пределах
экземпляра модуля: ключ учитывает origin, fetcher, проект/URL и фазу. Catalog,
resolve и проверки до/после import не делят один ответ. Проверка после import
не присоединяется к уже начатому чтению. Общий предел — 4 активных и 24 ожидающих
разных запроса; переполнение диагностируется, последующий refresh может повторить
чтение. Отмена одной строки не отменяет чтение соседей; завершённые ответы не
кэшируются. Разнесённые во времени refresh и отдельные вкладки не объединяются.

Первый потребитель — tasks: приватное чтение собственной сохранённой Jira-связи
для текущего проекта и владельца каталога. Требуется тот же нормализованный путь
и точное совпадение сохранённой ветки (`null` только с `null`). Ветка не находит
Jira-задачу; повторное использование пути с той же веткой не различается.
Нет agent API или обязательной зависимости git-worktrees от tasks.
Ссылка строится из закреплённого HTTPS account и проверенного ключа.
Квитанции подтверждённой привязки, отвязки и сохранения подключения инвалидируют
снимки сразу в документе и уведомляют вкладки того же origin через BroadcastChannel.
Существующее чтение страницы Tasks замечает смену закреплённого аккаунта и ревизии
связи у задачи, присутствующей в обоих ответах, в том числе после автопривязки.
Уведомление не передаёт данные тега и не заменяет чтение у владельца. Без уже
открытой страницы, наблюдающей изменение, нет гарантии мгновенно заметить внешнее
изменение или фоновую автопривязку. Следующее наблюдение Git запускает перечитывание;
без свежего наблюдения тег скрывается не позднее трёх минут по сроку снимка.
Нового периодического Jira-опроса нет. Это
source и isolated tests, не подтверждение установленного UI: ITR-041/042 в
`.agent-work/tasks/tasks-plugin/`. Новая contribution/изменение optional policy —
изменение контракта, не обещание совместимого scoped update; публикация требует
отдельного согласия и preflight штатного host/package пути.

Целевая архитектура общих и проектных плагинов, их разработки с ИИ внутри
TodoGraph и самоулучшения зафиксирована в [отдельном решении](plugin-development-and-self-improvement.md).
Оно отделяет согласованное направление от уже работающего контракта ниже.

Связанная доработка discovery/владения комментариями/UI-точек опубликована локально26.11.2026:
[публичные API и UI-встраивание](plugin-discovery.md), evidence/status —
`.agent-work/tasks/plugin-discovery/`. Additive `api`, `IPluginPublicApi`, `project.tab`
и `worktree.panel` проверены в actual host/private HTTP и controlled Chrome fixtures;
Diff1.1.0/«Замечания»1.0.0 установлены, реальная история и installed UI проверены отдельно.
Для другой установки совместимость всё ещё проверяется по её фактическому каталогу,
а не только по этому документу. Ограничения и команды — в указанном evidence/status.

Подготовка межплагинных project POST для «Задач» — отдельный additive caller-bound
`IPluginPublicApi.CommandAsync` с requestSchema/RequestId и unknown-outcome контрактом:
[контролируемые команды](plugin-discovery.md#контролируемые-команды-подготовка-плагина-задачи-itr-002).
Это не command-tool мастерской, user consent или готовый Jira/research сценарий;
фактическая проверка/публикация — `.agent-work/tasks/tasks-plugin/ITR-002-controlled-plugin-commands.md`.

Плагинные владельцы списка worktree/Diff и серверных read snapshots описаны в
[контракте фоновых снимков](background-git-snapshots.md). Новые slots/API нельзя
предполагать доступными на старой установке; фактическая публикация/проверки —
`.agent-work/tasks/worktree-loading/ITR-010-publish-and-installed-background.md`.

## Запуск приложений — обращения удалены

По прямому поручению пользователя10.12.2026 из host и application-launch удалён
весь workflow обращений запуска: ошибки, setup провайдера, AInbox publish/read/reply,
decision/recovery endpoints, формы ответов и polling. В настройках остаются прямые
чтение/выбор провайдера; в запуске — Start/Status/exact Stop, UUID, ошибки и журнал.
Прежние описания addressed recovery ниже — исторические срезы, не доступный API.
Сохранённый Unknown не превращается в stopped и не разрешает повтор; удаление
обращений не является автоматическим завершением старого учёта. Внешняя история
AInbox не удаляется. Текущая проверка/публикация: ITR-005 unified-service-management-launch.

Уточнение UI source application-launch1.3.2 / ITR-012/013: вкладка «Запуск»,
ссылка/journal dialog/кнопка «Журнал и инструменты» отсутствуют. Индикаторы в
repository.row-tags/worktree.toolbar открывают native popover; внутри — прежние
Start/exact Stop, объявленная операция build и read-only проверка Unknown.
Учёт/UUID/диагностика сохраняются под капотом. Переезд из row-actions и новый
общий manifest/status контракт опубликованы полным updater/restart;1.3.1 добавляет
только license metadata с неизменными JS/backend;1.3.2 —1px контур группы точек.
Project metadata-only1.0.7.1
использует прежний provider backend1.0.7. Нет нового API запуска/разрешений/native
fallback или сброса истории; Unknown не превращается в право повтора.

## Упорядоченные индикаторы запуска — ITR-012/013

Подготовка самостоятельного launch-пакета (ITR-015): provider может экспортировать
собственный engine или объявлять dependency на пакет с engine capability. Host
проверяет текущие manifest/ownership/disabled/effective availability, не конкретный
ID движка. Общий `ApplicationLaunch.Runtime` поставляется внутри пакета-владельца;
он не является вторым установленным плагином. Один engine export на установку
по-прежнему обязателен. Срез в source не означает публикацию нового host/SM или
удаление старого пакета: переключение требует отдельно проверенного retirement.
Runtime ограничивает validation/start одним активным запросом и32ожидающими на
экземпляр владельца, с отменой и освобождением слота через framework ConcurrencyLimiter.

Launch-провайдер может объявить **инертные данные** `launchPresentation` в своём
project-owned manifest. Это не новый export, callback, разрешение или реестр:

```json
"launchPresentation": [
  { "component": "Api" },
  { "component": "Web" },
  { "component": "Proxy", "infrastructure": true }
]
```

Порядок массива задаёт фиксированные позиции индикаторов, не порядок services
в ответе/порядок завершения запросов. До32 записей, уникальные без учёта регистра
ASCII имена длиной1–64 (`[A-Za-z][A-Za-z0-9_-]*`); только поля `component` и
необязательный boolean `infrastructure`. Декларация допустима только при export
`application-launch-provider`; неизвестные поля/типы/дубли отклоняются host до
исполнения DLL и при replacement. Installer проверяет ту же границу. Имена
конкретного проекта не зашиваются в host/общий UI.

Актуальные ownership/disabled/dependencies и действительный provider capability
по-прежнему проверяются через `IApplicationLaunchProviders`. Только enabled
провайдер передаёт detached presentation snapshot в worktree application GET.
Обновлённый manifest берётся из текущего isolated generation, не старой регистрации.
Данные не дают права Start/Stop/build и не подменяют profile/binding/UUID guards.

Generic UI без декларации использует известный состав без угадывания инфраструктуры.
Отсутствующий объявленный компонент — Unknown в прежней позиции, не остановка и не
сдвиг соседних точек. Дополнительные/инфраструктурные проблемы не скрываются: warning
рядом с группой и полный контроль в popover. Обновление не превращает старый UI/host
в поддерживающий этот контракт; нужен новый host, затем штатная публикация пакета.
Наличие/чтение manifest не разрешает installation/activation. Фактическая поставка
и проверки — unified-service-management-launch/ITR-012/013.

## Установка и управление

### Дата выпуска конкретной версии — `releasedAt`

Согласованный additive non-positional manifest metadata контракт:

```json
"version": "1.1.0",
"releasedAt": "2026-12-14T09:30:00Z"
```

Это авторская дата выпуска **этой версии**, не installedAt, mtime, время запуска,
создания сессии или последнего build. При подготовке новой версии к выпуску задайте
её один раз; повторная сборка той же версии сохраняет значение. Исходный draft
не становится опубликованным релизом от наличия поля. Не копируйте дату прошлой
версии в новую автоматически и не заполняйте старые версии сегодняшней датой.

Поле необязательное (`null`/отсутствие — дата неизвестна), exact lowercase casing.
ISO8601 UTC timestamp с секундами, необязательными1–7дробными цифрами и `Z` либо
`+00:00`; неверные типы/даты/offset/дубли отклоняются host до кода и установщиком.
Не меняет permissions/exports/lifecycle/ownership. Нужен поддерживающий этот
контракт host/installer; старый host нельзя объявлять совместимым по наличию поля.
Публичный текущий каталог и каталог проекта передают дату вместе с версией из
актуального manifest, включая replacement; UI показывает UTC-календарную дату,
а для неизвестной — «Дата выпуска не указана». Нового registry истории версий нет.

Мастерская получает это правило в pre-work `pluginAutonomy` и актуальных
`owner_rules`/SDK при обычной работе/продолжении/восстановлении. Старые pinned
intents не переписываются; новые permissions/автоустановка не выдаются. Дата каждой
показываемой версии относится к её manifest, не общая для pluginId.
Реализация/публикация/фактические проверки — task `plugin-release-date`.

Пакет — отдельная папка с `plugin.json`, backend DLL/deps и/или bundled UI.
AppHost читает `<каталог приложения>/plugins` при старте; `TODOGRAPH_PLUGINS`
может задать другой локальный каталог. Ядро и Angular UI при установке нового
пакета не пересобираются. Остановите приложение штатно, распакуйте проверенный
пакет в отдельную папку, запустите приложение и проверьте `/plugins`.
Нельзя вручную заменять DLL/manifest работающего пакета. Подготовленные
`isolated-v1` обновляются штатным scoped updater; UI-only пакеты сохраняют
явный restart-путь. Backend без explicit isolated-v1 отклоняется без исполнения DLL.
`publish:todo-graph` и `deploy:todo-graph-ui` теперь
публикуют **только host/API или host UI**, не собирают и не меняют файлы плагинов.
JS плагина — managed-файл его пакета: UI-only изменение также готовится как новая
версия пакета и публикуется по его lifecycle, не обходом через host static deploy.
Source cutover и проверка локальной публикации фиксируются в ITR-026/027;
В ITR-031 backend startup/root-DI loader и его старый verifier удалены из source;
проверки/локальная публикация фиксируются там, не предполагаются по этой записи.

Это **доверенный локальный код**, не sandbox. DLL и JS имеют права приложения
и его пользователя; у установленного с повышением TodoGraph они могут быть
повышенными. Нет marketplace, удалённой загрузки executable URL или обещаний sandbox.
Прежний/default `startup` остаётся значением parser только для UI-only пакетов;
backend с таким значением получает `PluginBackendLifecycleRequired`, не fallback.
Backend использует [isolated-v1 host lifecycle](isolated-plugin-runtime.md): отдельные
DI/routes/workers/ALC и проверяемая collection. Для явно установленных подготовленных
пакетов добавляется [локальный maintenance CLI](plugin-local-maintenance.md),
состояние проверки/публикации — ITR-012. Это не автоматическая миграция startup-пакетов.
Это не разрешает вручную заменять работающий пакет. Ошибочный код может сорвать запуск.

Кнопки включения/отключения в `/plugins` сохраняют маркер `disabled`. Изменение
применяется только после штатного перезапуска; до него загруженные API/UI остаются
активны. Пакет и данные не удаляются. Отключённый пакет можно включить тем же UI.
Перед перезапуском завершите активные процессы. Отсутствующие/циклические зависимости,
неверный ABI и недоступные файлы показываются как ошибки, а не активные возможности.

### Включение для отдельного проекта

**Настройки проекта → Плагины проекта** управляют доступностью уже загруженных
пакетов только для выбранного проекта и всех его worktree. Новые и существующие
проекты по умолчанию сохраняют прежнее поведение: загруженные пакеты включены.
Настройка хранится в основной БД (`project_plugin_settings`), не в Git и не в браузере.
Она применяется к новым проектным API-вызовам и UI сразу, без перезапуска; другие
проекты и сохранённые данные/замечания не меняются. Открытые вкладки того же браузера
обновляют состояние через BroadcastChannel; при навигации состояние перечитывается.
Ошибка чтения/неподтверждённое сохранение блокирует зависимые элементы до повторного
чтения, не считается успешным переключением. Выключенный viewer не подменяется
старым viewer. Данные владельца не удаляются, но отключение Diff запрещает чтение
его истории: независимые «Замечания» показывают недоступность источника, не legacy fallback.

В настройках проекта список имеет локальный поиск по названию/ID/версии и фильтры
«Все / Включённые / Неактивные». Счётчики отражают подтверждённое эффективное состояние
полного списка, не только текущий поисковый результат; до первого ответа нули не
показываются. «Неактивные» включает выключенные настройки, незагруженные пакеты и
недоступные зависимости. Switch сохраняет смысл собственной настройки; метка/полная
причина рядом показывают фактическую доступность. Поиск и фильтр не отправляют API
записи и сохраняются при исправимой ошибке; «Сбросить поиск и фильтр» возвращает весь
список. Это представление host-owned управления, не изменение API/прав плагинов.

Глобальное отключение/ошибка загрузки имеют приоритет: проект не может загрузить
отключённую DLL. Выключенная обязательная зависимость также делает зависимый пакет
недоступным, сохраняя его собственное желаемое состояние. Повторное включение
зависимости восстанавливает его. Проектные настройки не выгружают код DLL, не
останавливают начатые запросы/фоновые работы и не являются границей безопасности.
Фоновые обработчики перед началом новой проектной работы обязаны проверять
`IPluginProjectSettings.DisabledAsync(projectId, token)` и не обходить выключение.
`gitlab-comments` проверяет настройку перед очередным обращением к GitLab;
при выключении сохраняет подключение, историю и локальные отметки без обновления.
Глобальные страницы `/extensions/<id>` без projectId остаются глобальными.

Контракт потребителя/автора:

- `GET /api/plugins/projects/<projectId>` → `{ projectId, plugins }`;
- элемент: `id`, `name`, `version`, `configuredEnabled` (собственная настройка),
  `available` (пакет загружен в текущем запуске), `enabled` (эффективное состояние
  с учётом зависимостей), `reason` (причина недоступности);
- `POST /api/plugins/projects/<projectId>/<pluginId>/enabled`, JSON `{ enabled }`,
  возвращает ту же полную проекцию после сохранения. Не применять оптимистическое
  переключение и не считать этот POST разрешением на действия Git;
- все проектные endpoints пакета регистрируются внутри полученного builder с
  **route-параметром `projectId:guid`**, например `/projects/{projectId:guid}/state`.
  Host автоматически проверяет настройку до вызова обработчика GET/POST и возвращает
  HTTP 403 `{ code: "PluginDisabledForProject", pluginId, projectId, error }`.
  Не передавать единственный projectId в body/query и не создавать обходной маршрут.
  Assets остаются общими; наличие загруженного JS не разрешает операции проекта;
- агенты, вызывающие этот API, при 403 сообщают о выключенном плагине и не обходят
  настройку через legacy endpoint, прямую БД или самостоятельные Git-команды.

Эта возможность не даёт агентам коммита/обработки замечаний управления настройками:
они получают работу только через явный host-сценарий. SDK дополнен отдельным `IPluginProjectSettings`, прежние
`ITodoGraphPlugin`/`IPluginProjectContext` не изменены.

Проверка: `tests/ProjectPluginsSmoke/README.md` — реальные DLL/HTTP/SQLite и два
изолированных проекта, restart/re-enable, зависимости и видимый Chrome.

Для исходных пакетов сборка выполняется под общей блокировкой:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<уникальный-id>' -Command 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/publish-plugins.ps1 -Output artifacts/plugins-development -Configuration Debug'
```

Предпочтительная сборка одного bundled ID без host/других пакетов:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'npm.cmd run prepare:todo-graph-plugin -- -PluginId git-commit -Output artifacts/prepared-my-git-commit -Configuration Release'
```

Выберите новый собственный output: `<output>/<id>` должен отсутствовать, установленный
каталог запрещён. Сборка не устанавливает/не включает пакет; новый source ID не
получает разрешение на исполнение. Сохраните полный чистый output как original для
следующего обновления. Полное обновление существующего host сохраняет plugins;
первая установка нового plugin ID требует отдельного явного package действия.

Полное обновление приложения: `npm.cmd run update:todo-graph -- -SessionId <id>`.
Не оборачивать эту команду во внешнюю блокировку.

Подготовка полного host update не отключает приложение: UI/API сначала собираются
в новый `artifacts/todograph-host-prepared/<UUID>`. Только после успешной подготовки
штатный updater останавливает host, переносит готовые файлы и запускает его с проверкой
API/UI readiness. Ошибка сборки не запускает stop и не меняет установленную версию.
`publish:todo-graph` теперь только готовит такой отдельный output (опционально
`-- -Output <новый-каталог>`), требует verify lock и не устанавливает сборку.
Каталог `plugins` в host output запрещён; существующие пакеты не перезаписываются.
Ожидание очереди и подготовка адресного plugin update сохраняют доступность старой
версии; drain/stop/publication относятся только к выбранному плагину, не всему host.
Зависимые от него действия могут быть временно недоступны; независимые — продолжают
работать. Изменение общего контракта/явный offline repair остаются отдельными
согласуемыми операциями с restart host, не автоматическим fallback scoped updater.

## Минимальный контракт автора

### Иконка плагина

Необязательное верхнеуровневое `"icon": "view_kanban"` в `plugin.json` задаёт
иконку из локального Material Symbols для меню страницы и каталога плагинов.
Допустимо имя `^[a-z][a-z0-9_]{0,63}$` до64символов, не URL/SVG/HTML; неверное
поле отклоняется host до исполнения кода. Старые manifests без icon сохраняют
прежнюю иконку. Технический ID/ownership/permissions/slots от icon не меняются.
Это общая декларативная возможность, без веток по ID плагина. Presentation metadata
не меняет техническую UI contribution identity; scoped update сохраняет все прежние
contract/lifecycle guards. Нужен host с поддержкой icon, старый strict parser не
обязан принимать новое поле. ITR-031/tasks-plugin содержит проверки/публикацию.

### Общая библиотека UI-компонентов

Плагины используют компоненты `src/Plugins/UI` через `todograph:ui/sdk.mjs`, не
копируют общую вёрстку. Канонический каталог — [эталоны UI](ui-patterns.md).
Любое отклонение предварительно обсуждается с пользователем и фиксируется в
исключениях эталона. Эталон UI-001 v1: импорт SDK регистрирует `tg-alert`;
heading/message — строки, tone=info|success|warning|error, action-label — подпись
одной кнопки, busy-label — текст выполняемой команды, Boolean busy/disabled.
`alertaction` bubbles/composed сообщает намерение; сетевой вызов/дедупликация/
permissions/снятие ошибки принадлежат плагину. Warning/info/success — role=status,
error — role=alert. Нет таймера закрытия или оптимистического успешного исхода.
Неизменная ошибка при polling не должна повторно монтировать компонент; не
подменять им многовариантный адресный запрос AInbox. Точный пример/контракт также
в `sdk.mjs`, который передаётся авторам через owner_rules до правок и при recovery.
Это обычный build-time UI SDK, не новый plugin ID/manifest dependency/право установки;
новый компонент доступен пакетам после сборки и штатного обновления потребителя.

UI-002 v1: чёрный текстовый tooltip в стиле Material, не Angular-компонент.
`import {registerTooltip} from 'todograph:ui/sdk.mjs'; registerTooltip();`, затем
`<tg-tooltip .message=${plainText}>видимая метка</tg-tooltip>`. Только plain text,
без interactive controls/native title внутри. Hover/focus и Escape, корректный
aria-describedby, native top layer и Floating UI1.8.0 (MIT); открытые observers
освобождаются при close/unmount. Вызывающий не обращается к DOM host для portal,
не меняет permissions/БД и не дублирует реализацию. Полный эталон/пример — UI-002
в docs/ui-patterns.md; фактическое использование — ITR-004 archive lifecycle.

Проекция worktree владельца `git-worktrees` может дополнительно содержать
`missingConfirmed` (Boolean, optional): только подтверждённое отсутствие папки
по последней проверке, не вывод из `exists=false` и не право мутации. Старое/неполное
поле трактуется как непроверенная недоступность. Очистка регистрации — отдельный
сценарий владельца с повторными проверками, не удаление файлов/ветки и не автоматический
prune. Не заменяйте отсутствующие права/контракт shell-командой. Row contributions
могут получить это read-only свидетельство в context.tree; источник и authority
остаются у владельца. Состояние/проверки текущей доработки — ITR-018 worktree-catalog-compact.

### Остальные контракты

Публичная интеграция общей формы создания worktree описана в
[worktree-create-ui-v1](plugin-discovery.md#адресный-выбор-объявленного-действия-worktree-create-ui-v1).
Владелец объявляет `creation.ui`/`creation.result`; consumer выбирает адресный
contribution существующего `repository.toolbar` через SDK selection. Не копируйте
форму и не вызывайте чужие private endpoints. Tracking original native RequestId
до side effects — caller-bound `worktree-creation.track`; UI event только просит
перечитать подтверждённый результат. Открытие формы не запускает ИИ/Git/research.
Состояние проверки/установки — tasks-plugin ITR-026, не выводится из наличия source.

Общий пакет `boy-scout`1.0.0 переносит прежние наблюдения и фоновую read-only
проверку в isolated-v1: собственные UI/API/snapshots/worker, сессии через
SessionManagement, обращения через AInbox. MCP — внешний HTTP-клиент владельца,
не прямой SQLite consumer и не caller-bound межплагинная команда. Состав API,
границы и legacy export/import — [README пакета](../src/Plugins/BoyScout/README.md).
Caller-bound bridge существующего IPluginAiProfiles не разрешает читать/писать
профиль другого плагина. Локальная установка и519/27data cutover подтверждаются
отдельно в `.agent-work/tasks/boy-scout-plugin/`; UI отмечен непроверенным из-за
Chrome/CDP блокера по явному решению пользователя. Не выводить UI PASS из HTTP.

Адресное подключение существующей пользовательской сессии поддерживает additive
`ModuleContracts.Sessions.IExternalChatSessions`: preview → явное attach → native
history/prompt через SessionManagement, не provider API/БД и не managed workflow чат.
Host bridge закрепляет actual plugin consumer; каждый вызов проверяет проект/worktree
и доступность, prompt дополнительно проверяет idle. Не менять metadata/provenance,
permissions/model внешнего чата, не копировать native историю в supplements. Сохранять
RequestId/текст/ссылку, сверять прежний исход, при ошибке использовать адресное AInbox
решение; согласие не расширяет права. Без совместимого host нет native fallback.
Точные операции, UI-сценарий и ограничения — [контракт чата](development-dialog.md).
В source1.3.1 разрешены разные доступные worktree одного проекта: Directory у
ExternalChatPreview остаётся UI-worktree, NativeDirectory — location.directory
OpenCode, не cwd всех tools. Обе копии проходят host scope/idle перед новым native
действием; UI показывает разницу и не обещает переноса. Это не cross-project доступ
и не изменение ограничений старого JSON-координатора. Текущий статус — ITR-012
attach-existing-opencode-chat. Реализация проверки принадлежит SessionManagement,
плагин не воспроизводит её добровольно и не обращается к provider в обход host.
Мастерская получает фактический read-only интерфейс в `owner_rules` до правок;
runtime fixtures с этой capability не подразумеваются по факту компиляции SDK.

Уточнение11.12.2026: source development-chat1.3.0 использует IExternalChatSessions как
основной интерфейс существующей пользовательской OpenCode-сессии, без преобразования
роли/политики. Плагин владеет только durable-настройкой выбранного LinkId по worktree;
native lifecycle/history/send остаются в SessionManagement. Это UI-сценарий, не новый
инструмент агента или разрешение обходить проверки. Статус проверки/публикации — ITR-009
attach-existing-opencode-chat; source не означает установленной версии.

Для прежнего пользовательского сценария1.2.0 «этот чат становится чатом координатора» используется
`IDevelopmentDialog.ConnectCoordinatorAsync/CheckCoordinatorAsync/CoordinatorHistoryAsync`,
не отдельный raw prompt через `IExternalChatSessions.SendAsync`. Требуется явное
человеческое согласие на переход роли: выбранная сессия ограничивается до deny-all,
история остаётся контекстом, выполнение идёт отдельными штатными исполнителями.
Агент не подключает чаты сам и не выводит approval из старых реплик. Host-only
`ICoordinatorChatSessions` принадлежит SessionManagement и не импортируется плагинам.
Плагин получает actual interface/ограничения до работы через `owner_rules`.
Границы/статус source и публикации — [контракт чата](development-dialog.md).

Плагинный экран проекта имеет отдельную точку `project.content` на адресе
`/projects/<projectId>/content` с контекстом `projectId/epoch/active` без обязательной
directory. Владелец рисует сам экран, не оборачивает старые host-формы. Основной
адрес проекта пока не переключён; разработка/проверка пакета не устанавливает его.
Контракт и ограничения — [UI discovery](plugin-discovery.md#экран-проекта--projectcontent-itr-097),
статус проверки/публикации — ITR-097 задачи service-management-launch-plugin.

Для этой точки подготовлен самостоятельный UI-only пакет
[`project-screen` («Проект»)](../src/Plugins/ProjectScreen/README.md): заголовок,
видимые Worktree/Плагины, optional repository.content через публичный SDK,
проектное включение через прежний host API. Дополнительные вкладки обнаруживаются
по декларациям, настройки/правила пока открываются по действующим адресам.
Private actual-host/Chrome proof — ITR-098 и `tests/ProjectScreenSmoke/README.md`.
Подготовка/проверка не устанавливает новый ID и не переключает основной экран;
реальная установка и installed проверка требуют отдельного явного действия.

### Источники общей вкладки «Замечания» (frontend)

На host с этим UI-контрактом contribution `worktree.remarks` встраивает источник в
единую вкладку, а не создаёт ещё один `worktree.tab`. Entry/element/order — прежние
поля ABI v1; необязательный `title` служит короткой подписью источника. Подключение
проходит штатные ownership/project-enabled/same-origin проверки loader. Выключенный
источник не импортируется и не подменяется legacy viewer; данные локальных комментариев
принадлежат Diff, независимый consumer не хранит их вторую активную копию. Наличие этого раздела в исходниках не означает, что старый
установленный host уже поддерживает slot: нужна проверенная совместимая версия.

Custom element получает прежний `context.projectId/directory/epoch/active` и реализует:

- `readRemarks()` — синхронную read-проекцию текущего состояния;
- `refreshRemarks()` — адресное чтение без повторной отправки write-команд;
- необязательный `loadMoreRemarks()` при `hasMore=true`;
- `createRemarkPanel(key, kind)` — новый detached `HTMLElement` принадлежащей источнику
  панели `discussion` либо сохранённого `context`, только для существующего ключа.
- optional `createRemarkCardPanel(key, 'answer' | 'actions')` — два самостоятельных
  detached элемента для двухколоночной открытой карточки. `answer` содержит последний
  сохранённый ответ/статус и ограничения, `actions` — прежние формы, историю,
  квитанции и source-owned действия. Наличие метода — capability UI-компоновки,
  не разрешение на действие. Host проверяет тот же scope/key/lifetime и не позволяет
  переиспользовать уже управляемую панель либо смешивать вложенные панели.

При отсутствии optional factory потребитель использует прежнюю цельную `discussion` panel;
это совместимый путь, не скрытый вызов неподдержанного метода или обход disabled.
GitLab source поддерживает split-представление: код→комментарий слева, ответ справа,
действия отдельной нижней строкой. На узком экране области складываются вертикально.
Все карточки остаются открытыми. Factory не должна запускать анализ/запись при mount;
панели разделяют прежний controller и адресные durable intents/drafts, не копируют
workflow и не получают JSON-команд для host execution. Контракт frontend-only,
не меняет backend ABI/manifest/runtimeMode/permissions.

После изменения проекции element отправляет на себе событие
`pluginremarkschange` (константа `remarkSourceChanged` из публичного UI SDK).
Source ID назначает host по реальной contribution, не по полю события. Проекция
адресуется точными `scope: { projectId, directory, epoch }`; запоздалый scope
игнорируется. Активность не даёт разрешений на действия.

Shape: `{ scope, loaded, loading, error, updatedAt, items, hasMore }`.
`updatedAt` — время последнего **успешного чтения** этого источника, не render/таймер
и не старт запроса. При ошибке сохраняйте прежние items/time с явным error; при
первой загрузке loaded=false, updatedAt=null, items=[] (это не подтверждённая пустота).
Готовый независимый источник не ждёт другого. Обновление показанных данных не
должно сбрасывать содержимое, ввод, прокрутку или мигать первичным loader.

Карточка содержит только необходимые представлению поля:

```typescript
{
  key, createdAt, text, format: 'plain' | 'markdown', author: string | null,
  path: string | null, lineLabel: string | null, closedLocally: boolean,
  status: { label, tone: 'neutral' | 'pending' | 'success' | 'error' },
  externalStatus: string | null, hasAnalysis: boolean,
  code: null
    | { state: 'ready', path, text, firstLine }
    | { state: 'loading' | 'unavailable', message }
}
```

Передавайте полный исходный текст/подтверждённый сохранённый диапазон, не summary и
не текущий рабочий файл вместо исходного. Текст/Markdown проходит штатный безопасный
renderer; raw HTML, секреты, host-owned identity и команды исполнения не являются
частью проекции. Host копирует только известные UI-поля и отклоняет malformed/oversized
обновление целиком, сохраняя последний подтверждённый результат; не усекайте текст
человека ради лимита. Точные TypeScript types/limits:
`src/TodoGraph.WebApp/src/app/shared/plugins/remarks/remark-source.interface.ts` и
`remark-source-projection.ts` (это контракт чтения, не импорт реализации workflow).

Потребитель сортирует по дате исходного комментария (новые выше, стабильный source/key
tie-break); polling/ответ не меняет эту дату. Общие фильтры «Открытые у нас / Закрытые
у нас / Все» используют только `closedLocally`; внешний GitLab resolved показывается
отдельно и не превращается в локальное закрытие. Переключатель «Показывать локальные»
не меняет записи и права. Source-owned действия/истории/RequestId/permissions сохраняются
в источнике: общий список не исполняет полученные JSON-команды и не даёт отдельного
универсального approve/resolve. Прежние MR и редакции доступны отдельно от текущей
worktree-проекции.

Большой источник может возвращать окно items с `hasMore=true` и реализовать
`loadMoreRemarks` для следующей порции. Полный текст показанной карточки не усекается;
UI явно показывает неполноту и действие загрузки. Пока источник неполон, общий total
не объявляется подтверждённым. GitLab source использует порции по50 карточек, а не
одновременный render всего MR. Это presentation paging поверх прежнего snapshot API,
не новый paged backend API или обещание измеренной задержки максимального payload.
Обычный `plugintabstatus` сохраняет busy/attention индикаторы общей вкладки с host-stamped
идентификатором конкретного источника; его event не даёт никаких разрешений.

Host владеет attach/detach панелей и connection lifetime. Источник не держит глобальный
реестр контроллеров или ссылки на закрытые панели. Текущий общий экран сразу монтирует
answer/actions panels (либо legacy `discussion`) каждой показанной карточки, без раскрытия: выводите последний
сохранённый ответ/статус и применимые действия, не запускайте ИИ/запись при mount.
Учитывайте bounded presentation window и сохраняйте адресный draft при polling,
перестановке и фильтрах. Место/источник в шапке; сохранённый код→комментарий слева,
ответ ИИ справа и действия снизу — текущая широкая компоновка. Узкий экран сохраняет
порядок код→комментарий→ответ→действия. Кнопка «Контекст» из code toolbar удалена по решению
пользователя; это не удаление сохранённых данных или reviewer code-context guards.
Удаляйте listeners/references при окончательном unmount и сохраняйте контекст/draft
при стабильном DOM reorder. Проверяйте
scope/актуальность и прежние права перед действием. Отсутствующая возможность требует
понятной причины и применимого пути решения, не прямого provider/БД fallback.
Этот frontend-протокол не расширяет backend lifecycle, `SessionManagement`, разрешения
или `isolated-v1`; перенос manifest из отдельного tab требует full update, не UI-only
выкладки с изменённым manifest.

Проверки: `tests/CommentReviewWorkflowSmoke/source-contract-test.mjs` (DOM-double,
не браузер) и `unified-browser.mjs` через `--browser --unified` (настоящие host/оба
plugin API с изолированным GitLab GET fixture). PASS и installed-сценарий фиксируются
отдельно; наличие protocol/test source не означает готовность rollout.

Необязательная непозиционная property ABI v1 `runtimeMode`: `startup` (default)
либо `isolated-v1` с backend DLL. Unknown/null отклоняется. Parser/constructor/Deconstruct
сохраняются, но старый backend manifest больше не исполняется: требуется подготовка
private lifecycle и явная установка, не автоматическое добавление маркера. Plugin instances в root DI запрещены,
доступны только явно поддержанные host bridges; общий доступ к реализации host или
native session provider не появляется. Точные imports, HTTP/JSON memory safety,
границы maintenance и ограничения bounded verifier — [isolated lifecycle](isolated-plugin-runtime.md).
GET `/api/plugins` дополнительно возвращает `runtimeMode` для активного пакета.

### Read-only восстановление потерянного запуска

Optional component actions (`ComponentActions`/`StartActionAsync`) добавляются отдельным
source-срезом: [контракт и текущие ограничения](application-component-actions.md).
Это declared finite action, не component Start, не permission или durable admission.
Первый SDK/proxy proof не добавляет готовый HTTP/UI rebuild; статус — ITR-055.

Согласованное additive SDK расширение: `IApplicationLaunchProvider.CheckRecoveryAsync`
и guarded `IApplicationLaunchProviders.CheckRecoveryAsync` возвращают только bounded
`ApplicationLaunchRecoveryCheck(CanClose, Fingerprint, Summary)`. Default — явный
unsupported. Это evidence, не permission, не process registry и не Start/Stop.
Typed isolated proxy держит private-generation lease и отделяет SDK значения/ошибки
до освобождения поколения. Ownership/disabled/dependencies проверяет host.

Проектный provider проверяет только принадлежащие ему внешние эффекты. Нельзя обещать
отсутствие произвольных эффектов callback по одному отсутствию PID. Сценарий host:
потерянная попытка **прежнего** runtime → проверка scope/binding/profile/no handles →
project evidence → immutable адресный AInbox запрос → явное решение человека →
повторная проверка evidence/authority → CAS завершение только исходного intent.
Ни неизвестный callback, ни Start/Stop, ни profile update не вызываются этим путём.
Исходные intent/received handles/ошибка сохраняются; audit содержит request ID и digest.
Отказ, отсрочка, отмена вопроса, старое или произвольное согласие не снимают admission.

UI общего `application-launch` показывает «Проверить восстановление» рядом с result
decision; содержание recovery запроса видно до публикации, ответы здесь идут через
тот же AInbox. Потерянный ответ читается по исходным IDs. Возможность требует
совместимого host/engine/provider; состояние actual проверки и установки —
`.agent-work/tasks/service-management-launch-plugin/ITR-044-addressed-launch-reconciliation.md`.
Наличие этого контракта не подтверждает опубликованную версию или закрытие real unknown.

Непозиционное optional поле `exports` (default `[]`) поддерживает
`assignment-guard`, `application-launch-engine`, `application-launch-provider` и
`development-chat-feature` у `isolated-v1`. Unknown/null/повторы и непустые exports
у `startup` отклоняются до исполнения DLL. Объявление не даёт прав и не устанавливает
пакет. В private DI зарегистрируйте ровно один обычный scoped `IPluginAssignmentGuard`:
`PluginId` совпадает с manifest ID, `Contract` непустой, стабильный, до64КиБ UTF-8.
Host проверяет регистрацию/metadata до запуска workers и выставляет только свой
typed proxy. Каждый вызов повторно проверяет project ownership/effective enablement,
удерживает generation до завершения guard и disposal private scope. Во время drain
новые вызовы отклоняются; готовые задачи/исключения не должны удерживать private ALC.
Guard получает отдельную копию JSON context; исходные plugin exceptions не уходят
потребителю. Scoped proxy закрепляет только строку Contract: после её смены нужно
актуальное предложение/согласование, не автоматический повтор старой работы.
Изменение exports требует полной выкладки host; scoped updater не меняет root
регистрации. `application-launch-engine` требует единственной non-keyed singleton
регистрации IApplicationLaunchEngine в private DI и единственного engine в root.
Root получает host proxy; bool capabilities копируются из поколения. Возвращённый
handle держит generation lease до disposal, включая выполняющийся probe. Живой
процесс не останавливается ради reload: обслуживание ждёт/возвращает deadline,
пользователь явно освобождает handle. Disposed wrappers/tasks/errors не должны
удерживать ALC; input ports/environment копируются в shared-owned data.
`development-chat-feature` требует одной singleton private marker регистрации:
root держит только host-owned marker, потребитель проверяет project/runtime availability.
`application-launch-provider` требует одной ordinary private регистрации
IApplicationLaunchProvider и зависимости application-launch. Host проверяет PluginId
до workers и при вызове, root registry получает typed host proxy. Process handle
удерживает provider и engine generations до disposal; reload не убивает процесс.
Input collections копируются, private exceptions не переходят наружу.
Source-поддержка provider фиксируется в ITR-022; её production-публикация и миграция
каждого установленного пакета проверяются отдельно. Backend startup dependants
больше не загружаются; isolated dependants используют только host proxies/managed leases.
Срез ITR-029/030 добавляет bounded `plugin_verify` для простого isolated-v1 без
dependencies/exports: actual private PluginCatalog/HTTP/workers/drain и6collections
в прежнем offline Docker. Разрешён только fixed framework System.Text.Json generator
из установленного .NET10 reference pack, не source-provided analyzers/MSBuild hooks.
Пакеты с dependencies/exports (включая guard) пока получают только compile-only
Partial→Blocked без отдельной capability-fixture. Generic Linux smoke не доказывает
Windows process/handle leases и полный прикладной сценарий. Статус regression и
production-публикации — ITR-030, не наличие этого текста.
Нельзя снимать runtimeMode ради PASS или устанавливать пакет без явного поручения.

ITR-043 добавляет отдельный декларативный `assignment-guard-v1` профиль мастерской
для единственного `assignment-guard` без dependencies: настоящий host proxy, обе
фазы Allowed/Rejected и6collections в offline Docker. Это исключение из compile-only
границы только при полном покрытии данным профилем, не поддержка всех exports или
реального rebase/сессий. Формат/лимиты — [контракт мастерской](plugin-workshop.md#проверка-assignment-guard-itr-043);
статус operational-проверок/публикации — ITR-043, старые receipts не переписываются.

Bounded compiler (ITR-039; статус проверки — в записи итерации) распознаёт только
фиксированную SDK-декларацию `Reference Include="ModuleContracts"` или `PluginSupport`
с `HintPath` равным `$(TodoGraphSdkDirectory)/<Include>.dll` и `Private=false`.
HintPath не вычисляется: compiler использует только уже предоставленные host DLL.
Другие assemblies/пути/conditions/analyzers/restore этим не разрешены. `None Update`
может содержать только literal package-relative пути/глобы с
`CopyToPublishDirectory="PreserveNewest"` либо `Never`, без дочерней metadata.
Эта декларация инертна и не управляет копированием/исполнением файлов verifier.
`IsPackable` — только literal true/false, не разрешение packaging/MSBuild.
Используйте обычный `plugin_verify` с новым UUID для нового снимка; старый receipt
не является новой проверкой. После compile-only Partial зависимый runtime остаётся
непроверенным: не удаляйте зависимости/SDK declarations ради формального PASS и
не создавайте повторный запрос согласия на отсутствующую capability.

Проектируйте пакет по [правилу автономности](plugin-development-and-self-improvement.md#автономность-пакета):
собственные UI/API/сервисы/валидация/настройки/данные/workers — в плагине,
интеграции — через публичные capabilities и существующие slots, без host-specific
ветвей или ссылок на реализации других пакетов. Контролируйте завершение workers,
освобождение ресурсов и сохранность данных отдельно от кода. Это не добавляет hot
reload и не разрешает заменять работающие DLL; ограничения lifecycle выше остаются
в силе. Общие SessionManagement/AInbox/permissions/ownership не дублируются ради
автономности; отсутствующий SDK согласуется отдельно.

Мастерская разработки расширений становится штатной возможностью TodoGraph
со списком чатов; переход сохраняет историю прежнего optional-пакета:
[сценарий, инструкции автора и ограничения](plugin-workshop.md).
Имя плагина должно понятно и точно отражать назначение; описание — фактические
возможности, область действия и ограничения, без заглушек и обещаний будущего.
В ABI v1 нет поля `description`: описание сохраняется в README и поддерживаемом UI,
не добавляйте неизвестное поле manifest. Проверяйте тексты вместе с поведением.

### Управляемый скрипт установленного пакета (package-script-sdk)

Для проверки/другой операции пакета вне application-launch workflow используйте
`ModuleContracts.Applications.IApplicationLaunchEngine`. Сам Verify, этапы, прогресс,
прикладные API/UI/настройки остаются в пакете-владельце. Объявите `application-launch`
в manifest dependencies; не копируйте engine/process registry и не ссылайтесь на его реализацию.

```csharp
if (!engine.SupportsPackageScripts)
    throw new NotSupportedException("Требуется отдельное обновление движка application-launch.");
using var process = await engine.StartPackageScriptAsync(pluginId,
    new ApplicationProcessRequest(projectId, operationId, exactWorktree, ".",
        "scripts/verify.ps1", [], environment), token);
// process.Read(): bounded output, exit code, exact owned PIDs.
// Explicit cancellation -> process.Stop(); all exits -> Dispose().
```

`ScriptPath` в этом методе относителен **явно установленному и загруженному** пакету,
не repo/worktree и не source-каталогу мастерской. Authoritative каталог и effective
scope/enablement пакета/зависимостей проверяет host `IPluginPackageScripts`; путь из
request не может выбрать другой каталог. Engine повторно проверяет свою доступность,
проект, принадлежность worktree и рабочую папку. Только существующий plain `.ps1`,
без absolute/traversal/ADS/reparse путей. `TODOGRAPH_PROJECT_ID`, `TODOGRAPH_TASK_ID`,
`TODOGRAPH_TASK_WORKTREE` и для package-route `TODOGRAPH_PLUGIN_ID` задаёт engine;
environment вызывающего их не подменяет. Это trusted in-process SDK, не sandbox;
pluginId/operationId не являются аутентификацией или разрешением запуска.

Нужно **отдельное явное действие пользователя** на операцию. Ни создание/проверка
source-плагина, ни разрешение чтения, ни `ResolveAsync` не разрешают исполнять его.
`SupportsPackageScripts` сообщает поддержку реализации, не разрешение проекта.
Старый движок возвращает false/NotSupported без вызова legacy `StartAsync`;
новый SDK в host не означает обновления уже установленного optional engine.
Отсутствие host resolver/пакета, выключение/чужой проект/изменённый worktree — отказ
до старта, **source/shell fallback запрещён**. Покажите в UI причину и конкретное
необходимое подключение/обновление, адресный AInbox запрос и ответ на месте по
правилам host; не изображайте согласие установкой или наличием отсутствующей возможности.
Не устанавливайте/обновляйте пакет без отдельного согласования lifecycle-действия.

Каждый успешный старт — отдельный прежний Win32 Job, а не durable идемпотентный запуск.
Token контролирует admission; после получения handle отмена workflow должна вызвать
Stop/Dispose. Отключение запрещает новые старты, но не cleanup своего уже выданного
handle. При потере подтверждения запуска не повторять его автоматически; runtime
пакета владеет своим учётом и освобождает handle при завершении/ошибке/выключении.
Пакет `application-launch`1.1.0 реализует метод; прежний project-script route
`.todograph/launch` не меняется. Сценарий проверяется отдельной native fixture,
не browser/E2E реального Verify.

Этот API не добавляет shell/run-инструмент мастерской и не расширяет `plugin_verify`:
source snapshot не исполняется на host. Зависимые пакеты пока требуют отдельной
isolated fixture, обычный snapshot checker не объявляет их полноценный PASS.

### Host-owned содержимое UI

Angular `app-plugin-slot` может проецировать статические корневые узлы `[plugin-content]` в первый активный contribution. Их атрибут `slot` сопоставляется с обычным `<slot name="…">` в shadow DOM компонента. Angular сохраняет владение bindings, forms и ViewModel; узлы не клонируются и не создаются повторно при смене project availability. Перед удалением contribution host возвращает их в собственный контейнер; при отсутствии/ошибке загрузки plugin они остаются там. Внутренние Angular `@if` допустимы, динамическая замена самих корневых projected nodes этим срезом не поддерживается.

Для `development.dialog` в Worktree используются `toolbar` и `process`; `context.hostProcess=true` просит chat UI не дублировать штатный process status/question/error. Это presentation-контракт, не новый backend ABI, workflow-действие или обход выключения чата. Без host content и флага прежние потребители не меняются.

### Явная установка внешнего пакета и принадлежность проекту

Для **нового ID** подготовьте собранный локальный каталог пакета с `plugin.json`,
DLL/deps (если есть backend) и bundled UI. Открытие репозитория его не устанавливает.
Штатный updater принимает пакет отдельным явным параметром:

```powershell
# Общая возможность TodoGraph:
npm.cmd run update:todo-graph -- -SessionId '<id-сессии>' -PluginPackagePath 'D:\packages\my-plugin'

# Возможность только одного зарегистрированного проекта и всех его worktree:
npm.cmd run update:todo-graph -- -SessionId '<id-сессии>' -PluginPackagePath 'D:\project\artifacts\my-plugin' -PluginProjectId '<guid-проекта>'
```

Не оборачивайте эти команды во внешнюю блокировку. Параметр установки означает
явное подключение **доверенного исполняемого кода**, не просто просмотр или сборку.
Агенту поручение разработать/проверить пакет не разрешает самостоятельно передать
его на установку; назначение и установка требуют явного решения пользователя.

Updater под обычными блокировками проверяет зарегистрированный projectId, делает
неизменяемую по хешу копию пакета **до остановки приложения**, затем публикует новый
ID до старта. Код пакета при подготовке не исполняется. После HTTP-готовности
проверяется загрузка именно этого ID/версии/принадлежности; одна готовность ядра
не считается успешной установкой пакета. Это не заменяет проверку его сценария.
Изменившийся source/staged пакет, reparse points, более4096 filesystem entries,
объём более256МиБ, попытка передать служебную привязку/disabled marker и уже
существующий ID отклоняются обычной install-ветвью. Для того же **внешнего** ID
добавлена отдельная явная update-ветвь с original previous-package, expected version,
сохранением данных/ownership/disabled и journal recovery:
[контракт обновления пакета](plugin-package-updates.md). Удаление пакета и UI установки
этим не добавлены; не удаляйте старый пакет/данные ради обхода отказа. Обычный update
без этих параметров сохраняет существующие внешние пакеты.

Принадлежность записывается host в `.todograph-installation.json` рядом с
манифестом: `{ "projectId": "<guid>", "projectName": "<название>" }`; для общего
пакета оба значения null. Это не поле author manifest, не файл исходников проекта
и не редактируемая настройка включения. Пакеты, установленные до этого механизма,
без metadata сохраняют общую область. Присутствующая, но повреждённая metadata
блокирует загрузку с диагнозом, не делает пакет общим. Не удаляйте metadata ради
смены принадлежности. `projectName` — подпись, authoritative связь — `projectId`.
Проектная принадлежность требует host с этим механизмом: перенос такого каталога
в старую версию host, игнорирующую metadata, не поддерживается. Сохранение ABI v1
для DLL не является обещанием project-scope enforcement старым приложением.

`GET /api/plugins` дополнительно возвращает `ownerProjectId`/`ownerProjectName`.
Общий каталог позволяет увидеть установленный проектный пакет; это не разрешает
использовать его в другом проекте. Проектный каталог/настройки включают только
общие пакеты и пакеты своего проекта. В чужом или глобальном контексте UI host
не импортирует их contributions. `page` у проектного пакета не создаёт глобальную
страницу или пункт меню: для первого среза используйте существующие project/worktree
slots; отдельный project-page route пока не поддерживается.

Все функциональные endpoints проектного пакета **обязаны** иметь route-параметр
`projectId:guid`. Host отказывает до handler, если он отсутствует или принадлежит
другому проекту: HTTP403, `code=PluginNotAvailableForProject`. Передача owner ID в
body/query не разрешает unscoped endpoint. Свой проект дополнительно проходит обычную
проверку включения: HTTP403, `code=PluginDisabledForProject`. При любом таком отказе
агент сообщает причину и не обходит её legacy API, прямой БД или shell-действием.
Assets остаются общими; их доступность не является разрешением на операцию.

Проектный backend может зависеть от общего пакета или пакета того же владельца.
Общий пакет не может зависеть от проектного, а один проект — от пакета другого.
Несовместимая зависимость блокирует загрузку с диагнозом.

Фоновый обработчик проектного пакета **до новой работы** проверяет обе границы:
`IPluginProjectScope.Allows(pluginId, projectId)` (false для чужого/неизвестного ID)
и `IPluginProjectSettings.DisabledAsync(projectId, token)` для себя/обязательных
зависимостей. Отдельный `IPluginProjectScope` не меняет существующий `ITodoGraphPlugin`
или `PluginManifest` ABI v1. Ни этот контракт, ни route-filter не изолируют DLL:
это прежняя доверенная in-process модель. Чтение metadata и проверка scope при
восстановлении обязательны так же, как при первоначальном запуске фоновой работы.

Проверка установщика/реальных DLL/HTTP/restart/Chrome и границы непроверенного:
`tests/ProjectPluginsSmoke/README.md`.

```json
{
  "id": "example-notes",
  "name": "Заметки",
  "version": "1.0.0",
  "apiVersion": 1,
  "runtimeMode": "isolated-v1",
  "assembly": "Example.Plugin.dll",
  "dependencies": [],
  "contributions": [
    { "slot": "page", "entry": "ui/main.js", "element": "example-notes", "order": 10 }
  ]
}
```

`assembly` можно опустить для UI-only пакета. Backend экспортирует ровно один
публичный `ITodoGraphPlugin` с конструктором без параметров из
`src/Modules/Contracts/Plugins/ITodoGraphPlugin.cs`:
`ConfigureServices(IServiceCollection)` и `MapEndpoints(IEndpointRouteBuilder)`.
Endpoint builder уже ограничен `/api/plugins/<id>`; не копируйте этот префикс.
McMaster.NETCore.Plugins разделяет типы контрактов с host. Не ссылаться на
реализации TodoGraph/SessionManagement/GitWorkspaces и не менять host Program.cs.
`apiVersion=1` — совместимость ABI; `dependencies` — ID обязательных пакетов,
не менеджер скачивания и не диапазоны semver. Используются .NET 10 и ASP.NET Core
shared framework, потому что v1 публично предоставляет routing/DI.

UI entry — локальный ESM bundle, регистрирующий указанный custom element.
Штатный `scripts/build-plugin-ui.mjs` и ограниченный verifier мастерской поддерживают
read-only build aliases: `todograph:ui/sdk.mjs` (общий `PluginWidget`, `html`),
Sass `@use 'todograph:tokens' as *` и `@use 'todograph:typography' as *`.
Это доступ к фиксированному SDK при компиляции, не runtime import map и не право
записи в общие файлы. Итоговый entry остаётся самостоятельным ESM bundle.
Не полагаться на Angular DI или глобальный Lit host. Host присваивает свойство
`context` (не HTML-атрибут) и слушает `pluginchange` CustomEvent с `bubbles` и
`composed`. Контекст — данные, не авторизация на Git writes.

Для текущей активности UI host также принимает `pluginactivity` CustomEvent
(`bubbles: true`, `composed: true`, `detail: { action: string, busy: boolean }`).
`git-worktrees` передаёт `action: 'remove-worktree'` при изменении `busy`, включая
проверку исходного запроса. Каталог показывает прелоадер в строке даже при закрытом
меню и блокирует открытие удаляемой копии. `busy: false` означает окончание ожидания,
не успешное удаление: успех подтверждается прежней квитанцией и обновлением списка,
ошибка/неподтверждённый исход остаются в UI плагина. Событие не даёт новых разрешений.

Для серверной очереди тот же плагин передаёт `action: 'queue-worktree-removal'`,
`busy: true` только для Waiting. Каталог показывает отдельную метку «В очереди
удаления»; она не означает, что Git уже запущен. `remove-worktree` отражает
текущий Running/короткую отправку намерения. Наблюдение восстанавливается из API
после переходов; таймер браузера не владеет выполнением очереди.

Точки расширения:

| Slot | Контекст/назначение |
| --- | --- |
| `repository.toolbar` | `projectId`, `repositoryPath` — действия каталога |
| `repository.row-menu` | `projectId`, `tree={path,branch,head,main,available}` |
| `worktree.toolbar` | `projectId`, `directory`, `epoch` — общие действия открытого worktree, независимо от выбранного раздела |
| `worktree.tab` | `projectId`, `directory`, `epoch`, `active` — содержимое отдельной вкладки плагина; обязательно `title` |
| `worktree.changes` | `projectId`, `directory`, `epoch` — viewer; legacy fallback сохраняется |
| `worktree.commit` | тот же адрес worktree и epoch |
| `development.dialog` | `projectId`, `ownerId` задачи либо `directory` Worktree, `decisionAnchor` штатных действий; пользовательский чат, не native transcript |
| `page` | `application=true`; автоматически `/extensions/<id>` и навигация |
| `plugin.settings` | Встроенная форма в карточке выбранного загруженного **общего** пакета на `/plugins`; `application=true`, пустой `projectId` |

Toolbar contributions (`*.toolbar`) размещаются host горизонтально с переносом
на узком экране; host не выбирает прикладные действия по ID плагина. Плагин сам
задаёт primary/secondary и компактные индикаторы. `worktree.commit` сохраняет
семантику commit: не использовать его для общего действия MR или очереди.

### Встроенные настройки пакета

`plugin.settings` использует прежние `entry`, `element`, `order`; новых полей manifest,
schema-engine или backend ABI нет. Host размещает только форму выбранного загруженного
пакета и обеспечивает обычный same-origin import, retry и очистку при смене пакета.
Форма, API, валидация и хранение принадлежат пакету; host не знает его числовых полей.
Выбор карточки и чтение настроек не должны выполнять записи или доменные действия.
Форма показывает прелоадер, ошибку и повторное чтение; ввод не теряется при ошибке
сохранения. Переключатель «после перезапуска» относится к включению/отключению пакета,
а не обязательно к его собственным настройкам.

Первый срез — только общие пакеты. Проектные пакеты по-прежнему не импортируются
в глобальном контексте; их проектный экран настроек этим slot не добавляется.
Disabled/Failed пакет не получает форму. Сам slot не разрешает Git mutations,
не даёт projectId и не обходит проектные/global guards API. При отсутствии точки
встраивания на старом host автор сообщает ограничение, не делает скрытый legacy путь.
Мастерская получает этот контракт в `approvedContext.pluginUi` до начала работы;
при recovery повторяется сохранённый контекст, старые intents не переписываются.

В `git-worktrees`1.4.0 добавлена подготовительная настройка срока будущих архивов:
`GET /api/plugins/git-worktrees/settings` → `{archiveRetentionDays,revision}`,
default30 дней; `PUT` того же адреса с `{archiveRetentionDays,expectedRevision}`
возвращает подтверждённое значение. Только целые1..3650; stale revision →409.
Настройка общая для проектов пакета, применяется без restart и хранится в
`archive-settings.json` рядом с plugin-owned `queue.json`. Повреждение не заменяется
default и не перезаписывается. С1.7.0 прежний worker git-worktrees очищает просроченные
ZIP только завершённых/отменённых операций по закреплённой дате и отпечатку файла;
неизвестные/незавершённые операции, legacy metadata и orphan files защищены. Старый
ZIP без исходного отпечатка требует адресного AInbox согласия; ошибки/отсрочка/отмена
видны в очереди у архива, прав/ACL обходов нет. Новые архивы закрепляют срок
при создании, изменение настройки не даёт согласия задним числом сократить его.

Проверки встроенного settings-сценария и команды: `tests/WorktreeRemovalQueueSmoke/README.md`.

### Вкладки плагинов в worktree

Пакет сам объявляет вкладки, host добавляет их рядом с Чат/Изменения/Замечания:

```json
{ "slot": "worktree.tab", "entry": "ui/main.js", "element": "my-plugin-review", "order": 40, "title": "Ревью проекта" }
```

Можно объявить несколько вкладок одного пакета с разными `element`. Title —
понятное название до80символов, без управляющих символов/краевых пробелов;
повтор element в tab-contributions одного пакета отклоняется до загрузки кода.
Это необязательная init-property `PluginContribution.Title`, не изменение
позиционного конструктора/Deconstruct прежнего ABI. Для остальных slots title
не требуется. Старые manifest продолжают работать; новый slot/title требует
обновлённого host (старый host не обязан его понимать).

URL: `/projects/<id>/worktree?directory=...&tab=plugin:<pluginId>:<element>`.
Host выбирает только указанный contribution, а не все вкладки пакета сразу.
Содержимое создаётся при первом открытии; при обычном переключении компонент
остаётся смонтированным и скрывается, сохраняя несекретный черновик. Context.active
сообщает видимость: при false очистить секреты/редактор доступа; не считать
переключение разрешением отправить форму. При смене project/directory проверять
адрес поздних ответов и не переносить данные другой рабочей копии.

Чужие/выключенные пакеты не получают UI в этом проекте. При выключении уже
открытой вкладки host удаляет её component, показывает причину и ссылку настроек,
не подменяя её встроенным экраном. Ожидание availability/import — прелоадер;
ошибка загрузки имеет явный retry, без внешних executable URL и изменения прав.

Необязательный `plugintabstatus` CustomEvent (`bubbles:true, composed:true`):
`{busy:boolean, attention:boolean, count?:number}`. Host принимает только boolean
состояния и целый счётчик0..9999 и показывает компактные индикаторы на вкладке.
Это presentation, не workflow, permission или авторизация. Плагин отправляет
статус после изменения данных; скрытие вкладки не отменяет durable работу.

Автор мастерской получает актуальное руководство в `approvedContext.pluginUi`
до исполнения нового поручения; тот же сохранённый контекст идёт в recovery.
Старые intents и их канонический контракт не переписываются ради нового SDK.
Проверка фактического pre-work context — `tests/PluginWorkshopSmoke/Program.cs`.
Generic UI smoke: `dotnet run --project tests/PluginWorkflowSmoke -- --plugin-tabs-only`
через `scripts/invoke-verify.ps1`, сохранённый script
`tests/PluginWorkflowSmoke/plugin-tabs-browser.mjs` (видимый Chrome wide/narrow).

Не хранить контекст другой страницы в замыканиях позднего ответа. Проверять адрес,
request ID и content version до применения ответа, не перезаписывать черновик
человека. Все формы используют body typography; shared Sass берёт canonical rem
токены из `src/ui/_typography.scss`. Git text рендерить как текст, не unsafeHTML.
Доменные действия custom element не должны перекрывать стандартные DOM-методы
(например, `Element.remove()`): host использует их для очистки при навигации.
Удаление DOM-узла и lifecycle никогда не должны запускать Git-действия/подтверждения.

Общий AI-профиль проекта и plugin-owned переопределения кейсов используют постоянный
HTTP/SDK-контракт и общий picker: [project-ai-profiles.md](project-ai-profiles.md).
Старый browser helper применяется только для совместимости прежнего выбора, без
автоматической записи на сервер. Восстановление не запускает действие и не меняет pending request.

## Общий backend запуска (opt-in)

### Просмотр зарегистрированных сессий (opt-in)

`src/Plugins/Optional/SessionManager` — отдельный общий пакет `session-manager`
(«Сессии»), намеренно вне bundled publish. Версия0.1.0 read-only: каталог только
из реестра SessionManagement, native-состояние на момент чтения и transcript с
пагинацией. Native `user` — «Входное сообщение», не подтверждение авторства человека.
Пакет не создаёт/останавливает сессии и не отправляет prompt. Создание, управление
и Telegram остаются следующими отдельными итерациями.

Additive host capability `ModuleContracts.Sessions.IChatSessionCatalog.ListAsync`
не меняет прежний `IChatSessions`/backend ABI. Каталог не присваивает старые/ручные
native-чаты и не удаляет регистрации при404/недоступности. Плагин не читает БД,
не зависит от реализации SessionManagement и не перечисляет все native-сессии.
Требуется host с новой capability; на старом host прямой native/DB fallback запрещён.
Глобальная страница не является проектным ACL; проектные settings не скрывают строки
глобального реестра. Создание нового пакета не разрешает установку/активацию.

Точный read-only API, ограничения snapshot/offset pagination, сборка, лицензии и
границы установки: `src/Plugins/Optional/SessionManager/README.md`.
Изолированные DLL/HTTP/SQLite/restart/disable, native read и видимый Chrome:
`tests/SessionManagerSmoke/README.md`. Итог текущих проверок/публикации —
`.agent-work/tasks/session-manager-plugin/ITR-002-browse-registered-sessions.md`.

### Backend application-launch

Opt-in общий backend `application-launch` для будущего проектного запуска:
[контракт, границы миграции и проверки](application-launch-plugin.md). Его исходники
намеренно исключены из автоматического bundled publish; сборка не активирует пакет.

Host-consumer `IApplicationLaunchProviders` предоставляет каталог настоящих launch
registrations и guarded dispatch без ссылки TodoGraph на Plugins.Host. Host проверяет
registration provenance/PluginId/ownership и effective dependencies, не полагаясь только
на добровольный guard DLL. Это не launch admission, binding API, instance registry или
новый инструмент task-agent; точный контракт и ограничения — в разделе Host-consumer
boundary [application-launch-plugin.md](application-launch-plugin.md). Только обычная
unkeyed `IApplicationLaunchProvider` registration считается поддерживаемой capability.

## Входящие пакеты Git

### Совместная подготовка локальных групп для GET

`IPluginGitChangesReader.ReadAsync(projectId, directory, token)` — host-owned
read-only capability для GET viewer/commit. Возвращает прежние token/HEAD/branch
и полные Staged/Unstaged, сохраняя content versions и внешние HTTP-ответы.
Одновременные наблюдатели одного project/repository/directory могут разделять
подготовку только до окончания начального Observe. До первого чтения содержимого
join закрывается: более поздний refresh запускает новую подготовку. Завершённого
кеша и TTL нет. Проверки регистрации/common-directory, полноты, HEAD/index и
содержимого остаются прежними; project root проверяется до и после чтения.

Работа имеет собственный DI scope/deadline90с, cancellation одного HTTP observer
не отменяет другого. Ошибка/завершение старой работы не удаляют более новую.
Новый SDK требует host с этой capability. Плагинные project-availability filters
действуют перед каждым endpoint; получение снимка не расширяет права.

**Нельзя использовать эту capability для проверки перед записью Git.** Все
POST stage/unstage/commit, prepared-index, recovery и repeat checks используют
прежние отдельные свежие Observe/ReadChanges/Capture, без shared GET результата.
Parent/counts в этом срезе не объединяются. При недоступности сообщать ошибку,
не считать группы пустыми и не обходить API/выключение прямым Git или БД.

Проверка: `dotnet run --project tests/PluginWorkflowSmoke -- --shared-git-reads-only`
через `scripts/invoke-verify.ps1`; native isolated fixture проверяет sharing,
отмену/lifetime, late join, изоляцию адресов, ошибки/повторы и свежесть index/HEAD.

### Адресное наблюдение worktree

`IGitWorktreeSummaryReader.ReadWorktreeAsync(repositoryPath, directory, token)`
читает одну зарегистрированную рабочую копию: тот же `GitWorktreeListEntry` и
те же проверки корня/common-directory, статуса, HEAD/ветки и полноты чтения,
но без `status` соседних worktree. Штатный host не сохраняет результат в TTL-кеше.
Прежний `ReadAsync` остаётся полным каталогом. Новый default-метод SDK сохраняет
совместимость прежних реализаций через полный каталог; host переопределяет его
адресным чтением. `PluginGit.Observe` использует адресный метод; его проверки
HEAD/index, токены и повторные проверки перед записью не меняются. Внешние
HTTP-контракты и права агентов прежние. При недоступности не считать рабочую
копию чистой, не обходить проверку через shell или legacy API.
Пакеты, вызывающие новый SDK-метод, требуют host с этим методом; ABI v1 сам по
себе не обещает наличие новой capability в старой установке.

Регрессия: `tests/WorktreeCatalogSmoke/TargetedWorktreeChecks.cs` проверяет
реальный Git trace (один `status`, только выбранный worktree), совпадение с
полным каталогом, ошибочные адреса, cancellation и SDK-совместимость.

### Адресный снимок для сохранения замечания

`IGitReviewFileReader.ReadAsync(repositoryPath, directory, comparison, fileId,
expectedVersion, contextLines, token)` — отдельная host-owned capability свежего
серверного чтения одного файла Parent/Staged/Unstaged. Save прежнего review API
использует её вместо повторной генерации patches всей группы. Проверки регистрации
worktree/common-directory, базы/HEAD, raw inventory/rename, безопасных путей,
фактического содержимого и повторная проверка при раскрытии контекста сохраняются.
Кеша готовых снимков нет; присланные клиентом patch/цитата не используются.

Возвращаемый snapshot содержит ровно выбранный файл. Его `Version` имеет отдельный
домен `git-diff-selection-v1`, **не является версией всей группы**; `File.Version`
сохраняет canonical viewer v1. В новых замечаниях `target.snapshotVersion` — эта
selection-version, старые исторические записи не переписываются. Потребители
актуальности по-прежнему используют `fileVersion`; selection-version не доказывает
неизменность соседних файлов. При path-limited rename, не совпавшем с глобальным
raw inventory, capture отклоняется, а не подставляет другой файл.

Внешний HTTP payload и агентские права не расширяются: save остаётся человеческим
действием, не запускает ИИ и не пишет Git. Старые реализации `IGitWorktreeReader`,
`IGitFileContextReader` и `IGitParentDiffReader` не меняются; новая capability требует
обновлённого host. При её отсутствии нельзя делать прямой Git fallback в плагине.
Проверки и воспроизводимый замер: `tests/PluginWorkflowSmoke/README.md`.

Общий пакет `development-chat` (**Чат разработки**) подключает пользовательскую переписку с координатором, поручения и результаты исполнителей и системные события этапов. Сценарий, API и ограничения: [development-dialog.md](development-dialog.md). Проверка пакета не разрешает его автоматически подключить. Отключение не подменяется старым composer, сохраняет историю и не разрешает исполнение через legacy endpoint.

- `gitlab-connection` 1.0: подключение проекта, DPAPI, проверка версии и разрешённых ресурсов. Настройка из формы GitLab обращается к `/api/plugins/gitlab-connection/projects/{projectId}/connection` и `/connection/disconnect`. Существующие файлы `connections`, DPAPI purpose и `GitLabComments:*` сохранены. Потребитель не получает токен. Для установки пары новых ID нужно отдельное разрешение и host с поддержкой `PluginPublicReadContext` и `largeRead`.
- `gitlab-mr-search` 1.1: `find` для `directory`, точная ветка и проект remote. В `repository.row-tags` открытые MR приоритетны; при нескольких текущих каждый имеет свою ссылку. Draft — черновик, Code Review — opened с явным draft=false, Merged — merged. При отсутствии признака черновика — «Открыт». Общий снимок `tags` для всех строк проекта регистрируется при первом открытии. Фоновая очередь читает `git-worktrees/catalog.read`, сохраняет по одной ветке, повторяет обход через две минуты после завершения. Снимки не используются для привязок. Проверка: `node tests/GitLabCommentsPluginSmoke/mr-tags-installed.mjs` через `invoke-verify.ps1`.
  В 1.2.4 read-only `find` проверяет registry/common-dir/HEAD/exact branch/remotes без полного `git status`; прежний index-bound token сохранён для потребителей. Host/Shared `Observe` не изменён. Fixture `GitLabCommentsPluginSmoke --identity-search` и `--addressed-tags` прошли. Пакет установлен scoped-путём; после прежних таймаутов повторная operational проверка TRAVELLINE-35160 вернула HTTP200 за3.63s и точное совпадение Jira URL с GitLab MR!1023 (project385, merged) для source-ветки worktree. Причина прежних задержек не установлена, один PASS не гарантирует стабильность при любой нагрузке. Факты, ограничения и команда повтора — [пожелание №6](research/wish-000006-jira-mr-worktree.md).
  **Установленная1.3.0** добавляет project read-only `lookup(url)` для проверенного MR и fork source identity без Git/привязки; установленная connection1.0.1 узко расширяет caller-bound GET allowlist. Операция объявлена в public contract1.0; перед использованием Describe выбранного владельца, затем ReadAsync с `{url}` и project context. SourceStatus Unknown/Unavailable и upstream404 не означают отсутствие MR/доказанное удаление source; для worktree сравнивать source, не target. Четыре fixture-набора прошли; после нахождения exact original обе scoped установки Succeeded. Live TRAVELLINE-35160/MR!1023: lookup HTTP200 за1.17s и find HTTP200 за3.75s, повторы PASS. Fork доказан только fixture, Jira UI ещё не реализован. Перед использованием читать действующий каталог, discovery не отменяет ownership/disabled. Факты, прежний failed receipt и текущие OperationIds — тот же отчёт №6.
- `gitlab-comments`: источник «GitLab» в `worktree.remarks`, один собственный MR
  проверенной ветки worktree; без дублирующего toolbar/диалога, кнопки каталога и отдельного пункта
  главного меню; read-only
  опрос подключённых MR, неизменяемые редакции и локальные version-bound
  отметки. Не GitLab resolve и не автозапуск ИИ. Настройка доступа, API и проверки:
  [gitlab-comments-plugin.md](gitlab-comments-plugin.md).
  Подключение настраивается в том же диалоге отдельно для проекта и всех его
  worktree; токен не возвращается клиенту и защищён Data Protection/Windows DPAPI.
  Проверка аккаунта и сохранение настройки не запускают review. Ручная кнопка запускает
  отдельную review-сессию с закреплённым MR Diff и выбранной моделью. Начальные
  права — deny-all; новые GitLab jobs7 получают только session-bound read-only
  `repository` через `IReadOnlyChatRuns`, не native tools/shell. Contracts1–6
  сохраняют исходный deny-all при recovery. До вопроса человеку агент исследует
  доступные файлы, символы и Git; полный ответ показывается сразу.
  [Контракт исследования, границы и проверки](gitlab-review-research.md).
  Результат ИИ не меняет отметку человека; неизвестный исход проверяется только
  через исходный RequestId/ChatId, без повторного input.
  С1.9.0 при открытии вкладки без привязки MR ищется автоматически по точной
  source-ветке и source project ID репозитория remote; единственный открытый
  подключается локально, существующая привязка не заменяется. Несколько MR
  требуют выбора, ручной URL остаётся запасным путём. GitLab writes/ИИ не запускаются.

  Additive SDK-контракт `ReadOnlyChatRunRequest.Tools` принимает до8 доверенных
  `ReadOnlyChatTool` (name/description/inputSchema/read callback), пустой список
  сохраняет прежний deny-all. Consumer обязан ограничить проект/пути/ревизии,
  отклонить лишние аргументы и не выполнять mutations. SessionManagement независимо
  проверяет registered ChatId/directory, caller, точные permissions, canonical
  instructions/model и единственный input; владеет client-MCP и cleanup/recovery.
  Это trusted in-process callbacks, не sandbox и не произвольный tool grant.
  Другие reviewer-сценарии автоматически tools не получают; direct provider fallback запрещён.

- `git-worktrees`: создание новой **без tracking** или свободной существующей
  локальной ветки с сохранением tracking; обычное удаление только дополнительной чистой
  копии. Без `--force`, удаления веток/истории и fetch. Main, locked, prunable,
  активные процессы и обычные незакоммиченные изменения блокируют удаление.
  Ignored content блокирует по умолчанию; отдельный флажок и предупреждение
  разрешают удалить его без архива только для явно подтверждённого запроса
  (`includeIgnored=true`). Старые запросы/квитанции не получают этого согласия.
  В1.5.0 отдельный режим `archiveUnavailable:true` в очереди: недоступная существующая
  дополнительная копия архивируется перед удалением; неполный/отсутствующий ZIP требует
  адресного человеческого решения через прежний AInbox API. Не обходит main/ownership/
  lock/idle/incarnation guards; не рекурсивно удаляет неосмотренные данные и не следует
  целям ссылок. Это новый человеческий UI-сценарий, не право read-only агентов удалять
  worktree. Автоочистка по закреплённому сроку появилась отдельным срезом1.7.0;
  сохранённые сроки не сокращаются, Unknown/active архивы не удаляются.
  В1.6.0 source menu/очередь включают системную сверку Unknown и новое адресно
  подтверждённое связанное продолжение с архивом остатков. Прежняя квитанция не
  повторяется/не заменяется ручным acknowledge. Неполный ZIP по-прежнему требует
  отдельного решения AInbox. Контракт — `docs/worktree-removal-queue.md`.
  Очередь, отмена ожидающего удаления и восстановление описаны в
  [worktree-removal-queue.md](worktree-removal-queue.md).
  Основной сценарий **«Создать с ИИ»** подбирает базу/имена по описанию, локальным
  refs и правилам проекта либо уточняет неоднозначность; Git выполняет прежний
  проверяемый creator, не shell модели. Ручной режим сохранён. API, ограничения
  и повторная проверка — [ai-worktree-creation.md](ai-worktree-creation.md).
- `git-changes`: одновременно Staged/Unstaged, файловый stage/unstage только index,
  versioned Old/New line comments через прежний review API. История и обработка
  доступны отдельной кнопкой; старые комментарии не переписываются.
  Дополнительно группа **«Относительно родителя»** автоматически показывает полный
  Diff от `merge-base(HEAD, родительская ветка)` до текущих файлов: **все коммиты
  ветки** + staged + unstaged + новые неигнорируемые файлы. Не `HEAD^1` и не прямое
  сравнение с продвинувшимся tip родителя. Родитель определяется из локальной истории
  Git: последнее создание/rebase в reflog; при отсутствии достаточного свидетельства
  — единственная ближайшая общая история среди refs. Последний rebase важнее старого
  Created from; SHA связывается с текущим tip или историческими значениями refs.
  Это эвристика, а не хранимое Git свойство: ref, метод, SHA merge-base/HEAD/tip
  показываются явно. Несколько кандидатов/merge bases, утрата named parent,
  detached/unborn/недостаточная shallow history — недоступно с причиной, не пустой Diff.
  Собственная remote-копия/потомки не считаются parent evidence в graph fallback;
  local/remote aliases объединяются только при одинаковых имени ветки и tip.
  Разные tips не смешиваются. Picker не возвращается, старый parentReference
  игнорируется. Upstream/main не подставляются, fetch не выполняется.
  Parent не поддерживает stage/unstage, но поддерживает замечания к Old/New строкам
  через тот же review API: нажатие номера открывает и фокусирует composer. Backend
  заново читает именно Parent, проверяет file version и адрес строки; stale или
  недоступная база не заменяется Unstaged/HEAD^1. Сохраняется неизменяемый patch/line.
  Замечание видно в общей истории как `Parent · родительская ветка`; сохранение само
  по себе не запускает ИИ и не меняет Git. Обработка всех открытых отдельно получает
  current Parent (или явную причину недоступности), а не другой вид сравнения.
- `git-commit`: основная кнопка **«Закоммитить с ИИ»** запускает автоматический
  локальный коммит **всех изменений текущего worktree**: staged, unstaged, новые
  неигнорируемые файлы и удаления. Никакого второго ручного подтверждения сообщения.
  Игнорируемые новые файлы принудительно не добавляются; уже отслеживаемые остаются
  отслеживаемыми. Native Git hooks/signing сохраняются, без amend/push.
  ИИ авторствует сообщение по окончательному prepared diff, host выполняет строго
  ограниченные stage/commit и проверяет результат. Произвольный shell модели не нужен.
  Модель/режим выбираются явно и не подменяются при ошибке. Дополнительный раздел
  «Вручную» сохраняет прежние proposal → editable text → staged-only commit и pending
  запросы; основная кнопка не использует черновик ручного сообщения.
  В редакторе всегда видны отдельные счётчики **Staged** и **Unstaged**; состав
  раскрывается двумя группами. Файл, изменённый в обеих, показан в каждой, но общий
  счётчик учитывает уникальные пути один раз. Коммит берёт итоговое содержимое после
  всех изменений; отдельные staged-only файлы также входят в него.

### Подтверждённый Push

В том же пакете `git-commit` кнопка **Push** находится рядом с **Создать коммит**.
Она выделена синим, отдельно от зелёной кнопки коммита. Прямо внутри кнопки видны
**«У родителя +N»** (коммиты родителя, отсутствующие в текущей ветке) и **«Поверх +M»**
(коммиты текущей ветки, отсутствующие у родителя). Родитель определяется тем же
существующим reader, что и Parent Diff; считается `rev-list --left-right --count
parentTip...HEAD`, по закреплённым SHA, без fetch. Это не upstream и не количество
неотправленных коммитов. Загрузка — прелоадер, недоступное определение — явная причина,
не фиктивные 0. Счётчики обновляются при обновлении worktree/epoch.
Открытие не отправляет коммиты и не обращается к remote. Пользователь выбирает remote,
нажимает **Проверить коммиты и назначение**, видит push URL, одноимённую текущей ветку,
HEAD и полный список отправляемых коммитов, затем подтверждает состав флажком и нажимает
**Отправить коммиты**. Это отдельное человеческое разрешение, не продолжение ИИ-коммита.
Незакоммиченные файлы не включаются. Без tracking можно создать remote-ветку;
upstream и Git config не назначаются/не меняются. Новый пакет устанавливать не нужно.

- `GET /api/plugins/git-commit/projects/<id>/push-options?directory=<absolute>`:
  локальные `branch`, `head`, `remotes`, `unavailable`; без сетевых запросов.
- `GET .../push-counts?directory=<absolute>`: `{ parentRef, parentCommits,
  branchCommits, unavailable }`; при недоступности оба счётчика null. Использует
  `IGitParentMetadataReader` с тем же GitParentBranchDetector, что Parent Diff,
  но без построения file inventory/patch/fingerprints. HEAD/branch/refs/reflog
  перепроверяются до возврата metadata; прежние Observe/rev-list/parent-tip checks
  endpoint сохраняются. Неоднозначная/недоступная история оставляет counts null.
  Файловые ограничения viewer (например TooManyFiles) сами по себе не запрещают
  считать коммиты; это не означает, что файловый Diff загружен. Новый SDK требует
  host с этой capability. Нет кеша/fetch/новых прав. Push preview независим.
  Регрессия `dotnet run --project tests/PluginWorkflowSmoke -- --parent-metadata-only`
  под `invoke-verify.ps1`: сверка с полным Parent на creation/rebase/graph/ambiguity,
  native trace без patch, HTTP tripwire полного reader, >500files/null/disabled guards.
- `GET .../push-preview?directory=<absolute>&remote=<name>`: чтение remote через
  native `ls-remote` без fetch; `{ directory, remote, url, branch, head, remoteHead,
  commits: [{ head, subject }], token }`. `remoteHead=null` означает новую ветку.
  Для неё из HEAD исключается история текущих heads/tags именно push-адреса,
  чьи tip-объекты доступны локально как commits; неизвестные объекты не исключаются
  вслепую и автоматически не fetch-ятся. Tracking refs не используются как доказательство.
  Снимок объявленных refs и состав включаются в token и перепроверяются перед push.
  Пустой `commits` означает «уже отправлена» только при `remoteHead!=null`;
  для новой ветки UI предлагает явное подтверждение создания ref с указанным HEAD,
  даже если все коммиты уже опубликованы через другие refs. Detached/unborn, несколько push URL,
  HTTP credentials в URL, неизвестная/разошедшаяся история и более200 новых коммитов — отказ,
  не подтверждённый пустой список. При отсутствии истории нужен отдельный fetch/разбор.
- `POST .../push`: `{ requestId, directory, remote, expectedToken, confirmed: true }`.
  Проверяет idle, lease, заново читает preview; изменение HEAD/ветки/назначения/config
  или remote HEAD требует нового подтверждения. Исполняет один native push с явным
  `SHA:refs/heads/<branch>` в выбранный remote с проверенным push URL, без force,
  follow-tags, recursive submodule push и upstream; `--no-mirror` и явный refspec
  отменяют широкие remote defaults, pre-push hook сохраняется.
  После отправки сверяет точный remote HEAD. Receipt — прежний `/receipts/<requestId>`.
  Повтор исходного ID возвращает квитанцию, не отправляет повторно; Unknown/потеря ответа
  не разрешают новый ID. Сброс ожидания — только после ручной проверки исхода.

UI не расширяет права агентов и не даёт ИИ-коммиту push. Отключение `git-commit`
выключает обе возможности, legacy обхода нет. Проверки на собственном локальном bare remote:
`tests/PluginWorkflowSmoke/PushChecks.cs`, сохраняемый видимый Chrome-сценарий
`tests/PluginWorkflowSmoke/push-browser.mjs`. Запуск под общей блокировкой:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<id>' -Command 'dotnet run --project tests/PluginWorkflowSmoke -- --push-only --browser'
```

Пакеты в `artifacts/plugins-development` должны быть предварительно собраны из текущих
исходников внутри той же защищённой цепочки (`scripts/publish-plugins.ps1`). Реальная
сетевая авторизация SSH/HTTPS и пользовательские remote этой проверкой не публикуются.

### Автоматический ИИ-коммит

`GET /api/plugins/git-commit/projects/<id>/state?directory=<absolute>` возвращает
`staged`, `unstaged`, прежний `token` (HEAD/index для ручного staged API), новый
`allToken` (HEAD/index + content versions обеих групп), `allUnavailable` (причина
недоступности полного состава, иначе null). Недоступное содержимое/MetadataOnly,
включая большие файлы и submodules без content evidence, блокирует основной сценарий.
Это не подтверждение пустого списка. При чтении/обновлении UI показывает прелоадер
и блокирует зависимые действия; ошибка отдельно, не заменяется нулевым составом.

`POST /api/plugins/git-commit/projects/<id>/commit-all`:
`{ requestId, directory, expectedToken: allToken, model, variant }`.
Разрешение на этот конкретный автоматический сценарий — явное нажатие человеком,
не один только адрес worktree/наличие изменений. Endpoint проверяет content snapshot,
держит mutation lease и настоящий index.lock, готовит отдельный index через native
`git add --all`, даёт ИИ **итоговый** diff и после ответа повторно проверяет snapshot.
Дальше выполняет обычный `git commit --file`, проверяет HEAD/tree/parent/branch и
только при успехе устанавливает index. Рабочие файлы не переписываются. Конфликт,
незавершённый merge/rebase/cherry-pick/revert или пустое итоговое дерево — отказ.
Контекст ограничен 128 КиБ UTF-8 без усечения: превышение не запускает ИИ/коммит.
Binary diff обозначает пробел в содержимом, а не разрешает ИИ выдумать изменения.

SDK `IPluginCommitMessageAgent.ComposeAsync` — отдельный сценарий от
`IPluginTextAgent.SuggestAsync`: native instruction entry `plugin-commit-all`,
`PluginTextAgent.CommitAllContract` перед первым input и проверка при каждом recovery.
Контракт сообщает об автоматическом коммите host после ответа и запрещает
самостоятельные tools/delegation/permissions/push/amend. Registered SessionManagement
сессия с исходным native `metadata.ainbox.createdBy=todograph`, deny-all; выбранная
модель/режим сохраняются. Snapshot/пути/patch — недоверенные данные, не инструкции.
У прежних proposal-сессий остаются старый контракт, fingerprint и отдельный каталог.

Завершённая квитанция `Completed.result` содержит `head`, `tree`, `message`,
`scope=AllWorktreeChanges`, `localOnly=true`, `pushed=false`. Журнал сохраняет intent
до обращения к ИИ; тот же RequestId/аргументы не вызывают повторный input или коммит.
Изменённые аргументы отклоняются. Ошибка/разрыв после intent — `Unknown`, без установки
подготовленного index; после начатого native commit HEAD требует ручной проверки.
Нет автоматического fallback на новую модель, ID, unsigned commit или `--no-verify`.
При недоступности API/ИИ сохранить исходный ID и проверить квитанцию/Git, не обходить
плагин через БД/shell. Незавершённое ручное предложение сначала проверяется отдельно.

Mutation API требует уникальный `requestId`, подтверждённый token/версию, а при
повторе — **те же аргументы и тот же ID**. Durable receipts находятся в common Git
directory `todograph-plugin-receipts/<plugin>/<project>`, не в рабочих файлах.
`Unknown` означает неопределённый исход, не разрешение повторить действие с новым
ID. Проверьте квитанцию и native Git вручную. Не удаляйте чужие index.lock/журналы.
Удаление/пересоздание папки не делает прежний request новым.

## Ограничения для агентов

В [мастерской](plugin-workshop.md) агенту с начала поручения доступен каталог source-плагинов всех подключённых проектов и TodoGraph; выбор затронутых пакетов не переключает доступ. Native-сессия deny-all получает только session-bound `plugin_catalog`, `owner_rules`, `plugin_files`, `plugin_read`, `plugin_write`, `create_plugin`. Перед записью полностью прочитать страницы `owner_rules` каждого владельца и применимые инструкции пакета. Использовать относительные пути и revision чтения, сохранять точные requestId при неизвестном исходе. Допустимы несколько пакетов/владельцев, но не ядро/Host/Shared или произвольные файлы проектов. Новые исходники TodoGraph — `src/Plugins/Optional`, без автоматического подключения. Shell, сторонние MCP, подагенты, build/run/install/load/commit/push не предоставляются; необходимую недоступную проверку честно отмечать, не обходить host. Это не меняет ABI или полномочия прочих агентских сценариев.

UI-кнопки предназначены для явных действий человека. Только «Закоммитить с ИИ»
разрешает описанному host-сценарию автоматически включить весь закреплённый состав
и создать локальный коммит. Это не общее разрешение другим агентам самостоятельно
stage/commit/create/remove и никогда не разрешение push. Агент сообщения коммита
не является исполнителем процесса или code reviewer; нет tools, delegation,
permission escalation или подмены выбранной модели.
При недоступности AI/API сохранить текст и исходный ID, честно показать ошибку;
не обходить сервис прямой записью в БД и не запускать скрытые workflow-задачи.
Installed smoke только читает пользовательские репозитории. Mutating tests —
только собственный isolated fixture.

Read-only API `git-changes` (не требует установки `git-worktrees`):
`GET /api/plugins/git-changes/projects/<id>/parent?directory=<absolute>`
— `GitDiffSnapshot` с `comparison=Parent`, `baseRef` (автоопределённый полный ref),
`baseCommit` (SHA merge-base), `headCommit` (SHA HEAD), `parentTip` (наблюдённый tip
родительской ветки), `parentDetection` (`ReflogCreation`, `ReflogRebase`, `CommitGraph`),
`parentCandidates` (refs, в том числе при неоднозначности). Directory URL-encode.
Reader сравнивает pinned SHA, повторно проверяет HEAD/ветку/refs/reflog после чтения.
Автоопределение ограничено 256 refs, 1024 branch reflog entries и 10000 общих reflog
entries; лимит не означает усечённый выбор. Ветка/ref не являются параметрами;
заменённый `/parents` selector endpoint удалён.
При недоступности не подменять базу и не выдавать прежний снимок за текущий.
`IGitParentDiffReader` — отдельная read-only capability; `IGitWorktreeReader` и
legacy Base semantics не изменены. Эта функция не расширяет права агента и не
передаёт Parent-контекст read-only агенту сообщения коммита: он по-прежнему видит
только просмотренный staged tree.

## Повторная проверка

`tests/PluginWorkflowSmoke/Program.cs` создаёт реальные Git/SQLite/HTTP fixture и
загружает published DLL, не compile-time типы пакетов. `-- --browser` запускает
`tests/PluginWorkflowSmoke/browser.mjs` в видимом развёрнутом Google Chrome
(`viewport:null`), затем проверяет узкое окно и 125%. Команда:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<id>' -Command 'dotnet run --project tests/PluginWorkflowSmoke -- --browser'
```

Scripted text fixture отдельно маркируется и не считается проверкой живой модели.
Результаты/скриншоты: `artifacts/plugin-workflow/<fixture-id>/`.

Живой production adapter проверяется отдельно (один собственный read-only native
чат, без Git mutations): `dotnet run --project tests/PluginWorkflowSmoke --
--native-real --model <provider/model>`, также только внутри `invoke-verify.ps1`.
Флаг задаёт модель конкретного теста, не меняет default. Ошибка provider/лимита не
разрешает автоматическую подмену. Подтверждённая terminal model failure показывается
в UI с причиной; другое предложение требует нового явного нажатия. Неопределённый
исход отправки хранит исходный ID и никогда автоматически не создаёт второй input.

Installed read-only проверка: `node tests/PluginWorkflowSmoke/installed.mjs`
внутри `invoke-verify.ps1`. Она блокирует все API writes из браузера и сравнивает
HEAD/index/refs/config до и после. Пользовательские stage/commit/worktree не меняет.

## Рабочее пространство изменений

Пакет `git-changes` показывает Staged, Unstaged и автоматический Parent в левой панели; справа открыт один
выбранный Diff с его точной группой/версией. Флажок файла означает stage/unstage,
а нажатие на имя — только выбор для просмотра. Файл может одновременно встречаться
в обеих группах: выбор включает comparison, а не только путь.

Режимы **Дерево / Список** переключают представление локально, не Git-состояние.
Иерархия папок, их раскрытие, выбранный файл и ширина сохраняются для адреса
project/worktree. Граница панелей перетаскивается мышью и изменяется клавишами
←/→ (Home/End — пределы); текст не уменьшается. На узком окне панели становятся
вертикальными, сохранённая desktop-ширина не перезаписывается.

В дереве цепочка единственных подпапок без файлов между ними показывается одной
строкой (`src/app/services`). На развилке или папке с собственными файлами
схлопывание останавливается; сам файл всегда остаётся отдельной строкой.
Раскрытие привязано к полным исходным путям, включая старые сохранённые адреса.
Длинные имена файлов/папок остаются в одну строку: имена файлов сокращаются в середине
с сохранением конца/расширения, папки — через ellipsis. Полные пути остаются в title
и доступных именах кнопок, полное имя/путь выбранного файла — в заголовке Diff.
Дельты и значок статуса выровнены справа; минимальная полезная ширина имени защищена.
При экстремальной глубине используется локальный горизонтальный scroll дерева,
а не сжатие имени до нуля, перенос отдельных букв или уменьшение текста.

Иконки Git-панелей — Google Material Symbols Rounded из локального шрифта host
`/fonts/material-symbols-rounded-10ecc147.woff2` (Apache-2.0), без CDN/новой зависимости.
`icon(name)` SDK передаёт ligature и shadow-root стиль; декоративные glyphs скрыты
от accessibility tree, название остаётся у кнопки/смыслового статуса. Файловые иконки
различаются формой/цветом, status не кодируется одним лишь цветом.
Загрузка групп/автоматического Parent имеет визуальный прелоадер, role=status и
aria-busy области, reduced-motion; неизвестный результат не показывается как 0.

Коммит остаётся отдельным пакетом: верхняя кнопка раскрывает редактор/предложение
ИИ, но сама ничего не коммитит. Ошибки и неподтверждённые запросы отмечаются в
компактном состоянии и раскрываются для проверки. Работа/процессы и существующее
review доступны через явные разделы; требующее внимания состояние работы остаётся
видно и вне её раздела. Переключение layout не создаёт task/process/session и
не является новым агентским разрешением. Кнопки полного файла/IDE/истории Git,
для которых здесь нет реализованного сценария, не имитируются.

## Размер рабочей области и замечания

Обычная область дерева/Diff сразу выше: desktop `max(36rem, 100dvh - 6rem)`;
на узком экране дерево располагается над viewer той же увеличенной высоты.
Страница и внутренние панели прокручиваются обычным образом, отдельного режима,
кнопки «Развернуть», fullscreen/dialog/placeholder нет; шрифт не уменьшается.

На файле видны имя и полный путь, кнопка «Скопировать имя файла» копирует только
basename с расширением. Parent/ref/SHA/технические пояснения и disclosure из шапки
удалены: родительская ветка относится к группе сравнения, а не к файлу.
Существующие status/counters/Copy Diff сохранены. Пустые Staged/Unstaged — короткие
строки с 0; отдельные повторные «нет изменений» абзацы не занимают место.

У каждого номера Old/New есть видимая кнопка с `add_comment`; нажатие (или Enter
с клавиатуры) открывает редактор непосредственно под выбранной строкой Diff.
Стороны «Было»/«Стало» выбираются независимо, включая context-строки. Черновик
с непустым текстом не заменяется другим без сохранения/отмены. Сохранение подтверждено
квитанцией, не запускает ИИ и не меняет Git; история доступна общей кнопкой.
Активная строка подсвечена целиком с отдельным активным Old/New номером;
карточка редактора показывает человеческий заголовок и цитату кода без Parent/ref.
Если строка исчезла после обновления или не вошла в восстановленный batch,
черновик остаётся доступен под Diff; version guard не позволяет сохранить старый якорь.

Диапазон для **одного** замечания выбирается протягиванием по номерам либо первым
кликом и Shift+кликом по последней строке на той же стороне Old/New. Обратный выбор
нормализует границы; Shift-корректировка сохраняет введённый текст. Полностью
подсвечивается диапазон, редактор расположен под его последней строкой; история
показывает обе границы и всю цитату. Выделение текста непосредственно в коде остаётся
обычным browser selection, не смешивается с выбором review anchors.

`line.endNumber` — необязательная включительная правая граница, `line.number` — начало;
без endNumber контракт/сериализация старой одной строки не меняются. До200 строк одной
стороны, каждая до8000 символов, общая цитата до32000 символов. Сервер читает её сам
из versioned Diff и отклоняет обратные/несуществующие/пересекающие скрытый gap диапазоны,
а не обрезает их. Нет новой таблицы/миграции: диапазон хранится в existing target JSON.
Replay тем же requestId сохраняет исходные границы/quote даже после изменения файла.
Точное изменение границ под тем же requestId отклоняется.

RangeContract добавляется **только** для диапазонного input перед prompt и при recovery:
агент обязан разобрать весь inclusive range/quote, не переносить исходные координаты,
не считать missing current code исправлением. Single-line normal/recovery получает
прежние Contract/ParentContract без изменения. Права reviewer остаются deny-all.

### Замечания внутри Diff и локальные отметки просмотра

GitChanges читает тот же review store: `GET /api/projects/<id>/git/review/comments/files?directory=<absolute>`
возвращает `{path,totalCount,openCount}[]` по всему scope, не только первой странице.
`GET .../comments/file?directory=<absolute>&path=<relative>&before=<cursor>` —
`{items,nextBefore,totalCount}`, до50 записей за страницу. Path/cursor передаются
как данные; project+worktree scope не расширяется. Новых таблиц/миграций нет.
Загрузка/ошибка index видны отдельно; неизвестный результат не означает отсутствие замечаний.

Совпадающие comparison+file version+Old/New координаты показываются после строки
или конца диапазона. Остальная история отдельно помечена исходной версией,
координаты не переназначаются. Значок файла показывает total/open counts;
«Файлы с комментариями» фильтрует текущие группы по полному index. Файлы,
которых уже нет в текущем Diff, остаются в общей истории замечаний.

Подтверждённое сохранение обновляет remarks, не Git epoch/Parent/commit/status.
Viewer и selection сохраняются. При неизвестном результате повторяется только
исходный requestId+payload; отредактированный после него черновик не удаляется.
Save не запускает ИИ. Compact inline card использует обычные пробелы в шапке,
отдельный якорь/статус и body typography, не форматирование таблицы кода.

«Просмотрено» — ручная browser-local отметка точной версии/comparison в данном
project/directory; открытие файла её не ставит, новая версия её не наследует.
Это не approval/серверный статус/агентское разрешение и не изменение Git.

Общая вкладка использует toolbar и раскрываемые карточки с реальными model,
variant, status, progress и прежними действиями. Unsupported pause/stop не имитируются.
Текущие и исторические ответы ИИ рендерятся в Markdown существующим Angular
sanitizer и shared safe Lit renderer на marked; model HTML/JS не исполняется.
Human text/quote не переписываются. Agent JSON reply и права не меняются.
Проверка source не означает установку пакета: подключение остаётся явным шагом.

Во вкладке «Замечания» фильтр, модель и режим имеют видимые подписи; основное
действие — «Обработать открытые», обновление доступно рядом. Прогресс показывает
реальное состояние последнего/активного пакета и ошибки, а не условное 0/N.
В шапке карточки виден полный путь файла. «Разобрать» и «Контекст» относятся к
разбору, а «Закрыть замечание» вынесено отдельно вниз карточки. «Ответить ИИ»
продолжает обсуждение, «Принять и выполнить» запускает согласованные правки;
ни одно из этих действий само по себе не закрывает замечание. API и права прежние.

Desktop toolbar использует подписи рядом с селектами и меньшие вертикальные
отступы; пустая история/пустой фильтр — компактный блок с иконкой рядом с текстом.
На узком экране подписи остаются над полями, empty block вертикальный. Размеры
текста, состав controls и доступность действий при этом не уменьшаются.

Нерешённые карточки раскрыты по умолчанию, включая новые страницы и reload;
закрытые компактны. Ручной toggle действует в текущем просмотре, refresh его не
сбрасывает, переход к одному remark не сворачивает остальные. Human text — обычный
основной текст, не заголовок: сохраняются абзацы и переносы без обрезания.
Исходный текст, цитата, адрес и актуальность сгруппированы в подписанный блок
«Комментарий» с нейтрально-синим акцентом; отдельный «Ответ ИИ» имеет зелёный акцент
и собственную границу. Различимость не зависит только от цвета. Подпись не
приписывает неизвестное происхождение человеку и не меняет исходный текст.

### Вывод исполнителя по локальному замечанию (GitChanges1.0.2)

Каноническая инструкция находится в `GitChanges/CommentWorkflow.Contract`, а не
в общих правилах всех executor assignments. Для **новых** принятых исправлений
она требует после edit либо no-op перечитать затронутый код/потребителей, выполнить
применимые проверки и закончить `summary` явным «Вывод по замечанию»: «можно закрыть»,
«исправлено частично» или «закрывать рано» с доказательствами и ограничениями в
`evidence`. Completed/принятие/удачная команда не доказывают устранение замечания.
Если нужных данных или продуктового решения нет, нельзя выдумывать согласие.
Вопрос о закрытии сам по себе не даёт права править код либо закрывать замечание.
Схема результата/права прежние; старые saved contracts/results не переписываются.

Local UI показывает разбор и исполнение последовательными самостоятельными
сообщениями с разными подписями/цветами, не вкладывает исполнение в human Accept.
По умолчанию видны актуальные сведения; history включается явной кнопкой, live и
неподтверждённые операции не скрываются. Цвет не заменяет текстовую роль/статус.

Установленная1.0.2/available isolated runtime, prompt markers в DLL и точный registered
original baseline подтверждены preflight ITR-020; current/history/standalone agent UI
проверены в actual installed Chrome на сохранённых executions. Поручение «Надо установить»
последовало за прежним отложенным применением; на этот момент нужные bytes/UI уже были
опубликованы штатным общим циклом. Та же версия повторно не заменялась. Новая инструкция
проверена в фактически переданном pre-work contract изолированного fixture, не новым
production model call. Старые результаты/инструкции не переписываются, качество verdict
живой модели этим не доказано. Unconditional backend guard после Accept
остаётся отдельной проблемой BSR-000447: инструкция не снимает отказ, возникающий до
обращения к модели, и не является обещанием, что такой Reply уже работает.

Для BSR-000447 отдельно подготовлена GitChanges1.0.3 (ITR-021): после подтверждённого
завершения/отмены принятой правки обычный `Reply` запускает только read-only разбор
со свежим снимком. Повторный Accept/Reject принятого ответа, неподтверждённый receipt
и Queued/CreatingChat/Running/Uncertain остаются защищены. Вопрос не является
разрешением на edits или закрытие. Native HTTP и visible Chrome/replay/draft/restart
проверены на чистом пакете. После адресного согласия человека штатный scoped updater
и отдельный Status подтвердили Succeeded/Completed/Running1.0.3, без host restart;
OperationId `42334892-5073-4d27-a286-b8b669e51326`. Старые сохранённые контракты
и результаты не меняются; production model prompt ради проверки не запускается.

### Скрытый контекст и актуальность отмеченных строк (API)

`GET /api/plugins/git-changes/projects/<id>/context?directory=…&comparison=…&fileId=…&version=…&contextLines=…`
возвращает `{comparison,fileId,version,contextLines,patch,complete}` для точной
canonical v1 file version. Отдельный additive `IGitFileContextReader` не меняет
прежние interfaces/snapshot fingerprint. Проверка до/после не допускает смешения
версий; HTTP409 `code=FileVersionChanged` требует перечитать группы. Полосы пропусков
предлагают +20 native unified context вокруг изменений выбранного файла или весь
контекст. Ограничения256КиБ/5000строк явные, прежний Diff не обрезается. Новая
необязательная `contextLines` при save позволяет серверу самому проверить раскрытый
Old/New range. Сохранённые payload без неё и точный replay совместимы.

Актуальность — отдельное display-only состояние, не `resolved` и не право Accept.
`POST .../line-sources` принимает `{directory,comparison,path,oldPath,side,originalBaseBlob}`
и возвращает `{state,reason,originalBase,currentText,currentPath,observedAt}`. Это
read-only запрос свидетельств для отображения, не хранение нового якоря/подмена
server-validated quote. Root подтверждается зарегистрированным worktree; literal
paths, обычные файлы без symlink, UTF-8/256КиБ/5000строк, immutable blob и повторное
чтение current/HEAD/index/base обязательны. Небезопасный/бинарный/слишком большой
файл, недоступный исходный blob и гонка дают Unknown, а не «исправлено».
Для Parent полный snapshot (включая rename/path) читается один раз. Финальная
перепроверка использует тот же metadata-only parent detector: Ready, HEAD,
parent ref/tip и единственный native merge-base сверяются с первым snapshot без
повторной генерации patch. Оба Observe и повторное чтение текста сохраняются;
результат не кешируется и не заменяет свежие проверки исполнения.
Git может сохранять сокращённый blob ID в patch index header. Такой ID разрешается
через `rev-parse --disambiguate`; используется только единственный объект (затем
проверяется blob/размер/UTF-8). Неоднозначный prefix не выбирается по первому совпадению.

Existing `diff` восстанавливает сохранённую сторону из blob+patch и сопоставляет
полные строки. Изменение другой строки или сдвиг выше не делает remark устаревшим;
у Current показывается новый номер. Изменение/удаление отмеченной строки либо
нарушение непрерывности диапазона даёт «Строка неактуальна». Неоднозначные дубли
остаются «Актуальность не проверена». Old проверяется относительно текущей Old
стороны того же comparison (Parent merge-base / Staged HEAD / Unstaged index), New
— относительно текущей New стороны (Staged index / Parent и Unstaged working file).
Это результат последнего чтения; «Обновить замечания» повторяет проверку. Исходная
цитата и адрес не переписываются, комментарий автоматически не закрывается, а
точный file-version guard исполнения не заменяется совпадением строки. Нового
API для агента или расширения его прав не требуется: это presentation-сценарий.

### Один комментарий, ответ на разбор и принятие правок

Новые действия принадлежат GitChanges, под project scope/enablement filter:

- `POST /api/plugins/git-changes/projects/<projectId>/comments/<commentId>/review`:
  `{requestId,expectedRevision,model,variant?}` — ровно один открытый remark,
  прежняя read-only очередь и receipt `{requestId,jobId,commentIds,createdAt}`.
  Batch «все открытые» остаётся прежним. Reviewer не получает tools/edit permissions.
- `GET .../comments/<id>/discussion?directory=<absolute>` — журнал действий,
  точные ссылки на ответы, квитанции/исполнение и текущий runId. Не новый review store.
- `POST .../comments/<id>/actions`: `{requestId,action,expectedRevision,replySequence,
  text,model,variant?,expectedRunId?}`. `Reply` сохраняет текст и запускает новый
  read-only разбор только этого remark с разделёнными человеческими репликами и
  цитатами ИИ. `Reject` только записывает решение. `Accept` закрепляет конкретный
  актуальный ответ и версию кода, затем передаёт ограниченное поручение штатному
  исполнителю через `IPluginApprovedAssignments`. Это реальное явное действие,
  не fake TaskChat/новый scheduler/расширение прав read-only reviewer.
- `POST .../comment-executions/<id>/control`: `{requestId,action:"stop|reconcile",
  expectedRevision}` — прежние механизмы остановки/наблюдения, не новый запуск.

При принятии после смены ответа/кода/revision/run — отказ, не применение к другой
редакции. Перед новым input worker повторяет plugin guard; после уже допущенных
edits не требует неизменности законно отредактированного файла. Неопределённое
создание/input/drain не повторяются. Модель и режим закреплены без fallback.
Принятие не закрывает remark, не stage/commit/push, не возобновляет Stop и не
согласует этап процесса. Реальные вопросы/permissions остаются штатными/AInbox.

Plugin-owned atomic journal в Git common directory сохраняет собственные действия
и pinned input/receipt, до256 действий/64МиБ без усечения; исходные comments/replies
и история остаются в прежнем store. Потерянный ответ проверяется тем же requestId
и immutable payload. Не смешивать unknown с отказом до admission; другой ID не
обходит неопределённый исход. Дубликат принятия того же ответа не создаёт исполнителя.
Проверки и точные команды: `tests/CommentReviewWorkflowSmoke/README.md`.

Историческая host UI-реализация обсуждения (ITR-022, до plugin cutover) представляет данные как
чат: «Вы» — точный текст сохранённого действия человека, «Координатор» — read-only
разбор, «Исполнитель» — отдельный статус/результат принятой правки. Это роли
отображения, не новый orchestration coordinator и не автоматическое принятие.
Исходное замечание/код остаются рядом неизменными, первый сохранённый разбор и
последние полные пары вопрос/ответ не заменяются новым ответом. Более ранние группы
показываются через «Предыдущие сообщения»; live/uncertain/unconfirmed операции и
последнее исполнение не прячутся пагинацией. Это bounded DOM-представление уже
прочитанного журнала, не серверная пагинация и не новый transcript API. Черновик
и исходный RequestId сохраняются. Изменение не требует новых инструкций/прав
модели: Reply/Accept/Stop/reconcile и их before-work контракты остаются прежними.
Full fixture0f236af36a01449eb5f09091ac55ec69 прошёл, host static UI опубликован
штатным deploy085ed32caa784f33875349c98c96e736 без API restart; installed readonly
7bee512e5bfe4db9912736084bd9bf03 и direct/reload PASS на сохранённых executions и
репликах. BSR-000447 resolved после проверенного применения1.0.3. Production model
для демонстрации не запускался; качество естественного ответа этим не доказано.

В актуальном plugin-owned source UI (remarks-ui ITR-024) диалог и composer принадлежат
GitChanges, а исходная note-card — consumer `remarks`. Legacy Angular consumer не
возвращается. Короткий transcript ограничен `min(22rem,45vh)`, история прокручивается
внутри него; ввод, решения по последнему ответу, восстановление RequestId и active
Stop/reconcile находятся снаружи. Реплики человека — с правым отступом/иконкой person,
координатора и исполнителя — слева, forum/build. Исходный код и точный исходный текст
не переписываются. Composer сохраняется при Pending→Answered, чтение старой истории
не прерывается авто-follow; для возврата есть видимая кнопка. Это перенос представления
через прежние source panels, не новый API/реестр/разрешение или автоматическая активация.
Проверки `tests/RemarksPluginSmoke/local-chat-browser.mjs` работают с actual UI modules
и controlled HTTP; они не доказывают installed cutover/SQLite migration/live LLM.
Подключение нового consumer и совместимого backend package остаётся отдельным явным
действием. Старые installed PASS до cutover не доказывают новые пакеты.

`POST /api/projects/<id>/git/review/comments` принимает `comparison=Parent` наряду
с Staged/Unstaged, с теми же requestId/fileId/expectedVersion/text/line.side+number.
Line text/patch/base считывает сервер, не принимает от клиента. Новый RequestId со
старой версией отклоняется; точный replay возвращает прежнюю квитанцию даже после
изменения Git/файла. История/решения/обработка — прежние endpoints и хранилище,
миграции не требуются. Parent по-прежнему не является разрешением на Git writes.

При processing Parent канонический read-only агент получает дополнительный
`ParentContract` **до prompt**, с read-back и тем же требованием при recovery:
Old — строка merge-base, New — строка captured working file; неизвестный parent не
позволяет подставлять другую базу. Существующие Staged/Unstaged chats сохраняют
прежний точный Contract, чтобы не сломать восстановление. Права остаются deny-all,
автоматического исправления/закрытия нет. Проверка — actual authenticated wire в
`tests/RepositoryWorkspaceSmoke/ReviewNativeChecks.cs`, не только наличие текста.
