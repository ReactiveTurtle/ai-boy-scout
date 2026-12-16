# Общий плагин запуска приложений

Статус: **первый backend-срез**, не завершённый перенос существующего запуска.
Согласованное разделение: общий `application-launch` и проектный пакет ServiceManagement,
который будет владеть его скриптами, составом и правилами. Мастерская ИИ-разработки —
отдельный следующий этап. Общий принцип: [разработка плагинов и самоулучшение](plugin-development-and-self-improvement.md).

## Адресная сверка прежнего запуска — ITR-051–054

Этот срез не возобновляет исторические unaddressed `/decision`/`/recovery`
workflow ниже. Recovery host установлен; исправление истории прежней панели
`application-launch1.3.7` установлено штатно и проверено в работающем Chrome;
ServiceManagement owner остаётся `1.0.7.2`, command-only cutover ещё не выполнен.
Четыре исходных claims завершены в ITR-053 после явного адресного решения пользователя
и повторной проверки owner evidence. UUID/история сохранены, native Start/Stop/build
не исполнялись. Live Check/reply требуют доступного AInbox и адресного решения
человека, не имитируются fixture. Recovery относится
только к исходной незавершённой попытке **прежнего runtime**. Она не исполняет Stop,
не присваивает PID/handle, не повторяет запуск и не является проверкой всех внешних эффектов.

- `GET /api/projects/{projectId}/worktree/application/recovery?directory=...` читает
  оригинальные operationId/revision/component и assessment; он ничего не сверяет автоматически.
- Отдельно запрошенная диагностика: сохранить UUID requestId, затем один
  `POST .../recovery/{operationId}/check` с `{requestId,expectedRevision}` из GET.
  Потеря ответа разрешает только адресный GET, не новый UUID/replay.
- Host вызывает исходного владельца: прежний managed `CheckRecoveryAsync` либо
  единственный объявленный read-only public GET с response contract
  `application-launch-recovery-v1`. Command-only request содержит исходные
  `directory,ownerId,profileVersion,component`; ответ повторяет точный адрес и
  `canClose,fingerprint,summary`. Discovery не даёт разрешения закрывать журнал.
- AInbox владеет адресным решением; host сохраняет стабильный draft и показывает
  его содержание до доставки. Локальный `POST .../{operationId}/reply` с
  `{decisionId,expectedRevision,optionId}` отвечает тому же AInbox request, не создаёт
  локальную копию consent. Агент не выбирает `close` за человека: передача возможна
  только по явному решению пользователя для точно названного обращения.
- Close разрешён только после свежей сверки тех же owner/version/binding/root/
  evidence и CAS исходной строки. UUID/IntentJson/RuntimeId/Error сохраняются;
  recovery metadata — в этой же строке. Current-owned/build-action/missing evidence
  не превращаются в stopped. Defer/cancel сохраняют исходную блокировку.
- Shared host API/worker: один active, ноль waiting. Project legacy reader отдельно
  ограничивает process/Docker reads. Нет второго native registry или shell fallback.

UI остаётся в существующем popover владельца: временный generic `application-launch`
показывает старый журнал без смены managed engine; project UI не зависит от него
после retirement. Наличие recovery не разрешает устанавливать command-only owner
до quiescence. Первый host deployment также требует проверенного запрета новых
legacy starts; обычный restart не является процедурой очистки.
Сохраняемый proof/Chrome runner и ограничения —
[LaunchProviderRuntimeSmoke](../tests/LaunchProviderRuntimeSmoke/README.md).
Installed GET-only proof: `artifacts/recovery-installed-8a3c91-r3/result.json`,
финальные screenshots рядом. На реальном полном окне исправлены initial-null
assessment guard и вертикальный `Floating UI shift(crossAxis:true)`; нет уменьшения
текста/числового viewport/перезапуска host ради UI. Полный own recovery API/AInbox
fixture с этим bundle: `artifacts/addressed-launch-recovery/8273ea363efd455f8602d71c52797753`.
UI1.3.6/1.3.7 также читает историю при явном открытии панели без Unknown/browser intents,
чтобы завершённые сверки оставались видны после reload. Фоновые чтения закрытых
панелей не добавлены, новые команды и общие контракты отсутствуют. Regression
перезагружает actual bundle с собственным host/SQLite/AInbox HTTP fixture и проверяет
сохранённый Completed DecisionId без дополнительных POST.
В1.3.7 завершённая история отображается и для недоступной папки; это не снимает
ограничения Start и не считает отсутствие папки подтверждением остановки ресурсов.
Installed GET-only proof всех четырёх завершённых обращений:
`artifacts/live-recovery-itr054-installed-r2/result.json`, скриншоты рядом.

## Подготовка пакета без установки

### Независимые компоненты — исходный срез ITR-038–040

Это описание нового **source-контракта**, не утверждение о его установке в рабочем
TodoGraph или готовности независимого nginx/скриптов ServiceManagement.
Текущее состояние проверки — `.agent-work/tasks/service-management-launch-plugin/`.

- `ApplicationProfile.IndependentComponents=true` — явный opt-in. В `startComponents`
  перечисляются компоненты и зависимости, каждому нужен ровно один одноимённый
  service script; циклы/неполные mappings отклоняются. Старые профили и fingerprint
  без этого поля сохраняются. Whole Start/preset не запускают новый профиль неявно.
- `IApplicationLaunchProvider.SupportsIndependentComponents` по умолчанию false.
  Optional `ApplicationServiceLaunchRequest.ComponentName` не меняет positional ABI.
  Host повторно проверяет поддержку до callback; request содержит ровно один сервис
  и `SelectedComponents=[ComponentName]`, не раскрытый состав зависимостей.
- Прежний host registry/SDK handles остаются единственными владельцами процессов.
  Журнал `application_launch_attempts.ComponentKey` разделяет команды компонентов;
  пустой ключ — прежний единый запуск. Нет прямого fallback к shell/SDK/БД.
- Чтение: `GET /api/projects/{projectId}/worktree/application?directory=...`.
  При `independentComponents=true` каждая `services[]` содержит `canStart/canStop`,
  причины отказа, `instanceId`, `lastOperationId` и optional addressed `decision`.
  GET не создаёт task/workspace/process. Поддержанный явный Start enroll-ит прежний
  RepositoryWorkspace, не фиктивную задачу.
- `POST .../worktree/application/components/start`:
  `{directory,component,operationId,expectedProfileVersion,expectedBindingRevision}`.
  UUID сохраняется **до** POST. Потеря ответа — чтение исходной квитанции
  `GET .../components/operations/{operationId}?directory=...`, не новый UUID/POST.
- `POST .../components/stop`: `{directory,component,expectedInstanceId}`.
  Останавливается только указанное поколение; stale Stop не затрагивает замену.
  Прежний `.../worktree/application/stop` остаётся **явной общей остановкой**.
- Unknown/restart не восстанавливают ownership по PID и не разрешают повтор.
  Решение показывается у своего компонента и адресуется существующему AInbox API
  по exact attempt/project/worktree/phase. Текстовый ответ ничего не запускает,
  не меняет binding и не снимает Unknown.
- `TG_APPLICATION_PROGRESS={version:1,phase,state,message,at}` — ограниченная
  информационная stdout-проекция. `state=working|ready|failed`, время ISO8601.
  UI показывает шаг без раскрытия лога; «скрипт сообщил о готовности» не означает
  host HTTP/E2E-проверку. Ошибка/завершение перекрывают старый ready.

