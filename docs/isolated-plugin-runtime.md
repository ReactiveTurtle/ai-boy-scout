# Isolated lifecycle пакета (первый host-срез)

Source ITR-048: `launchCommands/application-launch-commands-v1` — inert command-only
режим прежнего launch catalog/binding. Нужны isolated-v1/owner guard/presentation и
точные admitted POST/read-only GET API refs; managed provider/engine exports и engine
import этому owner не предоставляются. Actual source selection/catalog не создают
process handles или native attempts. Старые managed dispatch пути отказывают до
новой reservation; история не переписывается. Command-mode metadata change требует
полного host/package пути; unchanged mode допускает scoped update. Это не установленный
SM/UI cutover, не native permission или дополнительный bounded runtime profile.

Source ITR-042: `worktree-mutation-guard-v1` — отдельный scoped owner export,
не process handle/import. Host-only executor держит private guard и generation lease
через callback, async cleanup и scope disposal. Cancellation не освобождает scope
пока действие реально не закончено; reload/shutdown ждут drain без Stop приложений.
4active/0waiting на runtime, ошибки private кода санитизируются до release.
Source ITR-045 добавляет `IPluginWorktreeMutations`: импорт закреплён за identity
поколения consumer; host удерживает consumer+owner до callback/finally и cleanup,
общий budget4/0 включает policy/acquisition. Full shutdown посылает mutation
cancellation до slot drain, не Stop приложения и не ранний release. Host-only
`IWorktreeMutationAdmission` не импортируется: отсутствие реализации отказывает до
callback. ITR-045 private worker fixture использует controlled policy; source ITR-046
подключает API policy и actual removal отдельно (не установленный SM cutover).
Callback использует полученный token, не только
worker stoppingToken; scoped reload не отменяет mutation ради публикации.
Source ITR-043 добавляет durable owner requirement/binding/root. Отсутствие
guard нельзя выдавать за idle. Контракт — [плагины](todograph-plugins.md).

Source ITR-038: controlled project POST с `hostAdmission: application-command-v1`
получает обязательный host-only application admission после one-use caller ticket
и проверки body/current declaration. Короткий scope удерживается до завершения
plugin response callbacks и scoped disposal вместе с generation lease, не выдаётся
автору как импортируемое разрешение. Отказ/отсутствие capability не вызывает handler;
после отмены/ошибки освобождение не отправляет Stop. Это не process ownership,
idempotency store или lifecycle долгой native activity после ACK/restart. Marker
не разрешает установку/исполнение, не обновляет старые пакеты автоматически.
Контракт и ограничения — [плагины](todograph-plugins.md), фактическая проверка —
unified-service-management-launch/ITR-038; installed cutover не выполнен.

Статус foundation: ITR-007; миграции/independent publisher/verifier и удаления backend
legacy: `.agent-work/tasks/plugin-scoped-deployment/ITR-027-cutover-host-publication.md`, ITR-030/031.
Foundation и поддержка подготовленных пакетов отделены от установки произвольного
кода. [Локальный scoped maintenance CLI](plugin-local-maintenance.md) добавлен
отдельным ITR-012; его состояние проверки/публикации фиксируется в записи итерации.

## Контракт

Необязательное поле `plugin.json`: `"runtimeMode": "isolated-v1"`. Без поля или при
`startup` parser сохраняет metadata/default путь **только без backend DLL**.
Backend startup/root-DI loader удалён: host возвращает `PluginBackendLifecycleRequired`
до исполнения DLL, installer/verifier тоже отказывают. `isolated-v1` требует backend DLL
и поддержанного host. Unknown/null отклоняется, не считается startup. `RuntimeMode` —
непозиционная init-property `PluginManifest`: constructor/Deconstruct ABI v1 прежние.
Старый host с запретом неизвестных полей безопасно откажет новому маркеру.

Marker — заявление совместимости, не разрешение на установку и не sandbox. Старые
пакеты не мигрируют автоматически; создание/сборка/открытие репозитория не загружают DLL.

## Поколение и guards

