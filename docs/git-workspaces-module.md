# GitWorkspaces

Самостоятельный peer-модуль `src/Modules/GitWorkspaces`, без зависимости от TodoGraph, его задач, EF-контекста, сессий или Inbox. `AppHost` вызывает `AddGitWorkspaces()`. TodoGraph зависит только от `ModuleContracts.GitWorkspaces` и не регистрирует реализации модуля.

## Текущий контракт

- Подготовка ITR-030 (unified-service-management-launch):
  `IGitWorktreeMembershipReader.ReadAsync(repositoryPath, token)` — общий read-only
  снимок принадлежности linked worktree. Три repository-level Git команды (root,
  common-dir, NUL-delimited registrations), затем ограниченные чтения служебных
  `.git`/`commondir`/обратного `gitdir`, без Git-процессов на каждую строку и без
  status/diff/fetch, веток, БД или обзора рабочих файлов. Повторно проверяются
  двусторонние ссылки; reparse/junction/повреждённые или неподдержанные метаданные
  не дают Ready. Это наблюдение, не атомарная lease и не permission Start/Stop.
  Общий singleton: одна активная проверка,16ожидающих разных корней, совпадающий
  normalized root делит выполняющуюся операцию. Переполнение — Unavailable;
  completed cache отсутствует. Отмена одного читателя не отменяет соседей,
  async disposal отменяет и ожидает все операции; активный read ограничен30s.
  Snapshot Ready означает успешный inventory; строки отдельно имеют Ready,
  MainWorktree или Unavailable. Ошибка всего источника не получает ObservedAt;
  last-good хранит потребитель и не выдаёт его за свежий. Main/неизвестный путь не
  становятся linked worktree. Ownership/disabled и полные управляющие guards
  сохраняются у вызывающего адаптера. Для isolated import нужен новый host/SDK;
  наличие исходников не означает установленную возможность или миграцию observer.

- Repository-first список/open/status/Diff без Task/ProcessRun: [рабочее пространство репозитория](repository-workspace.md). Новый `IGitWorktreeReader` допускает primary checkout для read-only просмотра; прежние task readers сохраняют прежние ограничения. Общий Git/Diff engine один.

- `IGitWorktreeIdentityReader.ReadAsync(repositoryPath, directory, token)` — отдельная
  свежая проверка **linked** worktree без status/diff/fetch и без ожидания общего
  status/fetch semaphore. Использует локальный Git inventory и проверяет фактические
  root/common-dir, регистрацию, HEAD/ветку и повторно root/common после чтения HEAD.
  Main, nested, missing, prunable, foreign/replaced paths не получают Ready.
  Результат — State/Message, подтверждённый Directory/Branch и ObservedAt; он не
  утверждает cleanliness/conflicts, готовность приложения или permission. Нет кеша
  успешного разрешения, записи connection/БД, переключения ветки или remote.
  Timeout15s даёт адресную причину недоступности, caller cancellation сохраняется.
  Host worktree application и общий application-launch engine1.2.7 используют этот
  контракт вместо полного Git-status;
  обязательный journal admission повторяет identity перед reservation/dispatch;
  fresh profile/binding/ownership/runtime guards остаются обязанностью host.
  Exact owned Stop и чтение durable component/action receipts не требуют Git-status.
  Generic isolated host imports явно предоставляют этот shared контракт плагинам.
  Срез ITR-065 требует совместимого полного host update и отдельного scoped engine
  update1.2.6→1.2.7; одна публикация host не заменяет DLL установленного плагина.
  Статус/evidence — ITR-065, не обещание доступности старому host.