### Время запуска — исходный срез ITR-068

`services[].startedAt` — сохранённое серверное начало исходной journal attempt,
не время открытия страницы или получения handle. Для отдельного action аналогично
`operation.startedAt`; `operation.completedAt` присутствует только у подтверждённого
terminal result (Succeeded/Failed/Cancelled), не у Unknown/Waiting. Поля read-only,
не меняют admission/permissions и не добавляют таблицу/endpoint.
UI показывает общий отсчёт и доступные этапы из валидного progress stdout; окончание
запуска по ready/failed помечается как сообщение скрипта, не host/E2E evidence.
Буфер не гарантирует полную историю: отсутствующие измерения не восстанавливаются
из UpdatedAt. Секундный tick не отправляет GET, не меняет последнее успешное чтение;
при read error или неопределённом исходе показывается время на момент чтения.
Статус проверки/установки — ITR-068, source-контракт не объявляет публикацию.

Нужны явное поручение на запуск, действующие installed scope/enablement/binding и
проверенный independent-профиль. Реальный пользовательский единый экземпляр не
мигрирует/не останавливается автоматически. Сборка/тестирование не устанавливают пакет.

Исходники: `src/Plugins/Optional/ApplicationLaunch`. Сборка:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-id>' -Command 'dotnet publish src/Plugins/Optional/ApplicationLaunch/ApplicationLaunch.Plugin.csproj -c Release -o artifacts/application-launch-package'
```

Каталог `Optional` намеренно не входит в автоматический bundled publish: обычное
обновление TodoGraph не устанавливает новый пакет. Установка/активация требует
отдельного явного решения. Не копируйте DLL в работающий host; используйте
[штатный механизм установки](todograph-plugins.md).

SDK — `ModuleContracts.Applications`; DLL ссылается только на SDK и shared
техническую `Common.Processes`, не на реализации TodoGraph/GitWorkspaces/SessionManagement.
Win32 Job и TCP enumeration перенесены в `Common.Processes` из прежней реализации,
без второй копии native кода. Прежний core временно использует ту же техническую
сборку; его UI/API ещё не переключены на plugin engine. Наличие новой DLL не
означает завершённой миграции или ограничения старого запуска этим пакетом.

## Контракт backend

`IApplicationLaunchEngine.StartAsync(ApplicationProcessRequest, token)` возвращает
`IManagedApplicationProcess`. Вызывающий обязан иметь отдельное поручение на запуск;
сам профиль или наличие движка не являются разрешением. В этом срезе нет нового
HTTP start endpoint или инструмента для агента.

Запрос содержит projectId, ownerId, точный worktree, относительную рабочую папку,
относительный `.ps1` в `.todograph/launch` проекта, до16TCP-портов и окружение.
OwnerId — идентификатор runtime владельца, не автоматическое создание/восстановление
задачи. Движок получает repository из host `IPluginProjectContext`, проверяет реальное
членство worktree через `IGitWorktreeIdentityReader` без status/diff/fetch, scope/настройку своего пакета
и запрет reparse points/выхода из разрешённых папок. Main checkout допустим общему
движку как зарегистрированный worktree; запреты конкретного сценария остаются у
проектного плагина/host адаптера и не должны подменять адрес запуска.

Передаются authoritative `TODOGRAPH_PROJECT_ID`, `TODOGRAPH_TASK_ID` (owner key для
совместимости существующих скриптов) и `TODOGRAPH_TASK_WORKTREE`. Значения окружения
от вызывающего не могут их подменить. Проверка scope/disable запрещает новый старт,
но уже выданный handle сохраняет остановку/очистку своего Job. Trusted in-process
код не изолирован этим интерфейсом и может обойти его через права ОС: это не sandbox.

Каждый успешный вызов StartAsync создаёт отдельный Job. Идемпотентность запуска
состава/профиля и durable admission не добавлены этим низкоуровневым контрактом:
будущий host/project адаптер обязан сохранять прежние guards и не повторять
неопределённый вызов автоматически. Не использовать backend как второй независимый
launcher поверх уже работающего управляемого экземпляра.

## Наблюдение и HTTP

### Скрипт установленного пакета — SDK1.1.0 (ITR-027)

Новый отдельный `StartPackageScriptAsync(pluginId, ApplicationProcessRequest, token)`
переиспользует этот же engine/Job/handle. `ScriptPath` относится к фактическому
**установленному и загруженному** пакету, не `.todograph/launch` или source-папке.
`SupportsPackageScripts` — предварительная проверка поддержки реализации; default
старых engines — false/NotSupported без legacy fallback. Host `IPluginPackageScripts`
сверяет effective project scope/enablement/dependencies и plain relative `.ps1`.
Engine проверяет свою доступность и Git/worktree/working-directory. При отсутствии
host resolver нужен штатный update, не самостоятельный shell/копирование скрипта.

Точная сигнатура, пример и поведение при недоступности —
[package-script-sdk](todograph-plugins.md#управляемый-скрипт-установленного-пакета-package-script-sdk).
Потребитель обязан объявить dependency `application-launch`, иметь explicit user admission
и освобождать handle при всех исходах. После получения handle cancellation самого workflow
требует Stop/Dispose; token Start контролирует admission, не скрытый lifecycle worker.
Новые старты запрещены после отключения, cleanup своего Job по-прежнему доступен.

Это техническая capability для самостоятельного project-плагина проверки, не новый
application-launch профиль/экран и не право мастерской исполнять source snapshot.
Сам Verify, этапы/прогресс/настройки/UI остаются в проектном плагине.
SDK/host update и установка optional engine1.1.0 — разные lifecycle-действия.
Первоначально в рабочем `/api/plugins` 25.11.2026 engine отсутствовал: установка не
следовала автоматически из разрешения разработать SDK. Последующее отдельное
согласование и фактическая публикация — ниже и в ITR-027. Реальный Verify не запускался.

После native package-script PASS пользователь отдельно разрешил установку1.1.0
только в контексте ServiceManagement; это не делает проектный Verify готовым и
не разрешает реальный запуск проверки. Полная выкладка/installed evidence фиксируются
в `.agent-work/tasks/plugin-workshop/ITR-027-managed-installed-package-script.md`.

Итог ITR-027: host SDK и engine1.1.0 опубликованы/установлены штатно **только для
ServiceManagement**. GET-only installed proof `artifacts/application-launch-plugin/installed-1795615594719/`
подтвердил approved hashes/owner metadata/capability и HTTP403 для другого проекта.
Native package-script lifecycle proof — `artifacts/application-launch-plugin/32ab5ad8eb7c4830a9811d6047bcb8c3/`;
реальный Verify не запускался. Solution build/296tests и профильные проверки PASS;
общая architecture-проверка не прошла BSR-000433, продолжение профильной выкладки
пользователь согласовал отдельно. Чужой source-плагин/guard ради публикации не менялись.

- `Read()` возвращает точные project/owner/instance/worktree, PID/descendants,
  exit code, ограниченный вывод и состояние объявленных TCP-портов.
- Отдельный `CheckHttpAsync` выполняет bounded unauthenticated GET только на
  `127.0.0.1` и только для объявленного порта, все владельцы которого принадлежат
  этому Job. Владение проверяется до/после запроса; redirects/cookies/proxy выключены.
- `Passed` — совпадение настроенного HTTP-статуса в момент наблюдения, не E2E и
  не человеческая приёмка. `Unconfirmed`, `Unavailable`, `TimedOut`, `Failed`,
  `Superseded` не означают готовности.
- `Stop()` завершает свой Job; Dispose и shutdown host закрывают его handle
  (`KILL_ON_JOB_CLOSE`). Даже detached descendants принадлежат тому же Job.
  Бесшовный перенос живых jobs через restart не поддерживается.

## Проверка и следующие срезы

[ApplicationLaunchPluginSmoke](../tests/ApplicationLaunchPluginSmoke/README.md)
загружает published DLL, не compile-time implementation, и запускает только
изолированные Git/worktree/процессы. Реальный ServiceManagement и его профили
не затрагиваются. Backend/native smoke,296solution tests, architecture, прежний
TaskApplicationSmoke и StageAutomationSmoke прошли. Shared-сборка опубликована
штатным update; read-only installed проверка подтвердила DLL identity, прежние
task application статусы, UI/API и неизменность настроек. Новый optional пакет
при этом **не установлен**. Evidence ITR-006:
`artifacts/application-launch-plugin/1dbb26537c3e4c668d670830539df765/`.

Дополнительный старый AgentApplicationLaunchSmoke не прошёл из-за parser label
`Start:` вместо действующего `Start (legacy profile):` (BSR-000391); его полный
agent-wire PASS не заявляется. Исправление этого отдельного теста не входило в срез.

Предстоят проектный пакет ServiceManagement, сохранение текущих presets/checks,
переключение существующих UI/API и фактически передаваемых агентских инструкций,
проверка отсутствия legacy bypass и отдельное явное подключение доверенных пакетов.

## Сохраняемый выбор провайдера (внутренний backend-срез)

По отдельному выбору пользователя привязка проекта к plugin ID хранится в основной
SQLite host (`project_application_launch_bindings`), независимо от установки и
enable/disable пакета. Профиль/скрипты остаются в `.todograph/launch`, presets/checks —
в прежней таблице панели. Миграция не назначает провайдер существующим проектам.

`ApplicationLaunchBindings.Read` читает authoritative запись; неправильное значение
или ошибка БД не считаются отсутствием binding. Внутренняя операция
`TaskApplicationRuntime.BindLaunchProvider` требует остановленных экземпляров проекта,
актуальной revision и установленного пакета допустимой project ownership. CAS не
переписывает более новую запись. Операции снять binding/автоматически вернуться к
legacy нет. Это не разрешение редактировать таблицу вручную.

Сам `TaskApplicationRuntime.Start` проверяет binding до idempotency, записи/миграции
profile и создания процесса, поэтому старые task/preset/handle входы не обходят выбор.
Статус не объявляет legacy-запуск доступным; stop/наблюдение принадлежащих host Jobs
не зависят от наличия DLL. Полный host обязательно подключает хранилище через DI;
прежние file-only тестовые runtime без authoritative DB сохраняют отдельный fixture
режим, а не являются поддерживаемым альтернативным host для привязанных проектов.

До следующего provider bridge такой binding означает **запрет старого запуска**, не
реализованное выполнение новым пакетом. Продукт не публикует выбор в UI/API и не
создаёт bindings автоматически. Не предлагать агентам внутреннюю операцию как новый
инструмент и не назначать реальному проекту plugin ID ради проверки. Будущий выбор
должен появиться в существующем блоке действий/запуска настроек проекта, с понятным
статусом и причиной недоступности. Сохранение выбора не запускает приложение.

Проверка среза: [LaunchProviderBindingSmoke](../tests/LaunchProviderBindingSmoke/README.md).
Manifest-only fixtures не доказывают исполнение цепочки двух DLL или готовность UI.

ITR-008 прошла isolated SQLite/native/HTTP, fresh/historical migration, прежние
runtime/StageAutomation,296tests и architecture проверки. Штатный update выполнен;
installed API/Infrastructure/Host/SDK/shared DLL identity, прежние project profile
version/task statuses и read-only Chrome settings проверены без изменения предпочтений.
Evidence: `artifacts/launch-provider-binding/1f9245e36aec40cb91a5f7726ad9dfb3/` и
`artifacts/launch-provider-binding/installed/`. Реальные проекты не получили binding,
optional engine не установлен; provider bridge и selector остаются будущим срезом.

## Контракт проектного провайдера (ITR-009)

В SDK добавлены отдельные `IApplicationLaunchProvider` и
`ApplicationServiceLaunchRequest`, без изменения существующих engine/handle и ABI v1.
Пакет регистрирует `IApplicationLaunchProvider` в DI и сообщает свой manifest plugin ID
через `PluginId`; обязательная зависимость — `application-launch`. Проектная политика
и исходники провайдера принадлежат проекту, общий engine — TodoGraph. Не ссылаться на
TodoGraph.Module/Domain/Infrastructure и другие реализации из проектной DLL.

`StartAsync(request, token)` запускает **один** сохранённый сервис через общий engine
и возвращает прежний `IManagedApplicationProcess`. Не создавать второй profile store,
instance registry или HTTP startup API ради этого callback. Host владеет multi-service
admission, idempotency состава/preset, pinned версиями и cleanup частично начатого
запуска; snapshot/callback не заменяют эти проверки.

Request содержит:

- `projectId`, `ownerId`, `ownerLabel`, `worktreePath`: точный host-контекст и подпись
  для проектного скрипта. OwnerId не является разрешением или запросом создать задачу;
- `profileVersion`, `serviceName`, относительные `directory`, `scriptPath`: происхождение
  и конкретная service entry уже сохранённого профиля, не произвольный shell command;
- read-only `ports`: только объявленные порты данного сервиса (пустой список допустим,
  не означает готовности динамических/Docker endpoint);
- read-only `selectedComponents`: canonical названия в порядке существующего профиля,
  с проверенными явно выбранными зависимостями; null — прежний полный legacy-состав.
  Пакет может применить более узкую проектную политику, не расширять согласованный состав.

`ApplicationLaunchProviderRequests.Capture` — чистый host adapter существующего
ApplicationProfile, а не ещё одно хранилище/launcher. Он проверяет task ownership/
archive, absolute worktree/main exclusion, существующие profile/directory/script
guards, expected profile version и canonical composition. Массивы копируются в
read-only коллекции. Сохранение/генерация скриптов не выполняются; legacy entry без
project ScriptPath требует предварительной штатной подготовки. Полные команды,
содержимое вспомогательных файлов, EF/domain graph и metadata presets/checks в SDK
не передаются. Их host-владение и исходное хранение не меняются.

Capture **не доказывает** Git membership, актуальность после чтения или разрешение
выполнения. Общий engine заново проверяет Git/worktree/path и свою доступность.
Будущий host dispatcher обязан независимо проверить сохранённый binding, installed
scope, effective enablement провайдера/зависимостей и admission перед callback;
проверка только внутри добровольного кода пакета недостаточна. Неизвестный/дублирующийся
provider, отсутствующая/выключенная DLL и stale данные — отказ без legacy fallback.
Произвольные trusted DLL не изолированы этим контрактом: это не sandbox.

В ITR-009 adapter ещё **не включён** в `TaskApplicationRuntime.Start`, selector/API
выбора не добавлен и bindings реальных проектов не меняются. Task agents не получают
новых URL/tools/прав. До готового dispatcher и UI не предлагать этот SDK как новый
пользовательский способ запуска. После подключения провайдера возвращённый handle
остаётся остановимым/очищаемым независимо от последующей доступности DLL.

Операционная проверка контракта:
[LaunchProviderContractSmoke](../tests/LaunchProviderContractSmoke/README.md). Она
загружает настоящий общий engine и отдельную тестовую DLL; это не пакет
ServiceManagement, не законченная migration, не UI/E2E настоящего стенда.

Контракт проверен на двух published DLL и настоящем Git/native/owned HTTP; binding
regression,296tests и architecture прошли. Shared SDK опубликован штатным update;
installed identity/API/Chrome подтвердили прежние profile/task состояния без writes.
Итог: `artifacts/launch-provider-contract/9f0696fcc16445f08334d2bdb6f99fc1/` с `installed/`.
Первый installed запуск получил ECONNREFUSED; итоговый read-only сценарий прошёл после
ожидания updater под обеими lifecycle → build/test locks, без нового restart. Для
повторения используйте `invoke-update.ps1 -SessionId <свой-id> -Command 'node
tests/LaunchProviderBindingSmoke/installed.mjs'`: wrapper здесь только удерживает
блокировки, не обновляет приложение. Source/project provider и реальное переключение
по-прежнему не объявляются готовыми этим контрактным срезом.

