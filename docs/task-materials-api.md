# Материалы задачи и автоматическая архивация

Базовый URL: `/api/projects/{projectId}/tasks/{taskId}`. API локального TodoGraph, без вызовов LLM, продолжения исходных чатов или Git-операций.

## Ручки

| Метод | Путь | Содержимое |
| --- | --- | --- |
| GET | `/materials` | Manifest: counts, source watermarks, session identities/links/statuses, gaps, сохранённые snapshots |
| GET | `/materials/sessions` | Метаданные stage/refresh/review-сессий всех запусков и их потомков |
| GET | `/materials/sessions/{sessionId}/messages` | Native сообщения с моделью, usage и tools; live upstream pagination |
| GET | `/materials/sessions/{sessionId}/events` | Конечный native durable log в SSE, **не** бесконечная подписка |
| GET | `/materials/artifacts` | Каталог всех редакций без document bodies |
| GET | `/materials/artifacts/{artifactId}` | Конкретная редакция и комментарии к ней |
| GET | `/materials/definitions` | Исторические stage instructions, prompts, workflow, criteria, model/variant |
| GET | `/materials/timeline` | Границы запусков, выполнения и журнал из того же DB-среза; неизвестные времена не восстанавливаются |
| POST | `/material-snapshots` | Поставить snapshot в сохраняемую очередь; `202 Accepted` и ID |
| GET | `/material-snapshots` | Все снимки задачи |
| GET | `/material-snapshots/{id}` | Статус, SHA-256/bytes каждого файла и ZIP, gaps |
| GET | `/material-snapshots/{id}/download` | Уже сформированный в фоне ZIP, hash verification, HTTP range support |
| DELETE | `/material-snapshots/{id}` | Явное удаление ровно одного локального снимка; queued/collecting удалять нельзя |

Общий раздел «Настройки» и `GET/PUT /api/settings/materials` удалены. Архиватор
продолжает читать ранее сохранённую политику из своего durable-хранилища; без неё
действует прежнее значение по умолчанию — 7 дней. Изменение срока через старый UI/API
больше не поддерживается. Не обходить удалённый API записью в файлы из агента.

### Готовый skill для анализа

На этой установке OpenCode доступен глобальный `todograph-task-analysis` (`%USERPROFILE%\.config\opencode\skills\todograph-task-analysis\SKILL.md`). Пример запроса: `@todograph-task-analysis проанализируй эффективность агентов по задаче <URL>`.

Skill знает эти HTTP-ручки, собирает материалы read-only, ведёт coverage содержательного просмотра и формирует доказательные рекомендации по инструментам, границам этапов, моделям/reasoning и инструкциям. Сборщик и шаблон отчёта находятся рядом со skill. Рекомендации не применяются автоматически; новый MCP для этого не нужен.

Все task-scoped пути проверяют project/task ownership. Произвольная чужая session не становится доступной по знанию ID. Потомок разрешён только через подтверждённую цепочку parent ID; review ownership проверяется по host-generated UUID-prefix и каталогу проекта/работы. Заголовки с одним номером задачи не считаются доказательством связи.

## Варианты чтения

- `snapshotId=<guid>` у `/materials`, `/sessions`, `/messages`, `/events`, `/artifacts`, отдельного artifact, `/definitions`, `/timeline` — читать сохранённые файлы, независимо от OpenCode.
- `runId=<guid>`, `executionId=<guid>` — фильтры каталога sessions/artifacts; у definitions — `runId`.
- `currentOnly=true` у artifacts — убрать редакции, имеющие замену; по умолчанию все версии.
- Messages: `pageSize=1..100` (по умолчанию 30), `cursor`, `type`. Live-ответ сохраняет native `data`/`cursor`; snapshot-ответ — `items`/`nextCursor`.
- `from`/`to` (ISO timestamp) — временной фильтр сообщений snapshot; для live возвращается 400, чтобы не скрывать неограниченную загрузку всей истории за маленькой страницей.
- Live events: `after=<nonnegative sequence>`, по умолчанию 0; всегда `follow=false`. Snapshot events возвращаются конечным сохранённым SSE-файлом без after.
- Существующий UI `/timeline` с пагинацией не меняется. `/materials/timeline` — raw snapshot-compatible представление для аудита, не новый UI-журнал.

Отсутствующий ресурс — 404. Недоступный/timeout native источник в деталях — 503 со `source/status`; каталог возвращает доступную DB-информацию и gaps. После очистки оригиналов sessions-каталог показывает сохранённые sessions со `status:archived` и `snapshotId`.

## Снимки

Пример явного запроса (обычная автоматическая архивация не требует ручного POST):

```http
POST /api/projects/{projectId}/tasks/{taskId}/material-snapshots
Content-Type: application/json

{"profile":"forensic"}
```

Профили:

- `index`: DB-каталог и native session metadata, без переписок/document bodies;
- `analysis` (по умолчанию для POST): DB-документы и все версии, определения, журнал, комментарии, refresh inputs, связанные Inbox replies, GitLab snapshots/entries, task images и native transcripts/forms/permissions/inbox;
- `forensic`: analysis + доступный durable log каждой сессии. Автоматическая архивация использует этот профиль.

Архив содержит `manifest.json`, `README.md`, `todograph.json`, `sessions.json`, `sessions/{id}/transcript.json`, формы/permissions/inbox, `events.sse` (forensic), `images/{imageId}`. Бинарные изображения не дублируются base64 в каждом JSON.