- `IGitStatusReader.ReadAsync(repositoryPath, directory, parentBranch, fetchOrigin, token)` — проверка принадлежности linked worktree репозиторию, реальная ветка, dirty/conflict/operation, ahead/behind и актуальность локальной origin базы.
- `IGitDiffReader.ReadAsync(...)` — прямой Diff текущего worktree относительно `origin/<parentBranch>`, с committed/staged/unstaged/untracked содержимым и явными ограничениями.
- Файловые замечания/их task history принадлежат TodoGraph, не GitWorkspaces: [контракт файловых комментариев](task-file-comments.md). Их пассивное сохранение не меняет Git и не запускает workflow; наличие read/version API не выдаёт агенту новые permissions.
- `fetchOrigin:false` не обращается к remote. `true` обновляет только заданный origin ref, не HEAD/index/файлы; ошибка не считается свежим снимком. Незаданная база не подменяется main/merge-base.
- Snapshot records в общем контракте содержат только необходимые читателю данные. Семантика прежних JSON-полей/состояний HTTP API сохраняется; version evidence добавлено отдельным полем.
- Ready Diff и каждый его файл дополнительно возвращают `version:{id,kind}`: opaque `v1:<SHA256>` над нормализованным worktree scope, базой, Git metadata, проверенными fingerprints и полученным patch. Общий ID также учитывает HEAD и версии всех файлов. Он стабилен при повторном чтении/перезапуске; `CapturedAt`, время fetch и текст диагностик не являются редакцией. Non-Ready не имеет version.
- `version.kind=ContentFingerprint` означает, что для наблюдения проверены bytes/link target/отсутствие, **не** что бинарный/недоступный код показан или принят. `MetadataOnly` означает, что часть объекта (large file/submodule directory) проверена только по metadata; совпадение ID **не доказывает** неизменность содержимого. Совокупный snapshot тоже MetadataOnly, если таков хотя бы один файл. Прежние лимиты чтения не расширены ради digest. Version — сравнимое свидетельство текущего read, не подписанный approval token, capability или сохранённый снимок; клиентские поля нельзя сохранять как авторитетное свидетельство без server-side проверки.
- Если tracked deletion и untracked recreation совпадают по пути, reader строит net сравнение с тем же base SHA через приватный временный Git index: одинаковое восстановление не попадает в Diff, изменённое показывается один раз с `source:Untracked` («Не в индексе»), но не как безусловно новый файл. Рабочий index не изменяется; временный read-tree не выполняет hooks и не использует split/sparse index. После чтения проверяются как обычный raw inventory, так и сравнение восстановленного пути; временный каталог удаляется. Git-native сравнение может читать содержимое для определения net изменений, но лимиты отображаемого patch и managed fingerprints остаются прежними.
- Singleton-область модуля сохраняет семафор репозитория и сведения о последнем fetch. Перезапуск не придумывает время fetch.

HTTP-фасад TodoGraph `/api/projects/{projectId}/tasks/{taskId}/git` сохраняет маршруты status/fetch/diff/diff-refresh и проверку task/project ownership, loopback/same-origin и no-store. Он разрешает workingDirectory/базу из контекста задачи и передаёт их модулю. Общий контракт не предоставляет прав на чужие проекты и не заменяет авторизацию вызывающего адаптера.

## Пока не реализовано

UI управления, standalone branch-only create, rebase/switch/delete и агентский consumer API — следующие шаги. Ни connection, ни создание **не перенаправляют** ProcessRun.WorkingDirectory. Этапы пока используют прежние проектные скиллы; не обещать автоматическое создание через API без отдельного capability/instruction integration. Legacy `TodoGraph.Api/Worktrees/GitWorktreeManager` не подключается к DI/endpoint; новый API реализован только в GitWorkspaces.

Новых зависимостей нет: извлечён проверенный вызов установленного Git CLI с ограничениями времени/вывода и ArgumentList. Менять движок на Git-библиотеку в структурной итерации не требуется: это изменило бы проверенную семантику fetch/diff/config вместо переноса границы ответственности.

## Реестр существующих объектов

`AddGitWorkspaceRegistry(databasePath)` и `InitializeGitWorkspaceRegistryAsync()` подключают собственный `GitRegistryDbContext`, таблицы `git_workspace_connections`/`git_workspace_connection_events` и `git_workspace_module_migrations`. Хранилище независимо от TodoGraphDbContext и работает без задач/процессов/Inbox; AppHost передаёт путь общей SQLite по принятому шаблону модулей. Модулю можно передать отдельный файл. Чтение статуса/Diff через `AddGitWorkspaces()` не требует реестра.

`IGitWorkspaceRegistry` получает корневую рабочую копию и opaque consumerReference от авторизующего адаптера, не извлекает задачи из чужой БД. Ключ репозитория — нормализованный абсолютный Git common directory. Ключ ветки регистрозависимый; путь worktree на Windows регистронезависимый. Смена repository/alias-пути не доказывает сохранение идентичности; реестр не даёт разрешения на Git-изменения.

