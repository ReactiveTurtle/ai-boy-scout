# Локальное обновление isolated-v1 без перезапуска host

Владелец — host/updater. Актуальные evidence и статус публикации:
`.agent-work/tasks/plugin-scoped-deployment/ITR-012-local-scoped-update-command.md`.
Это maintenance CLI, не кнопка установки мастерской и не новое разрешение модели.

## Когда использовать

Только для **явно установленного и работающего** backend-пакета с
`runtimeMode=isolated-v1`, той же принадлежностью, ABI/assembly/dependencies/UI
contributions и строго более новой версией. Оригинальный пакет установленной
версии обязателен: по нему определяются managed-файлы, без догадок по расширениям.
Данные, ownership, disabled и проектные settings не переопределяются обновлением.

Существующие bundled IDs используют тот же scoped updater после одноразового
host-owned cutover, а не второй publisher. Для прежней global installation без
metadata есть явная регистрация **точного original clean package**:

```powershell
npm.cmd run register:todo-graph-plugin-baselines -- -SessionId '<свой-id>' -OriginalPackagesPath '<каталог с original пакетами по id>'
```

Запускается напрямую, не внутри wrappers. Команда повышает права и сама получает
Exclusive deployment→build/test. Проверяет все managed файлы по original inventory,
сохраняет baseline/receipt в `artifacts/plugin-baselines/<id>/<digest>/`, атомарно
фиксирует только прежний global binding. Project ownership не меняет, DLL/data/
disabled/settings не перезаписывает, неизвестные/отсутствующие IDs не устанавливает.
Это admin cutover, не право мастерской управлять пакетами. Статус проверки и локального
исполнения — ITR-027. Чистая пересборка становится original **только при точном
совпадении каждого managed файла**; guessed baseline или снимок всей installed папки
вместе с runtime-данными недопустимы. При несовпадении найдите original из квитанции
установки или остановитесь для адресного решения; не снимайте SHA256-проверку.

Полный host update и host-only static deploy больше не пересобирают/переписывают
плагины. Для UI пакета тоже нужна новая версия и тот же scoped update, иначе
установленные файлы перестанут соответствовать original baseline.

Подготовленный `assignment-guard` export поддерживается через host proxy/lease
(ITR-015); список exports должен оставаться прежним, иначе нужна полная выкладка.
Backend `startup` больше не исполняется: сначала подготовьте и проверьте explicit
isolated-v1 без автоматической конвертации. Новый ID, отключённый/незагруженный пакет или изменение
общего контракта не переводятся на этот путь автоматически. Для них остаётся
прежний [штатный updater/restart](plugin-package-updates.md). `isolated-v1` не
добавляют ради обхода отказа. Разработка/сборка пакета не разрешают его подключать.

## Команды

Из корня репозитория; **не оборачивать** в invoke-verify/invoke-update/
invoke-plugin-update. Update/Recover технически отказывают вложенным wrappers.
Готовый пакет не собирается этой командой: его сборка/проверка выполняются отдельно
через invoke-verify, а результат сохраняется в собственном неизменяемом каталоге.

Проверка доступности без изменения пакетов:

```powershell
npm.cmd run update:todo-graph-plugin -- -Action Info -SessionId '<свой-id>'
```

Явное обновление выбранного пакета:

```powershell
npm.cmd run update:todo-graph-plugin -- -Action Update -SessionId '<свой-id>' -PluginId 'my-plugin' -OperationId '<новый-UUID>' -ExpectedVersion '1.0.0' -PreviousPackagePath 'D:\packages\original-1.0.0' -PackagePath 'D:\packages\new-1.1.0'
```

Если UUID не задан, wrapper один раз создаёт и показывает его **до** повышения прав.
Сохраните ID. CLI фиксирует SHA исходных original/new деревьев до отправки; изменение
source во время ожидания очереди вызывает отказ до остановки старой версии.

После потери окна/ответа — только сверка исходного ID:

```powershell
npm.cmd run update:todo-graph-plugin -- -Action Status -SessionId '<свой-id>' -PluginId 'my-plugin' -OperationId '<тот-же-UUID>'
```

Клиент показывает очередь/владельца, фазу журнала, текущие runtime state/version и
итог. `Succeeded` означает подтверждённую новую private-host generation, но не полную
прикладную/E2E-проверку конкретного пакета: после обновления проверьте его сценарий.
Если изменились JS/assets, сохраните drafts и обновите открытые вкладки вручную;
customElements/drafts не сбрасываются и не переопределяются автоматически.

## Сбои и адресное восстановление

- `Queued`/`WaitingPlugin`/`WaitingDeployment`/`Preparing`/`Running` — host владеет
  операцией. Закрытие CLI не отменяет её и не освобождает host locks. Наблюдайте Status.