## Проектный пакет ServiceManagement (ITR-010, ещё без подключения)

Настоящий `service-management-launch` подготовлен в репозитории ServiceManagement:
`.todograph/plugins/service-management-launch/`. Его manifest/исходники, правила
составов, verification-cases.json, build/verify scripts и README принадлежат проекту,
не TodoGraph. Общий test harness принимает package/scenario явными путями и не
содержит ServiceManagement-specific runtime исключений. Пакет — отдельный tool project
вне solution/релиза бизнес-сервиса, с унаследованными анализаторами и NuGet lock settings.

Он реализует принятый `IApplicationLaunchProvider`, вызывает общий engine и использует
сохранённый host snapshot, без второго profile store/registry и собственного start API.
Проектные правила/ограничения и точные команды — в его README. SDK задаётся явным build
параметром, абсолютные пути/проектный GUID не зашиты. Поддерживаемое подключение —
проектная установка с явным projectId; author metadata в исходники не добавляется.

Normal/locked restore, Debug publish, analyzer/whitespace, две DLL и native/owned HTTP
проверки прошли. Пять принятых составов/пять отклонённых selections, directory/main,
scope/disable/dependency/cleanup проверены на **собственном безопасном coordinator**,
а не на API/consumers ServiceManagement. Широкая SM C# проверка прошла: 122 проекта,
46 build roots, 5 196 тестов, включая 186 architecture; у 6 тестовых сборок нет тестов,
в существующем коде есть warnings. Integration service tests с PostgreSQL/RabbitMQ
не запускались для этого внешнего tool-only изменения. 12 существующих launch-файлов
сохранили хеши.