Task-scoped HTTP:

- `GET .../git/registry` — фактические **локальные** ветки и зарегистрированные worktree плюс исчезнувшие подключённые объекты. Kind/Name, Exists, HEAD/Branch, primary/locked/prunable и optional Connection. Без fetch. Лимит 2000 объектов, неполный список не выдаётся за полный.
- `POST .../git/registry/connect` — `{requestId:<UUID>,kind:"Branch"|"Worktree",name:<short local branch name|absolute path>}`. Подключает только существующий объект; worktree должен принадлежать репозиторию, не быть primary/prunable. Git, task.WorktreePath/Branch и рабочая папка процесса **не меняются**.
- `GET .../git/registry/history?after=0` — до 50 событий с nextAfter, только своего consumer scope. История не требует успешного полного inventory, но репозиторий должен быть доступен.

Адаптер задаёт consumerReference=`todograph:task:<taskId:N>` и repositoryPath из проекта сам. Поля request body не могут выбрать другой проект/consumer или установить происхождение. Действуют project/task ownership, loopback/same-origin и no-store. Другие потребители обеспечивают собственную авторизацию перед общим контрактом.

**Семантика:** `Relationship:Connected` — сохранённый факт подключения; `CreationOrigin:Unknown` — свидетельств создания модулем нет. Ни имя `task/*`, ни подключение, ни наличие пути не доказывают CreatedByTodoGraph. Поле `Creation` появляется только из атомарно подтверждённой Completed-операции API создания: operationId, creator=GitWorkspaces, initialCommit, confirmedAt и forCurrentConsumer. Тогда origin=`RecordedModuleCreation` означает **историческую запись**, а не проверенную текущую идентичность или право на удаление. После внешнего delete/recreate имени запись остаётся исторической; сопоставляйте её SHA/время с фактическим Head/Exists. Сам connect никогда не устанавливает Creation. Для worktree Exists означает наличие зарегистрированного каталога на момент наблюдения; connect дополнительно проверяет root/common-dir. Любая будущая mutation обязана заново проверить принадлежность/состояние.

**Повтор:** один RequestId с тем же нормализованным объектом возвращает исходную квитанцию без нового события, даже если объект исчез. Другие аргументы с тем же RequestId дают 409. Новый RequestId существующего подключения сохраняет исходные ID/время и добавляет событие обращения. Параллельные подключения сериализуются транзакцией SQLite и защищены уникальными индексами, в том числе между процессами. После timeout/неясного результата повторять **тот же** ID/аргументы. Квитанция не утверждает, что ресурс существует сейчас — для этого перечитать registry. Ошибка storage не выдаётся за успех.

## Создание новой ветки + worktree

`IGitWorkspaceCreator` — отдельный общий контракт. Его persistence находится в том же собственном module context: `git_workspace_creations` (intent/receipts) и `git_workspace_creation_evidence` (последнее подтверждённое свидетельство по имени ресурса). Старые connections не переводятся в Created и не мигрируют в авторство.

- `POST .../git/creations` — `{requestId:<UUID>,branch:<new short local branch>,directoryName:<one folder name>,startCommit:<full SHA>}`. Создаёт **новую пару**, не подключает существующую ветку. Branch проверяет сам Git; startCommit — полный SHA40/64 именно commit, без HEAD/ref/short SHA/tag peeling. Replace refs не подменяют содержимое SHA.
- Destination вычисляется модулем: `<project checkout parent>/<repository name>-worktrees/<directoryName>`. До100символов имени, без путей, reserved devices, control chars, trailing dots/spaces. Не допускаются existing file/dir, зарегистрированный stale worktree и symlink/junction/reparse ancestors. Не создавать новый worktree внутри другой рабочей копии этого же репозитория.
- Git: явный SHA, `worktree add -b`, --no-track/--no-guess-remote; hooks отключены через командный `core.hooksPath=/dev/null`. Обычные filters checkout по конфигурации **доверенного** проекта могут запускать программы (например LFS). Это не sandbox и не разрешение выполнять произвольный код из непроверенного проекта. Нет fetch, force, -B, reset, stash, prune или push. Tracking/rebase-настройки уже существующего имени не исправляются автоматически: такое имя отклоняется.
- После exit0 проверяются зарегистрированный worktree/root/common-dir, ветка/HEAD/commit, отсутствие upstream и чистый checkout. Только затем Completed и оба evidence записываются одной SQLite-транзакцией. Процесс задачи/основная рабочая копия не переключаются.
- `GET .../git/creations/{requestId}` — квитанция **своего** consumer;404если нет. `GET .../git/creations?after=0` — до50квитанций с nextAfter. GET ничего не восстанавливает и не повторяет.

