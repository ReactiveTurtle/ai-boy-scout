# Рабочее пространство репозитория

## Самостоятельный worktree

Проект в новой навигации — локальный Git-репозиторий. `/projects/{projectId}` открывает список фактических worktree из Git, включая основную рабочую копию. Создание задачи, привязки или ProcessRun не требуется. Список не выполняет fetch и не присваивает происхождение/авторство найденным объектам.

Кнопка «Открыть worktree» ведёт на `/projects/{projectId}/worktree?directory=<path>`. Там видны текущая ветка/detached HEAD, dirty/conflicts/незавершённая Git-операция. Diff открывается сразу: **Unstaged** — index → working files, включая untracked; **Staged** — HEAD → index, без примеси последующих изменений файлов. Один файл может присутствовать в обоих видах. До первого коммита staged показывает добавления относительно пустого дерева. Выбор хранится в URL `&changes=staged|unstaged`, по умолчанию unstaged. Назначения базы и fetch-кнопки нет; старый `base` в URL не используется.

Просмотр не переключает HEAD/ветку, не меняет index, содержимое файлов, tracking, процесс или сохранённые ассоциации. Missing/foreign/non-Git/unregistered/nested directory отклоняются при новом server-read. Каталог — адрес текущего наблюдения, **не** постоянный ID и не свидетельство прежней идентичности после delete/recreate. История ревью хранится по repository + нормализованному адресу worktree, без TaskId/RunId.

## Каталог worktree

Шапка и строки компактны; длинные ветки/пути сокращаются визуально, полное значение доступно в tooltip и копировании. Основная копия выделена зелёным. Поиск без учёта регистра ищет подстроку в ветке (включая номер задачи), пути и HEAD; поиск, фильтры и сортировка не вызывают Git/HTTP. Состояния объединяются через OR, тип — через AND. Пустой выбор состояний означает «Все». Primary остаётся первой **среди подходящих строк** при каждой сортировке, но может быть исключена поиском/фильтром. Даты неизвестных коммитов идут в конце.

Сначала загружается лёгкий inventory, затем подробные состояния. При повторном обновлении предыдущие подробные данные остаются до успешного ответа; ошибки не стирают список/настройки. Одновременный refresh не дублируется. Неизвестный status не считается clean, а отсутствие upstream — ahead=0. Количество файлов включает untracked отдельно, staged rename считается одним файлом. Ahead/behind — фактический upstream из **локальных refs**, не выбранная origin-base и не свежая проверка сервера. Fetch и настройка tracking не выполняются.

Для status нового каталога задаётся только invocation-local `-c core.longpaths=true`, без записи Git config: обычное чтение на Windows способно вернуть exit=0 и ложные изменения, пропустив пути >260 символов. Любой непустой stderr status делает summary неизвестным, а не точным clean/count. Native fixture покрывает untracked файл в длинном пути и отказ production parser принимать warning-only partial observation. Сохранённый read-only эксперимент — `tests/WorktreeCatalogSmoke/long-paths.mjs` (под verify wrapper), результаты — `artifacts/worktree-catalog/installed/long-paths.json`.

Меню использует browser Popover API: Tab/Enter, Escape, клик снаружи; положение ограничено окном, resize закрывает меню. Копирование сообщает результат/ошибку. Explorer доступен только при capability Windows и существующем зарегистрированном корне; сервер повторно проверяет принадлежность. Успешный ответ подтверждает dispatch процесса, не появление окна перед человеком. Создание/удаление из каталога пока не поддерживаются: кнопки скрыты, автоматического prune/delete нет.

## Замечания и обработка ИИ

- Diff и «Замечания» — два представления одних обсуждений. Комментарий к файлу/строке фиксирует вид изменений, исходную сторону Old/New, номер строки файла, server-read текст, patch и версию. Исходный контекст не переписывается при изменении файла или исчезновении worktree.
- Список страницами по 50; счётчики относятся ко всему адресу. Закрыть/открыть заново может человек, с revision и RequestId. Ответ ИИ не означает исправление или закрытие.
- «Обработать все открытые» фиксирует все открытые ID на момент старта, независимо от загруженной страницы. Новые комментарии ждут следующего пакета. Более 200 открытых — явный отказ всему запуску. Контекст отдельного замечания >64 КиБ — явная техническая ошибка этого ID, без усечения/отправки.
- Модель и режим выбираются отдельно от профиля процесса. Агент read-only: анализирует исходное замечание и текущий контекст, захваченный сервером; отвечает предложением, вопросом или блокировкой. Код не меняется и проверки агентом не запускаются.
- Jobs/items и native фазы сохраняются, runner использует lease. Неизвестный исход создания чата или native input не повторяется автоматически; показан технический отказ, замечание остаётся открытым. UI сохраняет исходный RequestId в sessionStorage; при потере ответа повторяет именно исходную отправку.
- Совпадение версии — свидетельство наблюдённых bytes, не approval и не полное ревью бинарного/недоступного кода. MetadataOnly не выдаётся за точное совпадение содержимого.