Поколение владеет collectible/in-memory loader, private DI и ASP.NET pipeline,
private Generic Host/workers. Используется стандартный supervision BackgroundService,
не второй scheduler; stopping приватного host не останавливает TodoGraph.
Root DI не получает экземпляры/регистрации/endpoint delegates этого плагина.
Lease и scope запроса живут до завершения response callbacks: plugin OnCompleted
идёт до освобождения host lease. StopAsync недостаточен: дополнительно проверяется
завершение BackgroundService.ExecuteTask. Живые сервисы не dispose-ятся ради PASS.

Host проверяет ownership/enablement после private routing по projectId:guid, не
body/query. Внешние loopback/Origin guards сохраняются. Failed/blocked не выдаётся
за активный пакет; private API возвращает 503 с причиной, каталог — ошибку.

## Общие внешние библиотеки: явная host-политика

Host composition может зарегистрировать **конкретную** общую внешнюю библиотеку:
`services.AddPluginSharedLibrary(typeof(PublicAnchor), "Package.Id", exactVersion)`.
`PluginSharedLibraries.PackageVersion(typeof(PublicAnchor))` берёт package patch/prerelease
из фактического `AssemblyInformationalVersion`, не из `AssemblyVersion`; optional
`+build/commit` metadata не является другой версией пакета. Для текущего формата нужна
полная числовая SemVer `major.minor.patch` с optional prerelease, не диапазон версий.
Регистрация принадлежит host, не ModuleContracts, manifest или import плагина.
Присутствие DLL в root, dependencies/source grants не разрешают sharing/установку.

Допустим только простой публичный Type anchor из **уже загруженной Default,
noncollectible** внешней assembly. Private/collectible/dynamic/generic anchors,
ModuleContracts/host и SDK-зависимые plugin assemblies, конфликтующие/повторные
регистрации отклоняются. Политика описывает package ID + exact package version +
assembly identity; она не регистрирует DbContext, модели, экземпляры или сервисы
плагина в root. TodoGraph composition явно перечисляет EF Core, Abstractions,
Relational и Microsoft.Data.Sqlite.Core по публичным anchors; Plugins.Host не зависит от EF и не ветвится по ID
плагина. При отсутствии этой политики прежние plain isolated packages/фиксированный
offline verifier не требуют EF binaries и не получают sharing по догадке.

До Load/constructor/ConfigureServices проверяются inert package metadata: inventory
до4096 entries/256МиБ, основной `.deps.json` до2МиБ/depth32 с уникальными ключами,
однозначный active target, единственный matching package/runtime asset, exact version
и PE assembly references. Если matching DLL приложена, проверяются её informational
version и assembly identity (name/version/culture/public-key-token); `AssemblyVersion`
сам по себе недостаточен. Missing/unknown/ambiguous/mismatched запрос зарегистрированного
имени даёт `PluginSharedLibraryCompatibility` с путём rebuild по разрешённой версии
либо отдельного штатного обновления host-политики. Код, restore/hooks/generators при
этом не исполняются. Нативные и RID-specific shared runtime assets этим срезом не
разрешаются; текущий формат требует обычный managed `runtime` asset в selected target.

Binding использует существующий McMaster2.0 sharedTypes/DefaultContext. Эта библиотека
транзитивно расширяет sharing **даже для DLL, отсутствующих в package**: одного списка
физических PrivateAssemblies недостаточно, CLR может вернуться в Default. Поэтому
host до author constructor вычисляет ровно closure прежних SDK anchors и новых
разрешённых Default anchors (до2048 assemblies), не все root-loaded assemblies.
Обычные framework references распознаются по actual Default file location и runtime
assets в фиксированных `Microsoft.NETCore.App.deps.json`/`Microsoft.AspNetCore.App.deps.json`
рядом с фактическими Core/ASP SDK anchors. Префиксы `System.*`/`Microsoft.*` и TPA-list
сами по себе не дают sharing; каталогов пользователя host для этого не ищет.

