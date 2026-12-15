# Файловые комментарии задачи

Пассивные замечания TodoGraph к **целому файлу или одной строке** из Diff. GitWorkspaces остаётся read-only источником Git-снимка и не хранит task comments. Данные находятся в `task_file_comments` существующего TodoGraphDbContext.

## Что доступно на этом шаге

API сохранения/чтения, неизменяемый серверный контекст, task history, idempotent replay и UI whole-file/single-line notes под файлом. Отдельный explicit submission API передаёт выбранные замечания в ReviewFeedback обычного режима, с ответами по тем же ID через ReviewResolution. **Диапазоны, UI выбора/передачи и новые approval gates ещё не подключены.** Сохранение заметки не продолжает процесс и не означает принятие результата. Агент не получает новый tool или grant для самостоятельной передачи; tool-driven submission явно недоступен.

История принадлежит задаче. Исходный run ID — контекст, не cascading owner: замена процесса/worktree не переписывает старую запись и не переносит её автоматически на новую редакцию. Архивная задача остаётся доступной для чтения; новую заметку в архив добавить нельзя.

## В интерфейсе Diff

- Кнопка **«Комментарий»** под Diff файла открывает одну text-only форму там же, с полным path и исходной версией. Она доступна и для binary/empty/unavailable file; неподдержанные вложения не показываются. Сохранение — только заметка, не задание агенту.
- Номер строки **«Было» / «Стало»** — кнопка для замечания к старой/новой стороне. Context можно адресовать с любой стороны; added только New, deleted только Old. Форма и сохранённая заметка под файлом показывают сторону, исходный номер и server-read текст строки. Headers/EOF/omitted context не selectable, строки длиннее8000 символов — whole-file comment.
- Сохранение остаётся под файлом. После подтверждения replay открывается его файл даже вне прежнего filter/batch; если файла уже нет в Diff — историческая заметка. **«Вернуться к черновику»** показывает сохранённый draft, но ничего не отправляет. При отсутствующем файле или открытой общей истории форма располагается ниже инструмента, не над ним. У всех представлений один VM/outbox, только один textarea.
- **«История комментариев к файлам»** свёрнута по умолчанию и остаётся доступна при пустом/недоступном Diff. Метаданные последних 50 заметок загружаются при открытии Diff, не всей задачи. Прежние страницы загружаются явно; счётчик относится к загруженной истории. Кнопка счётчика у файла открывает историю его исходного пути; другой путь/rename не приписывает старые замечания новой редакции автоматически.
- История различает совпадение версии, другой run, другую редакцию, отсутствие в текущем Diff и невозможность подтвердить bytes. **«Исходная версия и Diff»** отдельно загружает один сохранённый patch/context. Совпадение версии не является человеческим принятием.
- Черновик переживает переключение вкладок и перечитывание Diff. После409 старый Diff помечается неактуальным; текст/target не переписываются. Для WholeFile после перечитывания только явное **«Использовать показанную версию файла»** переносит draft на текущую редакцию/run. Для DiffLine такой кнопки нет: нужно заново нажать номер строки того же файла в текущем Diff. Текст замечания сохраняется, но старый номер не переносится автоматически. Другой новый target при непустом обычном draft не заменяет его без save/cancel.
- Неизвестный исход (потеря сети, 408/429/5xx и неподтверждённая квитанция) фиксирует payload/RequestId и блокирует edit/новый target. **«Проверить и повторить сохранение»** повторяет исходный запрос. У восстановительной проверки 400/403/404 могут возникнуть до чтения старой квитанции, поэтому они не сбрасывают ранее неизвестный исход.
- Pending payload хранится в `sessionStorage` для перезагрузки **той же вкладки**, без автоматического POST. Полное закрытие вкладки/браузера этим механизмом не покрывается; не обещать cross-tab recovery. До POST ошибка записи storage останавливает отправку. При повреждении сохранённой отправки сначала проверить историю, затем явно подтвердить сброс локальной записи; сброс не создаёт и не пересылает комментарий.
- Неподтверждённая отправка, повреждённое восстановление и требующая перепривязки версия отмечаются компактным индикатором на вкладке **Diff**, в том числе когда открыт другой раздел задачи. Индикатор не меняет workflow и не является отправкой агенту; он ведёт к конкретному требуемому действию в форме.

## API

Общий префикс: `/api/projects/{projectId}/tasks/{taskId}/git/comments`. Те же loopback/same-origin и `Cache-Control:no-store` guards, что у task Git API. Project/task scope определяется адресом и серверным проектом; body не может заменить repository/path/base/patch.