## Совместимость

- Старые задачи доступны в `/projects/{projectId}/tasks`; прямые ссылки `/tasks/{taskId}` не изменились. Старый `?view=archive` корня перенаправляется в список задач с тем же фильтром.
- Описания, комментарии, версии и текущие исполнения не мигрируют и не останавливаются автоматически.
- Task Diff использует тот же общий `shared/git-diff` renderer и read model. Комментарии/редактор передаются task-адаптером через template slots; общий viewer не зависит от Task, ProcessRun или task API.
- Новые описания и запуски принадлежат самостоятельному `RepositoryWorkspace`. Открытие и замечания не создают его: запись появляется только при явном сохранении описания или подключении процесса. `process_runs` и `process_run_history` хранят `WorkspaceId`, legacy `ProjectTaskId` остаётся NULL; запуск имеет ровно одного владельца. Используется прежний runtime, не второй движок.
- Описание необязательно, процесс можно запустить без него. Исходный текст человека хранится в `Description`, уточнение агента — отдельно в `RefinedDescription`. Уточнение не выдаётся за сообщение человека. Изменение текста не переписывает уже отправленные native inputs.
- Процесс — необязательный помощник в существующей папке. Stop/resume/новый процесс сохраняют worktree и контекст. Domain и восстановление из БД закрепляют каталог запуска; результат не может перенести его в другую папку. Старые документы, исполнения и чаты остаются в истории.
- Совпадение адреса со старой задачей показывает ссылку на её историю, но не меняет владельца. Новый процесс отказывается запускаться параллельно активному legacy запуску по тому же адресу. Старые задачи остаются совместимым путём для ранее начатой работы; из исторического списка убраны создание задач и запуск новых процессов.
- Миграции аддитивны относительно legacy данных; обратный переход при наличии workspace-истории/контекста намеренно отклоняется, а не удаляет данные или придумывает задачи. Backfill истории берёт только фактически сохранённого владельца родительского запуска и выполняется отдельной миграцией после SQLite rebuild, не по совпадению путей.
- Legacy `IGitStatusReader`/`IGitDiffReader` сохраняют прежний запрет основной рабочей копии для task-сценария. Новый `IGitWorktreeReader` разрешает primary checkout только для read-only просмотра, используя те же проверки принадлежности и зарегистрированного корня и тот же Diff engine.
- Существующие не-Git проекты не переинициализируются: новый список показывает ошибку Git, старые данные остаются по прежним task URLs. Старые записи/процессы не объединяются по похожему пути или названию. Legacy специфичные supplements/application/recovery-сценарии сохраняются как совместимость, а не копируются в workspace под фиктивным TaskId.

## HTTP API

Префикс `/api/projects/{projectId}/git`:

- `GET /worktrees` → `repositoryPath, observedAt, canOpenFolder, worktrees[{path,exists,head,branch,isMainWorktree,locked,prunable}]`.
- `GET /worktrees?details=true` → тот же inventory + `summary` каждой строки: `state,message,accessible,isDirty,changedFileCount,hasConflicts,upstream,upstreamState,ahead,behind,lastCommitAt,observedAt`. Dirty/counters/date nullable; upstreamState: Ready/None/Missing/Detached/Unborn/Unknown. State Ready означает успешное наблюдение, не доступность upstream. Branch/HEAD, изменившиеся между inventory/status, дают ChangedDuringRead. Общий read ограничен 90 секундами, 4 параллельными проверками по 15 секунд и лимитом Git-output; одновременные detailed reads одного корня объединяются. Отмена одного HTTP-наблюдателя не отменяет read другого.
- `POST /worktrees/open-folder` → `{directory}`; повторная server-проверка зарегистрированного корня без fetch; Windows Explorer запускается через ArgumentList, ответ `{started:true}` — только квитанция dispatch. Неизвестные поля запрещены, foreign/nested/missing paths отклоняются, неподдерживаемая ОС → 501.
- `GET /status?directory=<root>&baseBranch=<branch>` → фактическое Git-состояние. Base необязателен для чтения статуса.
- `GET /changes?directory=<root>&comparison=Staged|Unstaged` → локальный GitDiffSnapshot без базы и fetch. Другие значения → 400. Содержит `comparison`; версии разделены по виду изменений.
- `GET /diff?directory=<root>&baseBranch=<branch>` → существующий GitDiffSnapshot; нет базы/доступа — non-Ready, не придуманный пустой Diff.
- `POST /diff/refresh` с `{directory,baseBranch}` → адресный fetch и Diff. Неизвестные поля body запрещены.