Task facade сам задаёт root/consumer из project/task; поля body не могут заменить эти контексты. Creation HTTP доступен авторизованному локальному API-потребителю; новых инструментов/прав native/tool-work агентам эта версия не выдаёт. Будущий agent adapter обязан ограничить операцию актуальным заданием, точным подтверждённым Baseline и фактически выданными permissions **до** работы, включая continuation/recovery.

### Неопределённость и повтор

До Git сохраняется `Unconfirmed` intent. Общий файл `Git common directory/todograph-workspace-create.lock` с эксклюзивным handle координирует module hosts даже с разными SQLite; он не содержит сведений об авторстве. Внешние Git/FS-процессы эту блокировку не используют, поэтому она не заменяет native Git guards и не обещает защиту от враждебной подмены файловой системы.

- Completed →200, только подтверждённая историческая квитанция. Тот же RequestId/нормализованные аргументы возвращают её без reset/пересоздания, даже если внешний Git уже изменил/удалил ресурс.
- Unconfirmed при занятом handle →202. Это **не доказательство активности**: intent может быть выполняющимся или прерванным. При свободном handle повтор исходного запроса переводит старый intent в Uncertain, не запускает Git.
- Git failure/cancellation/неудачная верификация/ошибка SQLite confirmation →Uncertain409 либо503при недоступном storage. Частичные branch/worktree могут остаться; не удалять/не присваивать их автоматически и не заявлять Created по имени. Caller cancellation сохраняется отдельным ограниченным receipt budget, Git child tree прерывается runner.
- Неясный исход блокирует новые создания для того же consumer либо зарезервированного имени/пути. Не обходить блокировку новым RequestId или правкой БД. Узкое явное восстановление описано ниже; общего resolver/ack либо присвоения существующего worktree нет.
- Конфликт аргументов у прежнего ID →409; чужие receipts не раскрываются. RequestId создания отделён от request namespace операций connect.

При проверке backend применяется один реальный isolated Git/HTTP/SQLite сценарий; не вызывать POST на существующих пользовательских задачах для installed smoke.

### Явное восстановление исходного intent

`InspectRecoveryAsync(root, consumer, originalRequestId)` только читает квитанцию и
проверяет возможность восстановления. `RecoverAsync(root, consumer, originalRequestId,
recoveryRequestId)` требует отдельный непустой ID восстановления и прежнего consumer.
Module-level lease и проверки обязательны независимо от UI плагина. Условие: исходный
Uncertain, прежняя ветка на точном SHA без tracking/rebase, путь отсутствует и не
зарегистрирован, ветка не занята другим worktree, нет reparse ancestors.

До native `worktree add <path> <existing-branch>` сохраняется immutable audit
`<common>/todograph-workspace-create-recoveries/<operationIdN>.json` с прежней
квитанцией и RecoveryRequestId. Исходные OperationId/RequestId/RecordedAt сохраняются.
Ни новая ветка, ни force, ни overwrite не используются; прежний Verify предшествует
Completed/evidence. Существующий audit запрещает новый ID и повтор native действия
после неизвестного исхода. Exact replay возвращает историческую квитанцию, даже
если ресурс впоследствии заменили. Повреждённый audit блокирует восстановление.

Создание/восстановление/Verify передают `-c core.longpaths=true` только своим
Git-вызовам: локальный и глобальный config не меняются. Проверка Windows MAX_PATH,
guards/audit/replay/interrupted intent: `dotnet run --project tests/GitCreationRecoverySmoke`
через invoke-verify. Prepared interrupted intent не выдаётся за kill/reboot experiment.

## Проверки