### Передача выбранных замечаний во внутреннее ревью (обычный режим)

`POST /review-submissions` относительно общего префикса:

```json
{
  "requestId": "<новый UUID явной передачи>",
  "expectedRunId": "<текущий run UUID>",
  "stageExecutionId": "<текущее execution UUID>",
  "interactionId": "<текущее pendingInteractionId UUID>",
  "commentIds": ["<сохранённый Comment ID этой задачи>"]
}
```

- 1–20 уникальных непустых Comment ID; неизвестные поля запрещены. Сервер принимает только текущий `WaitingForUser` и workflow с `requiresApproval:true` и nonapproval action `feedbackDocumentType:EngineeringDecisions` (default internal review). Обычный вопрос разработки не подходит. Архив/сменившийся run/wait и tool-driven отклоняются до изменений.
- Передаются только выбранные original text/target/patch. Допустимы записи до запуска/из прежнего run: получатель — текущий run, оригинал не меняется. `targetKind:WholeFile` либо `DiffLine`, `applicability:NotChecked`. У DiffLine `original.target.line` содержит сторону, номер **исходного файла**, не patch ordinal, и server-read текст строки. Передача **не** подтверждает актуальность старой версии, полноту/неизменность MetadataOnly/binary или доступность текущего worktree. Нет fetch/Git writes. Агент проверяет применимость в рамках этапа, а при недоступности сообщает ограничение.
- Полный feedback до 1 MiB UTF-8. Превышение — 400, без обрезки и изменений; выбрать меньший пакет. Нельзя незаметно заменить original patch текущим или передать fake Markdown comment ID.
- Host записывает `ReviewFeedback` с настоящими file Comment ID, user response для текущего этапа и immutable receipt **в одной DB transaction**. Квитанция: `requestId, runId, stageExecutionId, interactionId, feedbackArtifactId, commentIds, submittedAt`. Это доказательство сохранённой передачи, не native delivery, завершения, разрешения замечаний или человеческого approval.
- Exact request + тот же RequestId возвращает исходную квитанцию, даже после resume/archive/process replacement/restart. Изменение любых аргументов/порядка Comment IDs с прежним ID — 409. При неизвестном ответе/5xx не создавать новый UUID, повторять точный запрос либо прочитать `GET /review-submissions/{requestId}`. GET — 404 при отсутствии квитанции; он не возобновляет процесс и не доказывает окончательный исход ещё выполняющегося POST.
- 400 — invalid/unknown/foreign selection, размер пакета; 404 — чужой project/task; 409 — изменённый wait/run, архив, неподдержанный mode/stage, RequestId mismatch; 503 — storage failure. Смена run или отказ до lookup не должны заставлять потребителя отбрасывать ранее неизвестную отправку. Read receipt/replay сохраняют task ownership.
- Агентские initial/resume system instructions и recovery envelope объясняют historical WholeFile/DiffLine evidence, запрет auto-retarget строк, exact ID responses, unavailable fallback, scoped routes и отсутствие approval. Обычный worker доставляет host feedback edition до work turn; продолжение — только новые editions. Recovery использует проверенный полный context, не старое noReply сообщение. Незатронутый tool-driven режим не получает эти возможности.
- `ReviewResolution` может объединять Markdown и file Comment IDs, запрещает неизвестные IDs/потерю прежних ответов. Planned/NeedsClarification не считаются завершением. Новые server-side gates «все ответы завершены + human acceptance текущего Diff» остаются отдельным шагом; текущая защита approval всё ещё Markdown-only. Не заявлять полный controlled code-review цикл готовым.

UI пока только сохраняет notes; history badge нейтрален («Сохранённая заметка»), поскольку API-передача может произойти отдельно. Selection/receipt/resolution UI будет добавлен отдельно.

### POST

```json
{
  "requestId": "<новый UUID отправки>",
  "expectedRunId": "<текущий ProcessRun UUID или null, если процесса нет>",
  "fileId": "<точный Id файла из GET git/diff>",
  "expectedVersion": {"id": "v1:<64 hex из file.version>", "kind": "ContentFingerprint"},
  "text": "Замечание ко всему файлу"
}
```