Prepared package: `artifacts/service-management-launch-package/`. Evidence:
`artifacts/launch-provider-contract/c6657fc3f84149c89b0dc6242b7e3b26/`.
Пакет **не установлен**, binding реальному проекту не назначен, основной TodoGraph
этим срезом не обновлялся. Host dispatcher/обязательные guards, UI выбора и реальное
переключение ещё не реализованы; готовность всего переноса запуска не заявляется.

## Host-consumer boundary (ITR-012)

`IApplicationLaunchProviders` в `ModuleContracts.Applications` — отдельная host-owned
capability между TodoGraph и загрузчиком. Реализация находится только в Plugins.Host;
TodoGraph не ссылается на host implementation. Старые `IApplicationLaunchProvider`,
engine/managed-process SDK и ABI v1 не изменены.

- `ReadAsync(projectId, token)` возвращает `ApplicationLaunchProviderInfo`:
  `pluginId/name/version/enabled/reason`. Это только реальные регистрации provider
  загруженных пакетов допустимой принадлежности, **не все плагины**. Чтение не запускает
  callback, но DI activation/PluginId выполняются как доверенный код. Выключенная для
  проекта capability видна с причиной; незагруженная/отсутствующая DLL не объявляется
  провайдером. Отсутствие выбранного ID не разрешает очистить binding или fallback.
- `StartAsync(pluginId, savedServiceRequest, token)` разрешает ровно регистрацию
  выбранного пакета. Host связывает DI descriptor с конкретным ConfigureServices,
  требует одну ordinary/unkeyed `IApplicationLaunchProvider` registration, совпадение
  PluginId с manifest ID и обязательную declaration `application-launch`.
  Scope/effective enablement всех транзитивных зависимостей проверяются независимо
  от добровольных проверок DLL и повторно после activation непосредственно перед
  callback. Отказ/отмена/ошибка чтения настроек не вызывают legacy и не повторяют callback.

Автор регистрирует capability прежним `services.AddSingleton<IApplicationLaunchProvider,
Provider>()` либо scoped/transient/factory/instance registration. Для адресного разрешения
host использует штатный keyed DI внутри; author keyed registrations в этом контракте
не поддерживаются. Старое unkeyed разрешение остаётся forwarding capability, без
двойного disposal underlying provider. Invalid lifetime/PluginId/duplicate имеют явный
диагноз, не становятся разрешённым выбором. Это registration provenance, не sandbox.

Host сохраняет scope провайдера до Dispose возвращённого handle; Stop/Read/HTTP/cleanup
этого handle не зависят от последующего disable. Никакого второго instance registry
или автоматического повторного запуска здесь нет. Эффективное состояние — проверка
на границе нового callback, не транзакционная остановка уже допущенной работы при
последующем переключении настройки. Потребитель всё ещё обязан держать binding/profile/
preset/admission/idempotency fences и очищать ранее начатые services при частичном сбое.
Исключение callback не доказывает отсутствие побочного эффекта внутри доверенной DLL:
если handle не получен, неопределённый вызов нельзя автоматически повторять. Этот
контракт не создаёт durable admission/unknown-state journal вместо runtime.

На момент ITR-012 runtime ещё **не вызывал** этот consumer contract. Selector, binding API,
агентские инструменты и установка пакетов этим срезом не добавляются. Настоящий запуск
ServiceManagement не объявляется перенесённым. При недоступности нельзя обходить host
через прямое разрешение provider SDK, shell, БД или старый launcher.

Повторные проверки: [host dispatch fixture](../tests/LaunchProviderDispatchSmoke/README.md)
и [две DLL/native HTTP](../tests/LaunchProviderContractSmoke/README.md), включая явно
переданный пакет внешнего проекта. Этот пакет проверен изолированно, не установлен.

ITR-012: DLL fixture без voluntary guards PASS, generic и настоящий project package
native/owned HTTP через host PASS, solution build/296tests/binding/legacy runtime/
StageAutomation actual initial/continuation/architecture PASS. Временный Workshop
compile blocker BSR-000408 устранён независимо и проверен компиляцией. Shared host/SDK
штатно обновлены; installed identity/API/видимый Chrome и неизменность profiles,
panel/presets/checks/settings/пяти task statuses подтверждены без API writes.
Оба optional launch-пакета остались **неустановленными**; runtime bridge/selector и
реальный сценарий ServiceManagement по-прежнему не готовы. Evidence:
`artifacts/launch-provider-dispatch/2ed56e3d0f514076b7e473fd3b3355d6/`, включая `installed/`.