Новый promoted companion вне прежней SDK closure/actual framework/явной policy обязан
иметь единственную managed DLL непосредственно рядом с entry, единственное matching
`runtime` asset + package/project version в selected `.deps` target, совпадающую
informational package version. PE references частных потребителей требуют того же
имени, PublicKeyToken и culture; разрешена только равная или более новая AssemblyVersion
в пределах той же major/minor, как bounded forward binding .NET. Exact NuGet version
и selected asset/DLL metadata по-прежнему совпадают; shared-library requests не получают
этого послабления и сохраняют exact host identity. Старшая reference, другая major/minor,
подпись или culture отказывают до конструктора. Допустим точный flat asset key либо
явный flat `localPath`. После admission имя явно private в McMaster; fallback в Default
не становится допустимым при mismatch/отсутствии private DLL.
Отсутствующая DLL, неоднозначность, mismatch или non-flat/external/RID-only private
resolution этого companion дают понятный `PluginSharedLibraryCompatibility` **до
конструктора**, с предложением rebuild/bundle exact helper; host не угадывает probing
path и не подменяет отказ Default-unification. Это ограничение нового promoted
companion, не требование упаковать все framework refs и не запрет прежних private
NuGet/provider/native библиотек, не попавших в shared-anchor expansion.

Это не новое право обходить package resolution и не sandbox. Другие пакеты/модели/DbContext/services/
DI scopes остаются в private generation. Для EF **по-прежнему обязателен generation-local
`UseInternalServiceProvider`**: shared код не разрешает глобальный model/provider cache
частных типов. Не очищать глобальные meters/framework caches reflection и не ослаблять
resurrection WeakReference collection check. Регистрации адресуют подтверждённые
private-EF meter и private-SQLite AppDomain/timer roots; отсутствие других roots доказывается отдельно actual
HTTP/workers/imports/guards и6collections, а не регистрацией или сборкой.

Проверка generic policy без EF: `tests/PluginSharedLibrariesSmoke/run.ps1` только через
`scripts/invoke-verify.ps1`; отдельный воспроизводимый missing-helper probe —
`tests/PluginSharedLibrariesSmoke/unbundled-helper.ps1`, с сохранением actual binding /
pre-constructor refusal evidence. Реальный GitChanges и состояние rollout фиксируются в
`.agent-work/tasks/plugin-discovery/ITR-012-owner-generation-release.md`; наличие кода
не означает PASS/разрешённую публикацию. Этот контракт **не расширяет** fixed offline
compiler references мастерской, не добавляет PackageReference/restore capability и
не объявляет dependency runtime проверенным без его отдельной fixture.

## Host capabilities

Imports проходят только через фиксированный compile-time allowlist host
(`IsolatedHostImports.cs`), по shared интерфейсам: project context/settings/scope/
availability; public Git file/parent/worktree readers и creator; plugin dialog,
approved assignments/comment reviews/AI agents/package scripts; SessionManagement
IChatSessions/IChatSessionCatalog/IReadOnlyChatRuns/IUserChatSessions; AInbox
choice/text requests; host launch-engine proxy (кроме собственного engine export).

`IPluginAiProfiles` передаётся отдельным caller-bound bridge: аргумент pluginId
обязан совпадать с фактическим private caller, читать/писать профиль другого пакета
запрещено до обращения к host service. Это прежний SDK профиля, не новая модельная
настройка Boy Scout в host и не разрешение запустить ИИ. Состояние проверки этого
bridge — `.agent-work/tasks/boy-scout-plugin/`.