- Текст 1–8000 символов, внешние пробелы обрезаются. Неизвестные поля body отклоняются; вложенная version используется только для сравнения, а не как авторитетный server target.
- Необязательное `line: {"side":"Old"|"New", "number":1}` выбирает **одну строку**. Отсутствие/null сохраняет прежний WholeFile смысл. Number — положительный int32 номер файла на выбранной стороне, не ordinal patch. Line допускается только для Text+ContentFingerprint и реально присутствующей content строки server-read hunk, до8000 символов без терминатора EOL. Нет клиентского path/line text; unknown nested fields отклоняются. Target.line дополняется серверным text, headers/EOF/omitted/binary/empty/MetadataOnly отклоняются400.
- Сервер перечитывает текущий task Diff **без fetch**, находит exact file ID/version и сохраняет собственные baseRef/SHA, observedAt, snapshot version, исходный run и file path/oldPath/status/source/kind/limitation/version. Текстовый patch сохраняется ровно в пределах reader; binary/large скрытые bytes не сохраняются.
- Сравнивается версия выбранного **файла**, а не человеческое принятие всего Diff. Сохранённый snapshot version относится к серверной перепроверке; он не означает, что пользователь просмотрел или одобрил остальные файлы. Base SHA — точная локальная origin-база наблюдения, не обещание свежего состояния remote. ObservedAt — время чтения, не fetch time.
- MetadataOnly допустим для заметки о наблюдаемом файле, но не доказывает неизменность его bytes. Историческая запись не становится «актуальной» только из-за совпавшего metadata ID. ContentFingerprint тоже не означает показанного/проверенного человеком binary или недоступного текста.
- Успех: 200, Comment ID, нормализованный текст, createdAt, target и patch. Новый Comment ID выдаёт сервер; он отделён от RequestId отправки.
- 400: некорректный body/текст/version; 404: нет своего project/task; 409: run изменился, файл исчез/изменился, Diff недоступен, задача архивна или RequestId использован с другими аргументами. При stale conflict перечитать Diff и проверить применимость текста, не подменять version автоматически.

RequestId действует внутри задачи. Тот же ID + исходные нормализованные аргументы возвращают **первую сохранённую запись**, даже если файл/worktree/run уже изменён или недоступен. Новый текст/target — новый запрос только после явного действия потребителя. При потере ответа/503 повторять тот же RequestId и исходные аргументы; не создавать дубликат новым UUID.

Для DiffLine в replay сравниваются также side/number; тот же RequestId нельзя превратить из WholeFile в DiffLine или переназначить другой строке. Старые TargetJson без line читаются как WholeFile, схема таблицы не меняется. server-read line text и исходный patch immutable, текущая применимость — отдельное наблюдение.

Git/FS и SQLite не образуют общей транзакции. Target означает перепроверенное наблюдение; внешний редактор может изменить файл сразу после чтения. SQL insert атомарно перепроверяет текущие task/run/архивность, не записывает весь worker snapshot, и сохраняет заметку + UpdatedAt одной короткой транзакцией. Unique task/request key обеспечивает append-once при конкурентных запросах.

### GET истории и детали

- `GET ?before=<cursor>` — до 50 последних заметок, `items` и `nextBefore`; отсутствие cursor означает начало. Следующая страница использует возвращённый cursor без конструирования по времени/UUID. Курсор основан на sequence, поэтому одинаковые timestamps не теряют записи.
- История содержит текст и target metadata **без patch**, чтобы не пересылать десятки больших Diff. `GET /{commentId}` загружает одну заметку вместе с сохранённым patch; чужой/неизвестный ID → 404.
- GET не вызывает Git и не требует доступного worktree. Исчезнувший из Diff файл и смена процесса не уничтожают историю. Текущую применимость потребитель должен проверять отдельно; старые номера строк не переносятся автоматически.

## Проверки

Из корня, только через общий verify lock:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId task-git-comments-73e4c9 -Command 'dotnet run --project tests/TaskGitStatusSmoke -- --diff --comments; if ($LASTEXITCODE -eq 0) { dotnet build BoyScout.sln }; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/ModuleArchitectureSmoke }; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/AppHostSmoke }'
```

`FileCommentChecks.cs` — isolated real Git/HTTP/SQLite: immutable original detail, stale/missing-file rejection, missing-worktree read/replay, ordinary and metadata-only files, exact request replay/concurrency/restart, no-run task and genuine domain/repository refresh, atomic archive/run races после реального Git read, ownership/CSRF, bounded history and own migration up/down/up. Paging rows и race mutations помечены как fixture-only; не выдавать их за пользовательские действия.

После штатного полного обновления:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId task-git-comments-73e4c9 -Command 'node tests/TaskGitStatusSmoke/registry-live.mjs; if ($LASTEXITCODE -eq 0) { node tests/TaskGitDiffSmoke/browser.mjs --live }'
```