Base `/diff` и `/diff/refresh` сохраняются для совместимости, но самостоятельная worktree UI их не использует.

Префикс `/api/projects/{projectId}/git/review`:

- `GET /comments?directory=<root>&before=<sequence>` — страница, open/total counts и active/latest job.
- `POST /comments` — `{requestId,directory,comparison,fileId,expectedVersion,text,line?:{side,number}}`; сервер перечитывает Git, проверяет версию и адрес строки.
- `GET /comments/{id}` и `GET /comments/{id}/replies?before=<sequence>` — исходный контекст и история ответов.
- `POST /comments/{id}/decision` — `{requestId,expectedRevision,resolved}`.
- `POST /jobs` — `{requestId,directory,model,variant?}`; квитанция содержит точные commentIds.
- `GET /jobs/receipts/{requestId}` — квитанция прежней отправки.

Чужой project → 404. Git directory повторно сверяется при захвате нового контекста; историческое чтение не требует живого worktree. Loopback/same-origin/no-store guards общие с legacy Git API. Неизвестные поля mutation body запрещены. Появление локальных HTTP-маршрутов не выдаёт агентам Git write permissions.

### Необязательный контекст и процесс

Префикс `/api/projects/{projectId}/git/workspace`:

- `GET ?directory=<root>` → `context|null, run|null, history, legacyHistory`. Чтение не создаёт владельца, задачу, исполнение или native chat.
- `POST /description` → `{requestId,directory,expectedRevision,description}`; пустой текст допустим. Revision берётся при начале редактирования, не подменяется фоновой перечиткой.
- `POST /process` → `{requestId,directory,processId}`; создаёт первый запуск либо новый после Completed/Stopped. Ответ — квитанция `{requestId,workspaceId,runId,revision}`.

Команды с RequestId хранят квитанцию в общей транзакции. Точный повтор возвращает тот же результат, другое содержимое с тем же ID отклоняется. Неизвестный исход отправки UI хранит в sessionStorage и сверяет тем же ID/адресом/содержимым, без нового запуска. При переключении worktree поздний ответ не заменяет новый контекст/черновик.

Lifecycle и документы: `/api/projects/{projectId}/workspaces/{workspaceId}/process-run[/continue|user-response|stop|resume|retry|route-choice]`, `/process-run/history`, `/timeline`, `/process-runs/{runId}/...`. Историческое имя route placeholder `taskId` внутри общей регистрации не создаёт Task. Run DTO содержит `workspaceId`, поле default `projectTaskId` не сериализуется. Ответ/форма/ручная связь адресуются точным run/execution/interaction; stop и retry также проверяют ожидаемый запуск (retry — исполнение). Старые кнопки не перенаправляют действие на новый этап. Lifecycle без квитанции автоматически не повторяется при сетевом сбое: сначала перечитывается состояние.

Shared rule-review/rule-checks также доступны через `/workspaces/{workspaceId}`. Scheduler, timing, stage automation и rule dispatch разрешают реального владельца, не требуют строки в `project_tasks`. Для host scripts `TODOGRAPH_WORKSPACE_ID` и `TODOGRAPH_WORK_CONTEXT_ID` содержат workspace ID, `TODOGRAPH_TASK_ID` пуст.

Inbox принадлежит AInbox. Общие workflow bridges публикуют/применяют адресный ответ по прежнему формату wait ID; workspace ID — реальный owner, не новая задача. Native session links и UI feed передают `workspaceId`, не ложный `projectTaskId`; ссылка ведёт в worktree. Выбор маршрута/одобрение идёт через AInbox choice contract и текущие версии документов; сам ответ внешнего канала не является approval. Второй Telegram poller не создаётся.