## Durable admission journal (ITR-014, internal backend)

После выбора пользователем SQLite admission в ITR-013 host получил
`ApplicationLaunchAttempts` и таблицу `application_launch_attempts`. На момент ITR-014 это
была **основа для следующего runtime bridge**, ещё не подключённая к публичному Start,
UI или агентским инструментам. Подключение в ITR-015 описано ниже; наличие таблицы само
по себе не означает готового пользовательского запуска через плагин.

Журнал сохраняет detached intent существующих `ApplicationServiceLaunchRequest`,
composition/preset origin, project/task/worktree/profile, выбранный plugin/binding revision,
идентичность runtime-владельца, CAS revision и прогресс получения handles. Он не хранит
живые handles/PID и не является вторым process registry, очередью запуска или разрешением.
SDK/HTTP-контракт не меняются. Используется существующий EF Core SQLite, без новой зависимости.

- SQLite unique filtered index допускает только одну активную попытку project/task;
  закрытые записи остаются историей. Разные задачи/проекты независимы.
- `ReserveAsync` сохраняет intent; `BeginDispatchAsync` обязан закоммитить `Dispatching`
  **до** возможного callback. Binding revision, членство задачи/архив и запрет main
  проверяются в транзакции reservation и перед каждым dispatch. Потребитель всё ещё
  обязан проверить актуальные profile/worktree/preset/permission и использовать guarded
  dispatcher с actual availability; journal не подменяет эти проверки.
- `RecordHandleAsync` — receipt после принятия точного handle в единственный runtime
  registry. Несколько services проходят `Dispatching → Starting → … → Managed`.
  Cleanup известных handles проходит `Closing → Completed`; reservation без callback
  можно закрыть как `Cancelled`. Нельзя считать `Dispatching` очищенным обычным Stop.
- `Unknown` удерживает admission и причину. Ни новый Start, ни cleanup известных handles,
  ни поздний receipt не превращают неопределённый callback в безопасное разрешение повтора.
- Новый runtime читает исходный snapshot/прогресс, но не получает ownership и не продолжает
  старый callback. `RequiresDecision` также истинен для любой незавершённой попытки прежнего
  runtime, даже если он завершился до сохранения `Unknown`. Jobs не восстанавливаются из БД.
- CAS/tenant/runtime fences обязательны. Ошибка commit/read, cancellation или повреждённый
  контекст не доказывают отсутствия эффекта и не разрешают повтор/fallback. Нет автоматического
  expiration/снятия admission по возрасту записи или отсутствию PID.

В этом internal срезе **нет** операции force retry/очистки Unknown, публикации ожидания или
обработки ответов AInbox. Перед подключением к пользовательскому Start следующая итерация
должна дать адресный recoverable workflow через AInbox с сохранением intent, состояния
доставки/ответа, отказом/отсрочкой/отменой и повторной проверкой разрешённого действия.
Нельзя использовать внутренний store как скрытый запуск, тупиковую кнопку или обход AInbox.
Новые агентские инструкции появятся вместе с доступным потребителю сценарием, не раньше.

Изолированная operational-проверка persisted state:
[LaunchAttemptJournalSmoke](../tests/LaunchAttemptJournalSmoke/README.md), включая
конкурирующие записи и завершение отдельного процесса после durable pre-callback marker.
Эта проверка не является proof native runtime Start/Status/Stop или настоящего ServiceManagement.

ITR-014: isolated SQLite/actual owner-process exit, fresh/upgrade migration drift,
legacy binding native/HTTP regression, solution296tests и module architecture PASS.
Штатный full update выполнен; installed read-only schema/migration/Module+Infrastructure
identity PASS, новая таблица пуста. Profiles/panels/preferences/task statuses сохранены
в сравненных before/after; независимый update session-manager0.1.0→0.2.0 объясняет только
3version metadata fields, исходный strict comparison не выдан за PASS. Canonical settings
Chrome wide/narrow PASS без API writes; старый common browser helper остановился на exact
status locator, BSR-000428 оставлен отдельным. Evidence: `artifacts/launch-attempt-journal/`,
подробности границ/результатов — `.agent-work/tasks/service-management-launch-plugin/ITR-014-persist-launch-attempt-journal.md`.
На момент ITR-014 launch provider к production runtime ещё **не был подключён**; эти проверки не означают
готового пользовательского запуска или разрешения установки optional пакетов.

## Runtime bridge (ITR-015, опубликован и принят)

Пользователь принял journal и переход к интеграции. Production task/handle Start,
preset Start и task Status/Stop теперь используют async методы одного
`TaskApplicationRuntime`: `StartApplicationAsync`, `GetApplicationAsync`,
`StopApplicationAsync`. Это не новый HTTP/SDK JSON-контракт. Старый синхронный Start
остаётся только legacy entrypoint и всё ещё отказывает при binding, не обходит dispatch.

Платформенная ответственность host — admission, immutable origin, профиль/binding,
единственный registry и cleanup. Она не передана добровольному plugin guard. В provider
по-прежнему только один saved-service request и engine SDK; проектные policy/исходники
остаются у проекта. Новых зависимостей, shell commands в SDK и второй конфигурации нет.

- Instance резервируется в том же registry до await; pending/unknown также держат
  admission. Повтор с тем же owner/profile/worktree/composition/preset наблюдает текущую
  попытку, другой snapshot отказывает. Monitor не удерживается через await callback.
- Перед каждым callback — актуальные binding/profile/task fences и durable Dispatching.
  Guarded host dispatcher ещё раз проверяет actual capability/scope/dependencies.
  Сначала принимается точный handle для cleanup, затем проверяется returned owner/worktree
  и фиксируется receipt. Неопределённый callback/commit не повторяется автоматически.
- Private Service работает с тем же native legacy Job либо SDK handle. Status, port-stop,
  ownership/readiness и shutdown читают этот же registry. Stop отменяет следующие callbacks,
  сохраняет claim до окончания текущего callback и очищает каждый полученный handle, даже
  если другой cleanup бросил исключение. Поздний handle не теряется при Stop/Dispose.
  Cancellation — кооперативная граница trusted in-process callback, не обещание принудительно
  прервать произвольный код DLL. До возврата callback claim остаётся; shutdown ограничен host
  cancellation deadline, а после restart незавершённость не превращается в разрешение повтора.
- Естественно завершившиеся известные handles закрываются через тот же journal cleanup.
  Graceful shutdown подтверждает известную очистку, но не переносит Jobs в новый процесс.
  Старые неизвестные attempts восстанавливаются как ожидание, не как живые PID.
- Profile/binding writes проверяют не только live memory, но и durable active admission,
  в том числе до первого чтения task status после restart.
- Если reservation INSERT отказывает до callback, host закрывает только local placeholder
  и возвращает ошибку хранилища (HTTP503), не оставляя phantom admission. Известный attempt
  не затирается null readback; потенциально committed reservation не удаляется и может быть
  восстановлена следующим чтением без callback replay.
- Canonical agent instructions до использования описывают pending/unknown/provider-only
  dispatch/cleanup/AInbox delivery; initial и continuation проверяются через real worker.

При недоступности provider/dependency либо Unknown host сохраняет исходный intent и
публикует через существующий `IInboxTextRequests` HTTP-путь AInbox неизменяемый адресный
вопрос. Адрес выводится из attempt ID и фазы, payload — только из сохранённого snapshot;
повторный status/restart не создаёт новый вопрос. `startDisabledReason` сообщает причину,
состояние обращения и доступный следующий шаг. Сбой/timeout публикации явно обозначается
как неподтверждённая отправка, не как доставленное ожидание.