Installed smoke использует только GET, проверяет доступность новой истории/no-store/ownership и Git/Chrome сценарий. Он не создаёт комментарии и не запускает агента на реальных пользовательских задачах. Nonempty POST/история и сохранение через UI доказываются isolated fixture; установленная форма дополнительно открывается и отменяется без отправки.

## Проверка UI и повторный запуск

Сохраняемый E2E — `tests/TaskGitDiffSmoke/file-comments-browser.mjs`. Запускается только на уникальной real Git/HTTP/SQLite fixture и отказывается менять файлы вне её GUID-каталога. Настоящие UI POST, native Git stale edit, исходный historical patch, file disappearance, binary/empty/large notes, actual server commit + lost HTTP response + reload/same-ID retry проверяются отдельно от контролируемого empty-Diff UI response и quota/corrupted browser-storage cases.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId task-git-comments-73e4c9 -Command 'npm.cmd run build:todo-graph; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/TaskGitStatusSmoke -- --diff --comments --browser --comments-browser }'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId task-git-comments-73e4c9 -Command 'node tests/TaskGitDiffSmoke/file-comments-vm.cjs'
```

Chrome видимый, `--start-maximized`, `viewport:null`; отдельные wide/narrow/125% checks сохраняют размеры/вычисленные шрифты и screenshots в уникальной fixture вместе с `file-comments-browser-result.json`. E2E не выполняет agent actions; before/after workflow и фактические API writes сверяются. VM tests на текущих Angular/esbuild проверяют отрицательные recovery/paging branches и **не заменяют** реальный E2E.

Single-line E2E — `tests/TaskGitDiffSmoke/inline-comments-browser.mjs`, вызывается через fixture runner:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId task-git-comments-73e4c9 -Command 'npm.cmd run build:todo-graph; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/TaskGitStatusSmoke -- --diff --comments --inline-browser }; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/TaskFileReviewSmoke }'
```

Проверяет реальные old/new/context/renamed/deleted/EOF координаты, inert markup, stale с новым явным выбором строки, lost reply+reload+exact payload replay, клавиатуру и narrow/125%. `InlineValidatorChecks` отдельно исполняет production validator (без нового публичного testing API) на multi-hunk/zero-count/CRLF/truncated/duplicate/omitted/long-line negatives. ReviewTransportChecks проверяет действительные pre-work initial/resume/recovery payload и policy, не вызывает настоящую модель.

Если менялся только UI, штатная поставка без API restart: `npm.cmd run deploy:todo-graph-ui -- -SessionId task-git-comments-73e4c9`. После неё `node tests/TaskGitDiffSmoke/browser.mjs --live` через verify wrapper проверяет историю и открывает/отменяет пустую форму в установленном приложении **без POST**. Сохранение пользовательских замечаний installed smoke намеренно не выполняет.

Single-line API требует полного штатного обновления: `npm.cmd run update:todo-graph -- -SessionId task-git-comments-73e4c9`; одной static поставки недостаточно. Installed read-only smoke открывает/отменяет обе формы под файлом, не сохраняя реальные пользовательские замечания.

## Проверка explicit submission API

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId task-git-comments-73e4c9 -Command 'dotnet run --project tests/TaskFileReviewSmoke; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/RecoveryAssessmentSmoke }'
```

`tests/TaskFileReviewSmoke` создаёт отдельные native Git/SQLite/HTTP fixtures: реальные notes/selected original context, исчезновение файла, ownership/CSRF/wait/stage/mode, exact-payload receipt/restart/replacement/parallel, принудительный сбой последней receipt insert с полным rollback, миграция up/down, mixed Markdown/file IDs. Реальный worker и native HTTP client проверяются через контролируемый транспорт: данные должны быть доставлены **до** работы нового чата и продолжения того же чата. Это не вызов настоящей модели и не доказательство исправления пользовательского кода.

`RecoveryAssessmentSmoke` дополнительно проводит host file feedback через настоящий assessment capture → authorization → worker recovery dispatch и проверяет исходные данные/ID и policy в сохранённом pre-work envelope. Это отдельная recovery fixture, не утверждение об end-to-end вызове реальной модели после ремонта.

API/schema требуют полного штатного обновления: `npm.cmd run update:todo-graph -- -SessionId task-git-comments-73e4c9`. После него `node tests/TaskFileReviewSmoke/installed.mjs` через wrapper читает новую receipt table (неизвестный RequestId → 404/no-store) и проверяет отказ заведомо невалидного POST с синтетическими нулевыми IDs **до изменения данных**. Настоящие submission/agent turns в пользовательских задачах установленного приложения намеренно не создаются.