## Агенты

Канонический контракт reviewer — `RepositoryReviewAgent.Contract`. Он устанавливается через V2 instruction entry `worktree-review` **до** native prompt и перечитывается с сервера; recovery проверяет тот же контракт, deny-all и единственный сохранённый/queued input. SessionManagement создаёт зарегистрированный ChatId и native `metadata.ainbox.createdBy=todograph`; Inbox не дублируется. Посторонние inputs, вложения, инструменты и изменение permissions/контракта отклоняются. Отдельные registered чаты на каждый ID исключают смешение ответов.

Workspace process/stage получает `WorkspaceAgentAccess` **перед** обычной работой и каждым продолжением, включая возобновление: реальный owner, закреплённая папка, общий HTTP Git/review и ограничения. Не вызывать `/tasks/` с workspace ID, не создавать новую папку из-за старой инструкции подготовки, не считать описание обязательной задачей. Контекст worktree не расширяет права, не даёт разрешений на Git writes/запуски/закрытие замечаний. Если HTTP недоступен — сообщить ограничение, без обхода через БД. Result-only recovery сохраняет запрет повторной работы; документные HTTP-инструкции выбирают workspace, а не task route.

## Проверки и повторный запуск

Из `D:\Projects\boy-scout`, через общий lock:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId git-first-workspace-8c47e2 -Command 'npm.cmd run build:todo-graph; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/RepositoryWorkspaceSmoke -- --browser }'
```

`tests/RepositoryWorkspaceSmoke/Program.cs` создаёт уникальные native Git/HTTP/SQLite fixtures в `artifacts/repository-workspace/<UUID>`, без задач/процессов и без push. Browser script: `D:\Projects\boy-scout\tests\RepositoryWorkspaceSmoke\browser.mjs`. Chrome видимый, `start-maximized`, `viewport:null`; narrow задаётся явно через размер окна. Сценарии: main/linked Diff без базы, staged/unstaged, явные review actions с fixture агентом, URL/reload/возврат, semantic font sizes и layout широкого/узкого окна/125%. Native Git, HTTP, persistence, runner и scripted V2 adapter проверяются отдельно внутри host fixture.

`node tests/RepositoryWorkspaceSmoke/view-model.cjs` под тем же verify wrapper проверяет поздние ответы при смене worktree/вида изменений, обновление загруженных страниц замечаний и отсутствие task/process methods у API double. Это компонентная регрессия, не замена native Git/HTTP/Chrome сценарию. Реальная модель с текущим native default (один disposable chat и сохранённый ответ): `dotnet run --project tests/RepositoryWorkspaceSmoke -- --native-live`, также через verify wrapper. Артефакт `native-result.json` отделён от scripted/fake результатов.

Каталог: `D:\Projects\boy-scout\tests\WorktreeCatalogSmoke\browser.mjs`. Повторный isolated native/HTTP/visible Chrome сценарий:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId git-first-workspace-8c47e2 -Command 'npm.cmd run build:todo-graph; if ($LASTEXITCODE -eq 0) { node tests/WorktreeCatalogSmoke/view-model.cjs }; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/WorktreeCatalogSmoke -- --browser }'
```

`--explorer` дополнительно явно dispatch-ит Explorer для isolated clean fixture. Native ветки создаются без tracking; +3/−7 покрываются production parser и отдельно обозначенным browser-only synthetic ответом, не выдаются за результат native upstream. `node tests/WorktreeCatalogSmoke/browser.mjs --live` под verify wrapper проверяет установленный каталог read-only, сравнивая summary с native Git и сохраняя `artifacts/worktree-catalog/installed/`. Доступные в текущих репозиториях upstream/dirty случаи перечислены в browser-result.json; неподдерживаемые данными пути не заявляются проверенными.