- `Failed`/`Interrupted` — прочитайте message, phase и journal. **Не повторяйте Update
  под новым ID**. Тот же UUID/тот же payload только читает исходный результат;
  другой payload с этим UUID отклоняется.
- `Rejected` до принятия не считается успехом. При потере транспорта принятие может
  остаться неизвестным: сверяйте исходный ID, не создавайте второй запрос вслепую.
- Восстановление до возможного исполнения новой DLL — отдельное явное действие:

```powershell
npm.cmd run update:todo-graph-plugin -- -Action Recover -SessionId '<свой-id>' -PluginId 'my-plugin' -OperationId '<исходный-UUID>'
```

Recover не запускается поверх живой операции. До публикации он завершает исходный
intent без изменения работающего пакета. После публикации проверяет fingerprints
и отсутствие живого поколения перед возвратом оригинала. Копии/новые данные не
удаляются и не затираются ради успеха. Повтор Recover терминального результата
не повторяет файловые действия.

Если API не был подключён при старте из-за journal fence, `RestartRequired=true`
объясняет необходимость **отдельно выбранного штатного restart/обновления host**
после восстановления файлов. Recover сам его не выполняет и не выдаёт восстановленные
файлы за уже работающий API.

После `ExecutionPossible`/`Completed` file-only rollback запрещён: constructor или
worker могли изменить внешнюю БД. Флага для обхода этой защиты нет; сохраните
journal/backup и согласуйте отдельный проверяемый data-compatible план. Наличие
пакетного SHA или согласие на разработку не доказывает совместимость внешних данных.

## Адресный offline restart repair

### Coordinated retirement — source ITR-055–058, ещё не установлен

Для command-only replacement существующий helper принимает zero-engine future
catalog только после полного manifest/guard preflight и при отсутствии оставшихся
managed engine/provider consumers или dependencies на retired ID. Старый вариант
с единственным future engine+provider сохраняется. Сам helper не является готовым
публичным installer и не разрешает ручную замену installed пакетов.

До первого rename создаётся pending evidence в прежнем canonical namespace
`<update-store>.retirements/pairs/<retired>/<replacement>/<original-UUID>`.
Existing host startup fence блокирует оба ID и зависимых до исполнения DLL.
Журналы/backups не удаляются. После checked publication + durable execution intent
либо полного pre-execution restore evidence переносится в audit-каталог transaction;
убираются только собственные пустые namespaces, не рекурсивно. После ExecutionPossible
file-only rollback по-прежнему запрещён; single-package recovery не восстанавливает
половину pair. Старые draft journals без original operation/fence identity отказываются.

Для восстановления после crash обычный `RestartPrepare` не превращает отсутствие
slot в idle. Узкий internal source `RestartRecoverPrepare` использует **прежнюю**
RestartPrepared receipt/UUID/exact pair versions, завершённый host startup, actual
pending evidence и две реальные Exclusive leases текущего updater. Любой slot у
участника, включая failed generation, запрещает admission. Проверка не исполняет
DLL, не снимает startup fence и не останавливает приложения; Cancel отменяет только
administrative admission. Это CurrentUserOnly native maintenance seam, не HTTP/SDK
capability или разрешение мастерской. Связка с полным publisher/операционная выкладка
требуют последующих checks; наличие source не выдаётся за установленную возможность.

### Checkpoint ITR-059/060 — source проверен, не установлен

Продолжение17Dec: root admission и seven-case updater wiring повторно PASS после
интеграции main; финальный project command-only2.0.0 + готовый canonical control
прошли actual private HTTP/native exit/crash/reconnect/12collections/guard/build и
maximized Chrome fixtures. Плагин и канонический kit сохранены в отдельных локальных
Git владельцев, без remote; SM-пакет по выбору пользователя не публикуется удалённо.
`IndependentCommandChecks` сохраняет stdout/stderr собственного reload-host и сразу
объясняет его ранний exit; marker readers допускают atomic replacement в Windows.
Первый timeout handshake4 не имел stderr capture, его точная причина не доказана;
последующие diagnostic/final native proofs PASS. Chrome fixture дополнен отсутствовавшим
read-only recovery GET; никаких production recovery решений для теста не повторяли.
Installed cutover пока не выполнен: сначала проверяются live quiescence, original
baselines и наличие root restart policy у установленного host.

Guarded host-only bootstrap17Dec выполнен штатным updater из source
`a1840459271fbd2859692d818a6ac30ef16b9e94`, original restart UUID
`10fb4111-202a-448b-ac45-b9bed1385884`. Новые root/recovery binary contracts
подтверждены; health ok. SM1.0.7.2/application-launch1.3.7 не заменялись,
исходные project enablement flags восстановлены, четыре Completed/close decision
UUID/revisions сохранены. Реальных SM Start/Stop/build и повторов recovery не было.
Command-only пакет ещё требует следующего coordinated update, installed UI не
объявляется проверенным этим host-only bootstrap.