Новая identity отдельно (только свой Git fixture, не ServiceManagement):
`dotnet run --project tests/WorktreeCatalogSmoke -- --launch-identity` под invoke-verify.
Trace доказывает отсутствие status/diff/fetch, identity работает при занятой full-status
gate; checked dirty/detached/main/nested/missing/replaced paths, отмена и сохранность
index/config/файлов. Actual HTTP/native consumer regressions:
`dotnet run --project tests/LaunchProviderRuntimeSmoke -- --identity-worktree` и
`--identity-actions` с прежними fixture packages: старый full-status reader специально
недоступен, обязательные launch guards и исходные operation IDs сохраняются.
`--identity-browser` добавляет существующий actual plugin-slot сценарий в visible
Google Chrome wide/narrow, со Start/rebuild только собственных tiny fixtures.

Из корня, через общий lock:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId task-git-comments-73e4c9 -Command 'dotnet build BoyScout.sln; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/ModuleArchitectureSmoke }; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/TaskGitStatusSmoke -- --diff --browser }'
```

Архитектурная проверка анализирует реальные ссылки проектов и собранных DLL, включая отрицательные TodoGraph↔GitWorkspaces, module→host и разрешённую AppHost-композицию. Git/HTTP/SQLite/Chrome fixture проверяет прежние status/fetch/diff сценарии через новый модуль, без настоящих пользовательских remote и без push.

`--diff` также запускает `DiffVersionChecks.cs` (стабильные IDs, base/scope/restart, same-mtime edits, честная MetadataOnly граница) и `RecreatedDiffChecks.cs` (committed/staged deletion + exact/text/empty/binary/large restoration, отсутствие дубликатов, реальный hook control, неизменные index/HEAD/config/files). Evidence — `diff-version-result.json` и `recreated-diff-result.json` в уникальной fixture. Версии и reconciliation сами не добавляют комментарии или approval gates.

После штатного полного обновления, read-only installed smoke:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId task-git-comments-73e4c9 -Command 'node tests/TaskGitStatusSmoke/registry-live.mjs; if ($LASTEXITCODE -eq 0) { node tests/TaskGitDiffSmoke/browser.mjs --live }'
```

Registry/API scenario (own real Git/SQLite/HTTP fixture, no browser required):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId task-git-comments-73e4c9 -Command 'dotnet run --project tests/TaskGitStatusSmoke -- --registry'
```

Он проверяет inventory, явные connections, Unknown != Connected, idempotency/concurrent/restart/history, удалённые/пересозданные/detached/locked/prunable/foreign объекты, лимит, ownership/CSRF и неизменность Git/workflow. `--registry --create --diff --browser` добавляет API-создание и прежний Chrome Diff scenario. Все Git-изменения тестовых branch/worktree принадлежат только уникальной fixture в artifacts, не настоящим проектам.

Creation scenario отдельно:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId task-git-comments-73e4c9 -Command 'dotnet run --project tests/TaskGitStatusSmoke -- --create'
```

`CreationChecks.cs`: точный старый SHA при новом origin и replace-ref, чистый checkout/no upstream, существующие refs/files/dirs/stale registrations, входы/ownership/CSRF, hooks override с реальным control, реальный блокирующий smudge + concurrent replay + HTTP cancellation, отказ SQLite confirmation через fixture-only trigger, prepared interrupted intent, restart/history. Сохраняет `creation-result.json` и `blocking-smudge.mjs` внутри уникальной fixture. Prepared intent не выдаётся за фактический crash experiment.

Installed registry — только GET, без записей в пользовательский реестр и без fetch:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId task-git-comments-73e4c9 -Command 'node tests/TaskGitStatusSmoke/registry-live.mjs'
```

Сценарий сверяет реальный task registry с независимыми read-only Git-командами, проверяет historical creation provenance, GET creation receipts/history/schema/no-store и foreign-task404. Он не доказывает live connect/create над пользовательскими задачами: mutations проверяются изолированной fixture. Результат — `artifacts/task-git-status/registry-live/result.json`. Chrome запускается видимо и развёрнуто; live UI-сценарий блокирует API mutations и не выполняет fetch. Его результат — `artifacts/task-git-diff/live/diff-browser-result.json`.