Additive `IExternalChatSessions` — адресное подключение существующей пользовательской
сессии через SessionManagement. Его отдельный host bridge закрепляет actual caller
plugin ID; consumer из аргумента не может выбрать чужой пакет. Не импортирует native
transport, не переносит внешнюю сессию в managed реестр и не меняет её provenance,
permissions/model. Проект/worktree/доступность перепроверяются на каждом вызове,
idle — перед prompt; details и статус публикации — [контракт чата](development-dialog.md).
Новый additive метод `PendingFactsAsync` (`external-chat-pending-facts-v1`) использует
тот же caller-bound bridge; нового импорта/Sessions.Transport плагину нет. Только
существующий linkId/projectId; unknown/incomplete => pending=null/complete=false,
не admission/permission/retry. Scope/native identity перепроверяются после чтения.
Backend-only GET/DTO/private JSON metadata и тесты описаны в development-dialog.md;
source1.3.5 не объявляет installed/runtime-проверку. Старые реализации SDK отказывают
NotSupported, не возвращают пустой результат; старые consumers продолжают старые методы.
DispatchProxy генерирует forwarding только по shared T и host class, не private
implementation types. Additive `WorkTurnFactsAsync` / `external-chat-workturn-facts-v1`
использует тот же bound consumer и generated JSON: detached newest idle/assistant
boundary + pending3, не Ready/task completion/conditional send. Старые host/providers
отказывают NotSupported, native/legacy fallback нет. Общий2/16/25s owner budget и
tracked actual-I/O drain разделяются с PendingFacts. Это source/private fixture срез,
не установленный API/nativeJobs или SDK byte-delivery proof. DispatchProxy forwarding
также не удерживает private типы за scope.
Additive `SubmitContinuationAsync`/`ObserveContinuationAsync` — bound
`external-chat-conditional-continuation-v1`: отдельно разрешённая первая conditional отправка и
чистый original receipt GET. Provider prepared plan остаётся внутри SessionManagement, не импорт
плагина. Generated JSON ограничивает новый POST64КиБ; original uncertainty не retry permission.
Sent — acceptance, не processing/Ready/native CAS. Details/журнал/общий command fence и limits —
development-dialog.md. Default старого host/provider явно NotSupported, не legacy fallback;
manifest1.3.5/runtimeMode/exports/dependencies и installed status от этого не меняются.
Root scope принадлежит private scope ровно один раз: alias
не dispose-ит возвращённый root service. Callback read-only run остаётся awaited
в управляемом запросе/worker; не сохраняйте callback после завершения run.
Configuration — скопированные строки на поколение, не mutable root IConfiguration.
Нет произвольного root-provider fallback.

`IGitWorktreeIdentityReader` добавлен в явные imports в ITR-065: fresh linked-worktree
root/common/registration/HEAD/branch без status/diff/fetch и без cached approval.
Он не проверяет dirty/conflicts и не выдаёт разрешение на исполнение. Consumer
сохраняет project/settings/path/runtime guards; старый host этот import не обещает.
После compatible host update engine1.2.7 использует его вместо полного Git-status;
обновление engine выполняется отдельно штатным scoped publisher.

Подготовка source ITR-030 unified-service-management-launch добавляет явный import
`IGitWorktreeMembershipReader`: общий read-only snapshot регистраций с проверкой
двусторонних Git metadata pointers, без status/diff/fetch и без full HEAD/branch
identity. Один singleton ограничивает совместную нагрузку до1активного/16ожидающих
repository reads; одинаковые выполняющиеся чтения объединяются, готовые не кэшируются.
Consumer сохраняет ownership/disabled/freshness и полные управляющие guards; отсутствие
capability не разрешает shell/provider fallback. Старый host этот import не обещает.
Контракт поставляется мастерской в paginated owner_rules до правок и при восстановлении;
это не новый native agent tool, разрешение на запуск или расширение offline verifier.
Проверки/публикация отражаются отдельно в ITR-030, не следуют из декларации SDK.

Замена импортов и неподдержанный экспорт
ModuleContracts сервисов запрещены host-проверкой. ITR-015 добавляет минимальный
явный export `"exports": ["assignment-guard"]`: одна обычная scoped регистрация
IPluginAssignmentGuard в private DI. Startup/non-array/null/повторные/unknown exports
не поддержаны; actual PluginId и стабильный непустой Contract до64КиБ проверяются
до запуска workers и при каждом вызове. В root только host-owned scoped proxy/ID/строка
Contract. Lease держит private generation/scope через await и disposal; drain не
принимает новые вызовы. Host повторно проверяет ownership/effective enablement и
зависимости, исходный plugin exception/stack/instance наружу не возвращается.
JSON context копируется перед передачей guard, чтобы плагин не мог добавить private
значение в удерживаемый вызывающим объект. Scoped proxy закрепляет Contract, а не
поколение: при смене текста отказывает старому предложению, свежий scope получает
новый текст. Не удерживайте plugin tasks/объекты вне управляемого вызова.