Текстовый ответ не permission. Автоматическое применение текста/force-retry неизвестного
эффекта этим срезом **не поддерживается**: требуется отдельная проверка побочных эффектов
и согласованная операция восстановления; простое «да» её не заменяет. Известную reservation
без callback в текущем runtime можно явно отменить через Stop (с отменой адресного обращения)
и после устранения причины выбрать новый согласованный Start. Unknown обычным Stop не
освобождается; если все известные handles очищены, Stop не выдаётся за остановку неизвестных
внешних процессов. AInbox владеет хранением/доставкой/ответами, host не дублирует Inbox.

Selector/binding UI и установка optional launch-пакетов остаются отдельным срезом.
В production пакеты этой работой не устанавливаются и binding не назначается; реальный SM
не запускается. До полного пользовательского принятия нужен отдельно ограниченный сценарий.
Проверки и их ограничения: [LaunchProviderRuntimeSmoke](../tests/LaunchProviderRuntimeSmoke/README.md).

Финальная проверка ITR-015: isolated published-DLL/native HTTP10groups, journal/binding,
legacy runtime, actual initial/continuation prompts, module architecture и solution296tests
PASS. Исправленный host/UI штатно опубликован; installed read-only data/schema/Module+
Infrastructure identity и visible Chrome settings wide/narrow PASS. Сохранённые данные и
ownership неизменны, attempts=0, launch packages отсутствуют, API writes/browser errors=[].
Скриншоты wide/narrow просмотрены; это регрессия existing settings, **не** real bound Start.
Live AInbox/Telegram delivery и настоящий ServiceManagement этим proof не проверялись.
Evidence: `artifacts/launch-provider-runtime/installed-20261125-c7a46e/` и
`artifacts/launch-provider-runtime/3f34175117dd4c8eaaeea069e08ddb26/`.

## Выбор провайдера (ITR-016, реализация/проверка)

Пользователь принял ITR-015 и переход к настройкам. Host-owned карточка «Провайдер
запуска» в настройках проекта отображает подтверждённый маршрут и actual capability,
а не произвольный установленный plugin ID. Она загружается независимо от соседних
областей. Плагинная форма не может владеть authoritative binding: отсутствующий или
выключенный провайдер не должен скрывать сохранённую привязку и возможность решения.
Engine/project policy и SDK провайдера не изменяются; отдельно согласованный Inbox SDK
для локальных ответов описан ниже.

- `GET /api/projects/<projectId>/application-launch-provider` → `{pluginId,revision,
  providers,changeDisabledReason}`. Providers — consumer catalog actual registrations
  своей области, включая enabled/reason, а не список manifest/contributions. Missing
  selected ID сохраняется в pluginId, не подменяется null/legacy.
- `PUT` того же адреса: `{pluginId,expectedRevision,confirmed:true}`; явное человеческое
  сохранение для проекта и всех worktree. Actual enabled capability проверяется перед
  записью, затем единый runtime guard проверяет active memory/durable admission и CAS.
  Чужой/UI-only/engine/disabled/missing provider, stale revision, активная/неопределённая
  попытка и отсутствие подтверждения отклоняются без callback или auto-enable/install.
  Ответ — точный receipt сохранённого binding, не последующее потенциально неудачное
  чтение. Удаления binding/legacy fallback endpoint нет.
- Форма сохраняет несекретный draft/pending-write revision **до** side effect в browser
  project context. Ошибка/потеря ответа блокирует повторный Save до GET reconciliation;
  точный pluginId с revision+1 подтверждает прошлую запись. Stale ответ не стирает ввод
  и не восстанавливает confirmation. Поздний ответ после ухода не применяется к другой
  странице/проекту. Выбор в select не выполняет запись или запуск.
- `POST .../application-launch-provider/request`: `{pluginId,expectedRevision,cancel}`
  — отдельное адресное обращение через существующий AInbox text HTTP consumer, не
  approval/install/launch API. Payload/адрес выводятся из исходных IDs/revision; изменение
  причины/названия проекта не меняет контент idempotent request. Явный recheck обращается
  по тому же адресу (включая cancelled/rejected). Cancel ищет только исходный pending/
  answered request и не создаёт новый для отмены. Нет local Inbox DB или второго polling.
- UI показывает реальное состояние обращения либо честный Undelivered. Собственный
  intent/defer переживает reload, но не заменяет AInbox статус выдуманной доставкой.
  Текстовый ответ не permission; подключение/включение/сохранение требует отдельного
  поддерживаемого явного действия после проверки актуальности. Отмена и отказ не создают
  нового адреса и не запускают повторную операцию. Live delivery этим срезом не тестируется.

Task agents заранее получают запрет PUT binding/enable/install ради обхода блокировки
и указатель на человеческие настройки; новых административных tools/прав им не добавлено.
Фактические initial/continuation prompts проверяются `StageAutomationSmoke`.

Проверки/команды и границы доказательства:
[LaunchProviderSelectionSmoke](../tests/LaunchProviderSelectionSmoke/README.md).
До их завершения UI не объявляется проверенным/доступным. Реальная установка пакетов,
назначение binding ServiceManagement и его запуск остаются отдельными разрешениями.

### Локальный ответ на то же обращение (согласованное расширение ITR-017)

После обновления правила «Операции без тупиковых блокировок» пользователь отдельно выбрал
«Расширить Inbox SDK». Additive `ModuleContracts.Inbox.IInboxTextRequestReplies` даёт
`GetAsync(id)` и `ReplyAsync(id,text)`; исходный `IInboxTextRequests` не меняется. Реальный
consumer Inbox вызывает только существующие HTTP `GET /v1/text-requests/{id}` и
`POST .../{id}/reply`, не БД/SDK провайдера/локальную копию Inbox. AInbox остаётся владельцем
permissions, адресации, ответа и exact-reply idempotency. Права читающего и отвечающего
consumer не расширяются контрактом.

Карточка показывает содержание запроса, причину/область/последствия **до и во время**
публикации. Для сохранённого обращения есть локальные «Продолжить настройку отдельно»,
«Отказаться», «Отложить», текстовый ответ и отмена; они обращаются к тому же ID и original
ExternalId. Endpoint addressed GET проверяет project/ID/plugin/revision; ответ сначала
читает исходную запись и повторно проверяет адрес. Чужой/уже другой ответ не заменяется.
Reply ошибки/permissions показываются как неподтверждённые, текст/intent сохраняются.
Никакого локального согласия без ответа AInbox нет. Read-only обновление отражает ответ
из любого канала, не требует перехода в Inbox/Telegram и не выполняет повторную публикацию.

`POST .../application-launch-provider/request/answer` принимает
`{requestId,pluginId,expectedRevision,decision,text}`; `decision=agree|reject|defer|text`.
Это ответ на setup-question, **не** permission автоматического install/enable/bind/start.
Agree подтверждает только отдельный следующий шаг настройки, конкретная установка всё
ещё требует отдельной области/пакета и разрешения. Reject адресно отвечает и подтверждает
rejected через existing resolve API; отмена/отказ не создают нового вопроса под новым ID.
После ответа actual capability и binding всё равно проверяются при явном человеческом Save.
Task agents заранее получают запрет отвечать на человеческие setup-вопросы от их имени.