### Локальный command-only cutover —17Dec2026

Штатный coordinated updater `0580b69f-85eb-4ee8-af74-c693b4ea6eef` заменил SM1.0.7.2
на project command-only2.0.0 и вывел application-launch1.3.7 из активного каталога.
Оба journals Confirmed/ExecutionPossible=true; originals/данные/audit сохранены,
file-only rollback не разрешён. Exact native RestartPrepared включал новый root
application admission. Binding/revision1, project flags и4Completed/close истории
проверены после установки. Canonical control подключён отдельным local host config;
GET absent UUID вернул адресный controlContract/not-found без Start/Stop/build.

Installed visible maximized Chrome GET-only PASS:
`D:/Projects/boy-scout-sm-cutover/artifacts/sm-cutover-installed-r2`. Проверены все4
истории в34756/34846/недоступной35154, пять индикаторов, канонические controls после
завершения первичного наблюдения, Space/Escape/focus. PNG просмотрены; реальных SM
Start/Stop/build и повторов решений не было. Первый r1 screenshot показывал ещё
первичное чтение; r2 явно дождался ready/complete и доступности пяти Start controls.
Это не E2E бизнес-функций ServiceManagement и не запуск реальных API/БД/Docker.
Проектный пакет и canonical kit по выбору пользователя остаются только локальными;
source/release record — в отдельных Git владельцев, не в host/корпоративном репозитории.

Сохранённый source добавляет обязательную root application admission перед restart
и подключает coordinated replacement/retirement к полному updater. Контракт находится
в ModuleContracts.Applications. Actual production root policy/HTTP/SQLite/own process
proof подтверждает freeze, отказ при callback/live/Unknown и release без replay.
Native private host/CurrentUserOnly pipe proof подтверждает original receipt/two leases,
absent-generation recovery, missing-policy отказ и сохранение pending fence при Cancel.
Прежний managed pair/live-handle/drain/replay regression также PASS.

`tests/PluginPackageUpdateSmoke/full-retirement-updater.ps1` проверяет семь сценариев
на owned inert filesystem fixtures через копию самого installer: success, preparation
failure, unconfirmed admission, locked-file rename failure, post-execution start failure,
original-UUID pre-execution pair recovery и post-execution recovery refusal. В этом
прогоне native/build/elevation/Task Scheduler/readiness mocked; production DLL/службы
не исполняются. Это wiring proof, не E2E установленного перехода. Повтор и ограничения
описаны в README затронутых test suites.

Эти изменения не установлены; production command-only cutover не выполнен. Продолжение
вести в отдельном worktree. Не запускать настоящий ServiceManagement Start/Stop/build
или удаление пользовательского worktree для проверки; сохранять исходные UUID,
журналы, backups и legacy history. Не выдавать сохранение коммита за готовую выкладку.

### Host-only update с admission прежней пары

Source unified-service-management-launch ITR-052 подключает **существующий** local
`RestartPrepare/RestartStatus/RestartCancel` к штатному host-only updater:

```powershell
npm.cmd run update:todo-graph -- -SessionId '<свой-id>' -RestartPluginId '<owner-id>' -RestartPluginVersion '<точная-версия>' -RestartDependencyId '<engine-id>' -RestartDependencyVersion '<точная-версия>' -RestartOperationId '<сохранённый-UUID>'
```

Два разных явно выбранных ID/точные версии и исходный UUID обязательны. Это не
замена пакетов, migration ownership, разрешение на Stop или обход scoped updater.
Комбинация с install/update/recover/import пакета запрещена. Обычная подготовка
UI/host выполняется при работающем приложении; затем под прежними Exclusive
deployment→build leases установленный client-only AppHost запрашивает admission
**до** stop. Host закрывает новые обращения к паре и требует завершения запросов/
native handles; живой handle не останавливается ради обновления. Проверять остальные
managed workloads всё равно необходимо: admission адресует только выбранную пару.

Только подтверждённый `RestartPrepared` исходной операции допускает штатный stop.
После потери ответа — исходный Status, не новый Prepare/UUID. Если подготовка
обновления отменена до stop, выполняется только адресная Cancel подтверждённого
admission; неизвестный/недоступный исход честно требует восстановления, без fallback.
Старый host без client-only/restart capability не исполняется как обычный сервер.
Наличие этого пути не делает command-only retirement реализованным и не закрывает
старые launch claims. Статус фактической выкладки — ITR-052; native admission и
updater-wiring proofs используют только owned fixtures.

Если подтверждённая утечка старого поколения препятствует scoped update, исправленная
новая DLL сама его не выгрузит. После адресного Recover и отдельного согласия человека
штатный полный updater имеет узкий repair-путь:

```powershell
npm.cmd run update:todo-graph -- -SessionId '<свой-id>' -UpdatePlugin -RestartRecoveredPluginUpdate '<исходный-recovered-UUID>' -ExpectedPluginVersion '<точная-старая-версия>' -PreviousPluginPackagePath '<external-original>' -PluginPackagePath '<новый-проверенный-пакет>'
```

Это остановка всего host, не hot reload и не автоматический повтор старого Update.
Обязательны canonical receipt `Recovered`, journal `Abandoned` **до публикации**
(без OriginalHash/DeploymentHash), прежние ID/version/original fingerprint и
неизменные ownership/disabled. Новый пакет — строго более новый и совместимый,
без смены host-контракта. Original snapshot и managed files сверяются штатным C#
tree validator. Pending receipts/nonterminal journals того же ID блокируют repair.
`Restored` после swap и `ExecutionPossible` этим срезом не поддержаны.

Exclusive update→verify держится штатным updater. До остановки он собирает доверенный
host read-only CLI и проверяет proof; после штатной остановки/publish повторяет proof
до замены пакета. Новый journal сохраняет исходный operation UUID, прежний не меняется.
Данные, import assignments, backup, ownership/disabled и post-execution rollback
защиты сохраняются. Обычный совместимый update без этого явно выбранного recovery
пути по-прежнему требует scoped CLI и отказывается до stop. Не менять manifest
ради обхода проверки и не гоняться за update сразу после restart до чтений.

Это административный maintenance CLI, не право мастерской/плагина запускать shell
или устанавливать код. Нет UI-кнопки или автоматического разрешения repair.
Проверки и фактическая публикация: plugin-discovery ITR-020; наличие команды само
по себе не доказывает успешный restart или установку в выбранной среде.

## Обязательные границы host

- Windows named pipe, без HTTP endpoint/нового порта. `CurrentUserOnly` проверяет
  user/elevation на обеих сторонах; host дополнительно принимает только OS-confirmed
  local pipe (`ERROR_PIPE_LOCAL=229` из GetNamedPipeClientComputerNameW). Неизвестная
  ошибка или возвращённое удалённое имя не разрешают операцию. JSON не задаёт peer.
- Wrapper повышает права тем же штатным helper, что полный updater. Если отказано в
  UAC или не совпадают user/elevation, обхода через HTTP/native-provider/shell нет.
- Host включается только при authoritative absolute `Recovery:VerificationWrapper`.
  Штатный runner уже передаёт путь корневого `scripts/invoke-verify.ps1`. Lock root
  определяется из него, не из клиента и не из копии под publish. Без конфигурации
  maintenance не включается: восстановите настройку/обновите host, не ослабляйте ACL.
- Per-ID Exclusive FIFO → Shared прежнего `artifacts/todograph-update.lock`.
  Handles принадлежат **процессу host**. Разные ID параллельны; более поздний Shared
  не обходит ожидающую полную Exclusive выкладку. Build lock не держится во время
  drain/publication/readiness готового пакета.
- Строгие JSON frames до64KiB; никаких команд, callbacks, installed destination,
  shell/build/install hooks. Клиентский режим AppHost возвращает ответ до инициализации
  HTTP/БД/SessionManagement. Native/model tools и source workshop не расширены.
- Durable receipt сохраняется **до admission**, в `<transaction-store>.requests`;
  filesystem journal — в прежнем host-owned store. После crash old host задачи
  автоматически не возобновляются. Startup fence проверяется до загрузки DLL.
- Все server tasks учитываются и завершаются host lifecycle; неучтённого fire-and-forget
  runner нет. Доверенный in-process код нельзя принудительно вытеснить из зависшего
  constructor/native call: cooperative deadline не является sandbox. В таком случае
  нужен отдельно разрешённый штатный stop/restart с сохранением journal, не очистка locks.

## Проверка и ограничения

Команды повторения/evidence — `tests/IsolatedPluginRuntimeSmoke/README.md` и
`tests/ScopedPluginTransactionSmoke/README.md`. Реальные отдельные host/AppHost CLI/
PowerShell процессы проверяют actual DLL/HTTP, lost client/host, FIFO/fairness,
parallel IDs, SHA mismatch/replay/receipt/recovery и неизменный core/neighbor.
Тестовые пакеты в пользовательский TodoGraph не устанавливаются. Cross-account/
cross-elevation и реальный удалённый компьютер не имперсонируются fixture: это
отдельные непроверенные negative environments, а не заявленный PASS по ним.
Реальный same-user/elevation/local OS handshake и fail-closed классификация native
результатов проверяются. UI/E2E произвольного обновлённого пакета этот smoke не заменяет.