ITR-017 добавляет application-launch-engine с singleton private registration,
host proxy/скопированными bool metadata и process-handle lease до disposal/probe completion.
Живой процесс удерживает generation и блокирует reload, не уничтожается ради проверки.
Исходные plugin exceptions не переходят наружу; disposed wrapper очищает private
references. Незавершённый probe блокирует disposal/выгрузку. Input arrays/environment
копируются, чтобы engine handle не удерживал объекты вызывающего плагина.
`development-chat-feature` разрешает одну singleton private marker регистрацию:
в root только host-owned marker, реальные потребители используют project/runtime
availability, а не presence как доказательство загрузки. ITR-022 добавляет
`application-launch-provider`: одна ordinary private регистрация и собственный
`application-launch-engine` export либо declared dependency на доступный пакет с
этой capability (не обязательный literal ID); identity до workers/каждый Start, guarded root registry с host
proxy, returned handle держит provider и engine leases. Private collections/ошибки
не переходят за lifecycle. Проверка/production-публикация ITR-022 отдельные, source
поддержка не означает миграцию canonical project provider. Наличие export-инфраструктуры
не мигрирует существующие пакеты и не снимает ограничений их imports/HTTP/JSON.
Изменение списка exports не поддерживается scoped maintenance: root registrations
создаются до построения host DI, нужна полная выкладка. Publication/evidence — ITR-015.

Отсутствующий в allowlist контракт не предоставляется через generic fallback.
Sessions.Transport/native SDK/DB/CLI, собственный SessionManagement и локальный
Inbox запрещены. AInbox остаётся внешним HTTP-сервисом. Workers проверяют
scope/settings/availability до новой работы; неучтённые задачи и внешние ссылки на
plugin instances несовместимы с управляемым lifecycle. Это доверенный код, не sandbox.

## HTTP/JSON и collection

Используйте явный FromServices для private-сервисов, shared primitives или
HttpContext вместо plugin-owned enum/DTO inference в minimal API. JSON input/output
должен использовать plugin-owned JsonTypeInfo/generated metadata либо штатный
Utf8JsonWriter, не reflection serializer host. Возвращайте IResult, например
`Results.Json(value, PluginJsonContext.Default.MyResponse)`, не голый plugin DTO.
Не пишите универсальный serializer и не переносите все типы в host.

Эти правила не доказывают отсутствие всех ссылок. Host дополнительно проверяет
collection по resurrection-tracking WeakReference после выхода completion frames.
Если старый ALC жив, publisher callback не вызывается, новый код не стартует и
поколения не накапливаются. Blocked объясняет необходимость проверки совместимости
и штатного restart. Private framework caches не очищаются reflection-мутацией.

## Maintenance boundary

IsolatedPluginRuntime.ReloadAsync — только trusted host-owned in-process seam,
не ModuleContracts, не tool модели/плагина и не HTTP endpoint. Owned fixture может
проверить drain/stop/unload → host callback → новый manifest/start в PluginCatalog.
После остановки ошибка не делает rollback/повтор автоматически. Нужны более новая
версия того же ID/ABI/assembly, прежние dependencies/UI contributions/ownership/disabled.
Пакет с dependants пока требует полного обновления.

Внешний scoped publisher ещё должен обеспечить immutable inventory/SHA, сохранность
данных/original package, durable journal/recovery и admission очередей. До этого
не открывать файловый/reload endpoint и не заменять DLL вручную из wrapper.
Обычные команды установки/обновления прежние. Новый пользовательский UI/workflow
не объявлен готовым; нельзя незаметно переопределить customElements и потерять drafts.