Повтор installed catalog Chrome из `D:\Projects\boy-scout`:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId git-first-workspace-8c47e2 -Command 'node tests/WorktreeCatalogSmoke/browser.mjs --live'
```

Итоговый installed smoke 23.11.2026 подтвердил 13 actual worktree, upstream 0/82 и 0/0, nullable None/Missing, dirty counts 1/44 и clean длинного пути; 7 Chrome layouts, без API writes/errors. Actual ahead>0 в установленных данных не встретился, видимое окно Explorer не наблюдалось, Linux не запускался. Отдельный **BSR-000368**: старый `/git/status` (страница worktree/task) ещё может показывать ложные изменения при Filename too long; исправление нового каталога не распространяется на него молча.

Для явно выбранной человеком модели можно передать её ID после `--native-live`, например `--native-live openai/gpt-6.1-sol`. Это меняет только fixture session, не глобальный default. При provider limit/auth error не подставлять другую модель автоматически и не выдавать scripted ответ за успешный real-model тест.

После штатного полного обновления — read-only installed check, блокирующий API mutations:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId git-first-workspace-8c47e2 -Command 'node tests/RepositoryWorkspaceSmoke/browser.mjs --live'
```

Installed check не выполняет fetch/сохранение. Он выбирает readable worktree с непустым локальным Unstaged Diff. Лимиты engine не ослабляются: primary copy с более 500 изменённых файлов остаётся TooManyFiles. Если Ready Diff не найден, проверяются только список/open/status/layout и в `browser-result.json` остаётся `liveDiffChecked:false` — полный live Diff тогда не заявляется. Источник полного контролируемого сценария записи/обработки — isolated native fixture; installed read-only smoke не выдаётся за проверку запуска production job.

Кнопка «Сбросить ширины» удалена из общего Diff renderer по просьбе пользователя. Разделитель, клавиатурное изменение ширины и `todograph:diff-layout:v1` сохраняются. Installed сценарий `tests/RepositoryWorkspaceSmoke/browser.mjs --live` дополнительно проверяет отсутствие кнопки и сохранность ширины после keyboard resize/reload. Последняя проверка: `artifacts/repository-workspace/live/browser-result.json`, width601.45→651.45, liveDiffChecked=true/no writes/errors. Широкий `TaskGitDiffSmoke/panes-browser.mjs` не прошёл отдельный first-wheel assertion (BSR-000369); его полный pointer/scroll/syntax PASS не заявляется.

Структурный сценарий и регрессии (сохраняемый скрипт):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId git-first-workspace-8c47e2 -Command 'powershell.exe -NoProfile -ExecutionPolicy Bypass -File tests/WorkspaceProcessSmoke/verify.ps1 -Browser'
```

`tests/WorkspaceProcessSmoke/browser.mjs` использует видимый Chrome. Native Git/SQLite/production services/shared worker проверяют пустое описание, отсутствие задач, точный start replay, ответ, stop/resume/new run, историю и неизменность Git; ERROR-логи запрещены. Транспорт process-агента scripted, **не реальная модель**. Дополнительные HTTP проверки покрывают форму, адресное одобрение версии документа, manual route и ответы через подставной AInbox contract (без сообщений человеку). MigrationChecks сохраняет активную legacy работу и проверяет backfill/запрет destructive rollback. VM regression — дополнение, не замена runtime/Chrome.

Installed scripts (также внутри invoke-verify): `node tests/WorkspaceProcessSmoke/installed-preservation.mjs --before` перед обновлением создаёт согласованный SQLite backup и снимок неизменяемых данных; без `--before` после обновления сравнивает сохранность. `node tests/WorkspaceProcessSmoke/installed-browser.mjs` открывает описание и каталог необязательного процесса на установленном экземпляре, проверяет wide/narrow/шрифты и запрещает API mutations. Свидетельства — `artifacts/workspace-process/installed/`; это не запуск рабочего процесса на пользовательских данных.

Отдельные ограничения: BSR-000365 — существующая обработка исключения после вычисления завершённого результата требует отдельного исправления; позитивный smoke теперь не пропустит такую ошибку по одному статусу Completed. BSR-000364 ограничивает широкий legacy navigation smoke. Дополнительный ITR093ArtifactReviewSmoke не дошёл до HTTP из-за записи текущей EF-модели в историческую схему (BSR-000366); доступен отдельно через `verify.ps1 -HistoricalArtifactReview`. Старый ITR094 не поддерживает глобальные permission/question routes в transport fake (BSR-000367); дополнительные старые runtime fixtures включаются отдельно через `-HistoricalRuntime`. Их полный PASS не заявляется. Реальная GPT-6.1 Sol проверена для независимого reviewer; это не подтверждение всех вариантов процессов, Telegram/permissions и восстановления инфраструктуры в production.