Для GET provider и addressed AInbox reads UI различает primary loading и последующую
актуализацию. Refresh сохраняет карточку/ввод; polling уже показанного обращения не мигает
спиннером. У каждого источника своё время last-success: оно меняется только после
успешного получения данных/квитанции, не от локального таймера, старта или ошибки запроса.
Ошибка оставляет прошлый результат/время и показывает отдельный stale/error/retry;
зависимые Save/Reply требуют актуального подтверждения. Primary loader и видимый ход
команд публикации/ответа/сохранения не скрываются этим правилом.

В карточке Save/Refresh имеют иконки вместе с полными подписями; компактные интервалы
не уменьшают текст или доступность подтверждения. Notice чтения нейтрален: успешное
чтение не выглядит сохранением. Success показывается только по подтверждённому Save
или точному GET reconciliation ранее отправленного сохранения.

Изолированная финальная UI/API/Chrome проверка после согласованной полировки PASS:
`artifacts/launch-provider-selection/06db72e554de44c4b80696078e51fc21/` (wide/narrow/125%,
длинные подписи, ошибки/восстановление/фокус/адресные ответы/свежесть источников).
Это не installed proof: штатное обновление и проверка установленного экземпляра ожидают
устранения внешнего architecture inventory blocker BSR-000433. Реальный binding,
установка launch-пакетов и запуск ServiceManagement не выполнялись.

SDK wire proof: `tests/AInboxTextRepliesSmoke` использует actual HTTP adapter с собственным
HTTP сервером (включая403/409/503/cancellation/UTF-8 validation); production AInbox profile,
ключи и вопросы не подменяются. Live AInbox/Telegram delivery остаётся непроверенной.

## Запуск в worktree без ProjectTask (ITR-029, backend опубликован и проверен)

Провайдер выбирается один раз для проекта; адрес выполнения — зарегистрированный
linked Git worktree. Задача TodoGraph и процесс разработки не являются предусловиями.
UI будущей вкладки «Запуск» принадлежит общему `application-launch`, не Angular host
или проектному SM-пакету. Этот срез добавляет только обязательную host authority/API:
он **не является завершённой пользовательской возможностью** и не устанавливает пакеты.

- `GET /api/projects/{projectId}/worktree/application?directory=<absolute-path>` —
  project/worktree preview и наблюдение существующего владельца. Не создаёт workspace,
  задачу, процесс или сессию. Ответ содержит directory/branch, nullable ownerId/instanceId,
  providerId/bindingRevision, profileVersion, components/selectedComponents,
  supported/canStart/canStop/startDisabledReason, services и observedAt.
  Команды и тексты скриптов из профиля не входят в эту проекцию.
- `POST .../worktree/application/start` — `{directory, expectedProfileVersion,
  expectedBindingRevision, components}`. Нужны отдельное поручение на запуск и свежие
  значения из GET. Main checkout, незарегистрированная/чужая папка, reparse-путь,
  устаревшие revision/version и неверный состав отклоняются; legacy fallback отсутствует.
  Только явный Start при необходимости создаёт существующий RepositoryWorkspace
  вместе с прежними policy settings транзакционно, без ProjectTask/process/session.
- `POST .../worktree/application/stop` — `{directory, expectedInstanceId}`. Останавливает
  только точный свежий экземпляр того же project/worktree через прежние handles.
  Другой ID не останавливает новый запуск. Изменившееся членство Git не отнимает cleanup
  известного handle; это не разрешение убивать чужие процессы.

Routes используют прежние loopback/origin/error guards. Runtime и capture принимают
существующий `IProcessWorkContext`; engine/provider SDK не изменён. `OwnerId` передаёт
реального workspace/task владельца, а не маскирует workspace под задачу. Старая колонка
журнала `TaskId` совместимо хранит owner key: миграции/переписывания истории нет.

Task и worktree routes используют один registry и durable admission по project/canonical
directory. Незавершённая попытка другого владельца не разрешает второй callback. Worktree
GET/Stop умеют наблюдать/очищать прежний task-owned экземпляр; новый workspace Start
не присваивает его себе. Перед workspace callback журнал повторно проверяет исходный
project/workspace/archive/path и реальное Git-членство, затем фиксирует Dispatching.
Unknown/restart не воспроизводят callback; обычный Stop не освобождает неизвестный эффект.
Прежний addressed AInbox wait сохраняется, но автоматическое применение ответа не добавлено.

Фактически передаваемый `WorkspaceAgentAccess` описывает URL, CAS, exact-instance Stop,
отдельное разрешение и no-task/no-replay/no-native-fallback для initial/continuation/recovery.
Проверки и повторный запуск: [LaunchProviderRuntimeSmoke](../tests/LaunchProviderRuntimeSmoke/README.md),
режим `--worktree`, и `WorkspaceProcessSmoke` для actual prompts. Это собственные
HTTP/SQLite/Git/Windows Job fixtures, не реальный ServiceManagement или live consent.
UI/пакетный lifecycle/binding и реальная SM-проверка остаются отдельными этапами.

Backend/native proof PASS: `artifacts/worktree-application-launch/db5b090425824392bce522bb24131f59/`;
task/provider/journal/actual workspace и task guides, solution296tests и architecture PASS.
Штатный host update выполнен; installed read-only GET/Release identity/schema/сохранность
прежнего baseline и selector Chrome wide/narrow PASS. Дважды прочитанный реальный
registered worktree не создал task/workspace/process/attempt (5/4/43/0 до и после),
binding остаётся null/revision0, установленный engine1.1.0 сохранён.
Installed evidence: `artifacts/worktree-application-launch/installed-20261126-c7a46e/`.
Это не доказательство реального bound Start: провайдер не установлен, UI запуска в
worktree ещё отсутствует, ServiceManagement не запускался. Человеческая приёмка ожидается.

## Адресное решение worktree-попытки (ITR-031)

### Quiescent independent component recovery (source ITR-090)

Подготовлен узкий source-путь существующего `/recovery`: single independent component
со статусом Unknown и одним полученным handle текущего runtime. Host допускает его
только после завершения callback/Stop/cleanup, quiescent snapshot до потребления
Dispose и подтверждения, что этот callback уже потреблён. Dispose exception не
считается cleanup success. Recovery не повторяет Start/Stop/Dispose: отдельно нужны
повторяемая project evidence и точное адресное согласие AInbox. Живые unrelated
компоненты не блокируют это адресное решение; общая остановка, активное действие
этого компонента и живые dependents блокируют. Whole-launch/action пути не расширены.
CAS journal/history/profile/binding/ownership/disabled guards остаются прежними.

Это host-owned admission, не project-ID исключение и не новая SDK capability.
Проектный checker проверяет только исходный компонент; не снимает journal/permissions.
Агенты по-прежнему используют только выданные им capabilities/URL: появление recovery
на человеческом UI не разрешает отвечать на согласие за человека или обходить host.
Проверка/публикация и остаточные ограничения: ITR-090 в
`.agent-work/tasks/service-management-launch-plugin/`. Наличие source не означает,
что установленный TodoGraph уже поддерживает этот случай.