Первый внутренний filesystem primitive scoped publisher проверен отдельно:
`tests/ScopedPluginTransactionSmoke/README.md` (immutable code snapshots, данные
после quiesce, durable phase intents и recovery до исполнения). Он пока не
предоставляет внешней команды. ITR-011 подключает его к internal transactional reload:
durable ExecutionPossible записывается **до** загрузки/constructor/ConfigureServices
новой DLL, Completed — после подтверждённого Running. Ошибка не запускает rollback.

До загрузки любых DLL PluginCatalog проверяет незавершённые журналы в host-owned
store, в соседнем с каталогом приложения `.todograph-plugin-updates/<catalog-SHA256>`
на том же volume, вне заменяемых DLL/пакетов. Pending/corrupt/missing journal
блокирует только указанный ID, в том числе при отсутствующем установленном каталоге;
остальные пакеты продолжают запуск. Каталог ошибок содержит
`code=PluginUpdateRecoveryRequired`, operationId и адрес journal. Подмена ID/установки
или неизвестная фаза не считается успешным/пустым журналом. Недоступный общий корень
store, когда невозможно установить область затронутых операций, не игнорируется.

До публикации Preparing/Prepared допускают адресный Abandon; после неё и до
ExecutionPossible — подтверждённый fingerprints Restore. Нужен штатный host/updater
путь восстановления, не удаление journal/backup и не повтор update под новым ID.
После ExecutionPossible file-only rollback не разрешён. Completed/Restored/Abandoned
позволяют обычный startup; новый незавершённый journal того же ID снова блокирует его.
Прежний trusted callback seam не обходит pending transaction. ITR-012 предоставляет
адресный CLI поверх этих внутренних primitives, с host-owned lock lifetime и защищённым
named pipe, не выдаёт их напрямую модели/плагину. Нельзя вручную использовать helper
для замены работающего пакета; внешний путь и его ограничения — отдельный контракт.

Результаты актуальной runtime/startup проверки и публикации — ITR-011; наличие этого
описания не заменяет PASS. Изменение compiler/verifier-границы мастерской в ITR-029/030
описано ниже; оно не даёт разрешения установить/активировать source-пакет.

## Мастерская и проверка

approvedContext.pluginAutonomy объясняет marker, imports и ограничения до работы;
continuation повторяет pinned guide, старые guard/intents не переписываются.
create_plugin создаёт пустой source manifest, не исполняемый backend. При добавлении
backend явно укажите isolated-v1; существующие source/intents не конвертируются молча.
В ITR-029 согласована минимальная граница: fixed System.Text.Json generator из
framework reference pack .NET10 и actual private PluginCatalog внутри прежнего
unprivileged/offline/read-only Docker. ITR-030 проверяет private DI/routes/workers,
declared GET assertions и6collections. Host runtime DLL подключается только trusted
harness, не compiler references плагина. Author-provided Analyzer/AdditionalFiles/
config запрещены; MSBuild/NuGet/source scripts не исполняются.
Dependencies/exports без выделенной capability fixture остаются compile-only
Partial/Blocked. Это не доказательство native Jobs/live process leases или business
E2E; отсутствие fixture не снимается согласием в AInbox. Единственный project context
generic fixture:11111111-1111-1111-1111-111111111111 и scratch `/tmp/workshop-project`.
Не снимать нужный lifecycle/зависимость ради PASS. Результаты/публикация — ITR-030;
удаление backend startup loader и старого startup-only harness проверяется в ITR-031.

Выделенная fixture ITR-043 `assignment-guard-v1` покрывает только единственный
`assignment-guard` без dependencies: настоящий scoped host proxy, declared
Allowed/Rejected обеих фаз, host scope/disabled/misaddress и6collections с живыми
host proxy/tasks/errors в том же offline Docker. JSON cases не добавляют execution
прав и не заполняют произвольное business storage. Native/rebase/session/business
E2E и остальные exports/dependencies этим не покрываются. Формат — `plugin-workshop.md`,
проверка/публикация — отдельная запись ITR-043.

Проверка без установки fixture в пользовательский TodoGraph:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/IsolatedPluginRuntimeSmoke/run.ps1'
```