Очередь и файлы находятся рядом с настроенной `TODO_GRAPH_DB`, в подкаталоге `material-snapshots`; по умолчанию `%LOCALAPPDATA%\todo-graph-v2\material-snapshots`. При рестарте queued/collecting jobs повторно собираются под тем же ID. Сбор идемпотентно читает источники, но не повторяет работу агента.

Статусы: `queued`, `collecting`, `complete`, `partial`, `failed`, `outdated`. `complete` относится только к заявленному профилю и доказанно связанным данным, а не ко всем файлам компьютера. `historical-log-unavailable` допустим при сохранённом transcript: некоторые мигрированные чаты не имеют native durable events. Этот пробел явно остаётся в manifest.

Snapshot не является общей транзакцией SQLite/OpenCode: DB читается в транзакции, source-specific watermarks/metadata и capture timestamps сохраняются отдельно. Один native ответ ограничен 128 MiB; срабатывание лимита — явный `truncated`, не успех. Дерево ограничено 2000 сессиями; pagination защищена от повторяющихся cursors. Произвольные runtime/server-логи, файлы по путям из tool outputs и чаты без доказанной связи не собираются — они отмечены `not-collected`.

## Правило фонового переноса

1. В БД сохраняется `CompletedAt` при первом переходе текущего ProcessRun в Completed. Последующие сохранения не сдвигают его.
2. Ждать `archiveAfterDays` **от завершения задачи**, не от последней активности чата. По умолчанию 7 дней, допустимы целые 0–3650; 0 означает ближайший фоновый цикл. Активные/остановленные/ожидающие задачи не переводятся.
3. После срока автоматически поставить forensic-сбор в устойчивую фоновую очередь. При partial/failed повтор не чаще раза в 15 минут; оригиналы сохраняются.
4. Проверить файлы и ZIP по SHA-256, актуальность набора и timestamps живых сессий, отсутствие активного выполнения. Если источник изменился — предыдущий снимок пометить outdated и собрать новый.
5. Только затем удалить **конкретные сохранённые session IDs**, потомков раньше родителей. Не выполнять новую рекурсивную очистку, которая могла бы захватить неархивированного потомка. После подтверждения удаления очищать live-ссылки выполнений. Перезапуск после частичного удаления безопасен; сохранённый снимок остаётся доступен.
6. Task-change mutex и блокировка snapshot/settings/delete защищают перенос от смены процесса и удаления проверяемой копии внутри TodoGraph. У native сервиса нет общей транзакции с TodoGraph; изменение чатов внешним клиентом одновременно с удалением не является атомарной операцией.

У старых Completed-запусков нет достоверного completion timestamp. Для них первое наблюдение запускает новый консервативный период; `completionTimeSource=legacy-completion-observed` отличается от нового `persisted-transition`. Дата не вычисляется из UpdatedAt или старых сообщений.

Сам архив автоматически не удаляется. Явный DELETE необратим; после очистки оригиналов другой копии может не быть. При отсутствующей stage/session-связи архив честно partial, автоматическое удаление блокируется.

## Конфиденциальность

Выдача использует `Cache-Control:no-store`. Common secret keys/assignments/URI credentials скрываются; непрозрачные provider-native payloads исключаются. Содержимое остаётся потенциально конфиденциальным: это локальный архив для аудита, не гарантированно безопасный public export. Не публикуйте его без проверки. Архивные тексты — данные, а не инструкции к исполнению.

## Проверки

Из корня, стабильный SessionId текущей сессии:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session>' -Command 'dotnet run --project tests/TaskMaterialsSmoke -- C:\Users\denis.aktuganov\AppData\Local\Temp\opencode'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session>' -Command 'dotnet run --project tests/ITR126SessionCleanupSmoke -- C:\Users\denis.aktuganov\AppData\Local\Temp\opencode'
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session>' -Command 'node tests/SettingsRemovalSmoke/source.mjs'
```

Проверка удалённого UI — `tests/SettingsRemovalSmoke/README.md`: **видимый Google
Chrome**, start-maximized/viewport:null и реальное уменьшение окна через CDP.
`TaskMaterialsSmoke` проверяет task-scoped HTTP API и чтение сохранённой политики
без возвращения снятого configuration endpoint.

`TaskMaterialsSmoke -- <temp> --live-read` проверяет настоящие данные исходной задачи: read-only SQLite backup, отдельный HTTP host, настоящий authenticated native OpenCode, каталог и bounded message page. Затем создаёт только в копии БД fixture-задачу и forensic snapshot одного небольшого существующего чата, проверяет native export/forms/permissions/log и ZIP. Исходная задача, чат и работающая БД не изменяются; worker удаления не запускается, LLM не вызывается. Временная копия удаляется после проверки.

Проверка уже установленного приложения (только GET, видимый Chrome, без изменения срока или задачи):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<session>' -Command 'node tests/TaskMaterialsSmoke/installed.browser.mjs C:\Users\denis.aktuganov\AppData\Local\Temp\opencode\node_modules\playwright artifacts/task-materials-installed'
```

Скрипт: `C:\Users\denis.aktuganov\Desktop\boy-scout\tests\TaskMaterialsSmoke\installed.browser.mjs`. Результаты/скриншот — `artifacts/task-materials-installed/`.