Пользователь отдельно согласовал минимальную host HTTP границу для inline решений,
не новый SDK/схему/Inbox. Worktree GET дополнен nullable `decision`:
`{attemptId,phase,title,message}`. Проекция выводится из существующего journal intent
и реального Waiting/abandoned/Unknown; она локальная и не ждёт сети AInbox. Текст
сохраняется полностью и совпадает с прежним immutable payload. Исторические externalId
и текст (включая прежнее имя поля «Задача» для owner) не переписываются под тем же адресом.
Прежний task Status сохраняет default Describe; новый worktree Status читает независимо.

Под прежними loopback/origin/error guards:

- `POST .../worktree/application/decision/request` — `{directory,attemptId,phase}`:
  публикация/восстановление квитанции **того же** stable request, не новый адрес.
- `GET .../decision/{requestId}?directory=...&attemptId=...&phase=...` — адресное чтение.
- `POST .../decision/answer` — `{directory,attemptId,phase,requestId,decision,text}`,
  где decision=`agree|reject|defer|cancel|text`, текст до16000символов.

Host сверяет project/canonical path/active attempt/phase и точные externalId/title/message,
а перед ответом заново проверяет journal revision после remote read. Другая/устаревшая
фаза/папка/попытка/обращение не изменяются. Внешний/другой ответ не перезаписывается;
повтор уже подтверждённого точного consumerApi ответа не вызывает второй Reply.
Отказ/отмена и их итоговые состояния подтверждаются AInbox. При сбое — honest
Undelivered/503 и сохранённый контекст, не локальное согласие.

Agree/ответ/отсрочка/отказ/отмена **не исполняют** callback, install/enable/binding,
не являются Stop и не освобождают Unknown. Применение неизвестного результата требует
отдельной поддерживаемой проверки/решения. Фактический workspace guide до работы
сообщает об этом и запрещает агенту отвечать на человеческое обращение от его имени.
Проверка — owned HTTP/SQLite/Git/native `--worktree`, не live AInbox delivery.

## Worktree вкладка пакета application-launch1.2.0 (ITR-032/033)

Source/prepared optional-пакет добавляет `worktree.tab` «Запуск» через существующий
loader/slot. Angular host не содержит эту форму. Пакет использует public Lit UI SDK,
общие Sass tokens/icons и существующие host APIs; новой зависимости нет.
Source build/ограничения — [README пакета](../src/Plugins/Optional/ApplicationLaunch/README.md).

Видимы компоненты/зависимости, Start и exact-instance Stop, состояние/провайдер и
last-success GET time, сервисы/порты и кнопка полного доступного runtime-вывода.
Зависимости/default/all не выбираются автоматически. Runtime и human AInbox area
загружаются независимо; фоновое чтение сохраняет контент/выбор/черновик/время при ошибке.
Полный вопрос виден до/во время публикации; локальные действия относятся к тому же
обращению. Выбор/команды/reply intent сохраняются по project/worktree/attempt.
При потерянной квитанции GET наблюдает исходную попытку, но не повторяет POST.
Отсутствие обнаруженной попытки не доказывает исход неадмитированной потерянной команды:
UI сохраняет намерение, новый Start заблокирован до отдельного поддерживаемого разбора;
force-reset/retry не реализован. PID/Owned не объявляются HTTP/E2E-готовностью.

Manifest/contribution1.2.0 требуют отдельного explicit package update. Пользователь
поручил обновить только application-launch1.1→1.2 с прежним ServiceManagement owner,
без project-provider installation/binding/SM Start. Source является startup/root-DI
пакетом; scoped isolated updater ему не подходит. Подготовка/успех fixture не равны
установке. Итог update/installed proof фиксируется в ITR-033, пока не объявлен готовым.

Итог ITR-033: по отдельному поручению штатно установлен **application-launch1.2.0**
с прежней принадлежностью ServiceManagement. Actual plugin-slot/native/HTTP/Chrome,
engine package-script совместимость, selector/runtime/journal/actual guides,
solution296tests и architecture PASS. Installed exact package identity/owner/settings/
profiles/panel/binding и Chrome wide/narrow PASS, counts5/4/43/0 неизменны.
Evidence: `artifacts/worktree-application-launch/installed-ui-20261126-c7a46e/`.
В рабочем TodoGraph после refresh доступен путь проект → registered linked worktree →
«Запуск». Provider ещё не установлен/не выбран: его подключение/binding и реальный
ServiceManagement Start остаются отдельными действиями. Live AInbox reply не проверялся.
Первый stop-failure updater записан BSR-000444; успешный retry не означает его исправления.

### Подключённый ServiceManagement (ITR-034)

Последующим поручением пользователь потребовал доступный запуск. Штатно установлен
**service-management-launch1.0.0** только для ServiceManagement и выбран через host
CAS API (revision0→1); общий application-launch1.2.0 и сохранённые данные не менялись.
Это обновляет прежний статус «provider не установлен», но не его исторический proof.

Путь: ServiceManagement → зарегистрированный linked worktree → «Запуск» → явно
выбрать компоненты → «Запустить выбранное». ExtranetWeb требует также ExtranetApi;
задача TodoGraph/процесс разработки не нужны. Installed GET и видимый Chrome на
широком/узком окне подтвердили доступный Start после выбора ExtranetApi без его
нажатия. Counts5/4/43/0, engine bytes/profile/panel/task metadata/preferences сохранены.
Evidence: `artifacts/worktree-application-launch/provider-ready-20261126-c7a46e/`;
readonly repeat — `tests/LaunchProviderRuntimeSmoke/README.md`.

Настоящие SM Start/build/HTTP/E2E, Docker/nginx readiness и live AInbox decisions не
проверялись; чужие стенды не затронуты. Доступная кнопка не доказывает здоровье SM.
BSR-000444 не исправлен этим подключением.

## Сообщения шага скрипта (ITR-036, source/prepared)

Общий UI application-launch понимает информационную строку stdout:

```text
TG_APPLICATION_PROGRESS={"version":1,"phase":"ports","state":"working","message":"Ожидаем порт ExtranetApi","at":"2026-11-26T09:00:00.000Z"}
```

`phase` — короткий технический ключ (`[a-z][a-z0-9-]{0,47}`), `state` —
`working|ready|failed`, `message` — понятный текст шага до240символов без управляющих
символов, `at` — фактическое время сообщения ISO8601 с timezone. Это только безопасно
отображаемый текст: не permission, не HTTP-доказательство host, не force-reset/повтор
callback и не разрешение запуска компонентов. `ready` подписан «Скрипт сообщил о
готовности», а не выдан за независимую host-проверку. Новейшее корректное сообщение
видно без открытия полного вывода. Ошибка/завершение процесса имеют приоритет над
устаревшей готовностью. Если producer отсутствует, UI честно сообщает отсутствие
шага, не угадывает его по PID, времени ожидания или произвольному тексту логов.

Скрипты проекта должны сообщать шаг **перед** длительной операцией (restore/build,
ожидание собственного порта, Docker/HTTP), подтверждать окончание по её результату,
не писать секреты/конфигурацию и не выдумывать проценты. Это использует прежний
ограниченный output buffer: короткий актуальный шаг требуется повторно сообщать
после большого объёма обычных логов; UI не обещает полную историю этапов. При ошибке
актуализации остаются предыдущие данные/их время и существующая локальная ошибка.

Прежний сохранённый SM bundle bc928f5e... такого producer не имеет; он не изменяется
на месте и его пользовательский runtime не перезапускается ради нового UI.
Статус source/proof/publication — ITR-036. Это не независимые Start/Stop/nginx и не
измеренное ускорение запуска; эти требования остаются ITR-035.
