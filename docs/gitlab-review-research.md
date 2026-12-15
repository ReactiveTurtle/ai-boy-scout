# Самостоятельное read-only исследование замечания GitLab

Владелец сценария — существующий `gitlab-comments`. В `SessionManagement` добавлена
только общая платформенная граница подключения адресных read-only host tools:
плагин не получает native ID/SDK/transport и не создаёт параллельный реестр сессий.
Это согласованное расширение `ReadOnlyChatRunRequest.Tools`, не общий shell и не
смена режима всех read-only потребителей. Пустой Tools сохраняет deny-all.

## Пользовательский путь и инструкции

Worktree → **Замечания → GitLab: Читать ответ ИИ / Разбор и действия** →
**Разобрать с ИИ** или уточнение существующего разбора. Текущий пакет подключён
через `worktree.remarks`; отдельная вкладка GitLab review — прежний путь и fixtures.
Полный `reply` виден сразу, без краткого reason-пересказа и «Полного разбора».
`recommendation.reason` остаётся метаданными решения/локальной отметки, не вторым
ответом. История и технические ограничения раскрываются отдельно.

Новые jobs7 получают `NativeReviewer.ResearchContract` **до input**. Если снимки
не отвечают на вопрос, агент сначала сам ищет символы, читает объявления/использования,
проверяет переносы и историю. Не просит человека сделать доступный grep/show/read.
Deleted/Changed не доказывают неактуальность: нужен причинный разбор замены или
исчезновения самого решения. Глубина проверки соответствует замечанию; старые
handlers/runtime-тесты не нужны для вопроса о более не существующем разделении состояния.
Уточнение нужно для отсутствующего намерения/значимого решения, Verify — для
конкретного действительно недоступного остатка после исследования. Нельзя выдумывать
проверки, разрешения или доставку обращения. Contracts1–6 восстанавливаются с
прежними неизменными инструкциями и без новых tools; JSON7 совпадает с JSON6.

## Ограниченный инструмент repository

Все пять полей обязательны: `operation`, `revision`, `path`, `query`, `offset`.
Лишние/неверно типизированные аргументы отклоняются. Команд, произвольных URLs,
каталогов, ref names, сетевого fetch и внешнего shell в контракте нет.

- `files` — страницы tracked paths (100), `path` — literal substring.
- `search` — literal поиск по странице из40 tracked файлов, с номерами строк,
  skipped/limited и `nextOffset`. Страницы нужно дочитать для вывода об отсутствии.
- `read` — точный относительный файл, по12000 символов с hash и `nextOffset`.
- `history` — по20 commit/parent SHA + paths/renames, optional literal pickaxe;
  при точном path используется follow. Пустая следующая страница завершает историю.
- `diff` — patch commit либо HEAD→index/working, без textconv/external diff.

Стороны: `published` = закреплённый SHA MR; `head` = закреплённый локальный HEAD;
`index` и `working` различаются; полный SHA разрешён только из предков закреплённых
HEAD/MR. Отсутствующий published object читается GET из настроенного GitLab:
пагинированное дерево и уже существующий безопасный file reader. Другой ref не
подставляется. Неизменяемые списки путей кешируются в пределах запуска.

Tracked files до256КиБ/10000 строк, запрет traversal/.git/absolute paths,
symlink/reparse для working, без обхода в submodule. До100 страниц дерева,
4МиБ/страница,16МиБ всего. До80 tool calls/подключение,30с/операция,
64КиБ/ответ. Ограничение/ошибка не выдаются за полный поиск. Локальные результаты
содержат observedAt/hash: работающая копия может измениться после чтения.

## Платформенные проверки

Использован существующий client-MCP протокол поверх `ClientWebSocket` .NET,
как в действующем host authoring adapter. Нового протокола/сервера/зависимости нет.
Рассмотрен уже используемый в BoyScout.Mcp `ModelContextProtocol`2.2.0:
официальный поддерживаемый SDK, Apache-2.0, совместим с .NET10. Его штатные
транспорты — stdio/HTTP/SSE, не OpenCode client-MCP WebSocket; здесь всё равно
понадобился бы custom transport. Для узкого адаптера выбран существующий подход
host, без переноса MCP server hosting/dependencies в SessionManagement. Это не
новая общая реализация MCP SDK; расширение протокола за пределы нужных методов
потребует повторного выбора SDK. Источники: официальный
[SDK](https://github.com/modelcontextprotocol/csharp-sdk) и
[транспорты](https://csharp.sdk.modelcontextprotocol.io/v2/concepts/transports/transports.html).
Tool callbacks — доверенный in-process код, не sandbox: плагин отвечает за read-only
семантику и проектные границы. Сервис независимо проверяет registered ChatId,
directory, canonical instructions/model, единственный адресный input и точные
permissions: deny-all + только имена этого подключения. Native read/bash/прочие MCP
не разрешаются. `_meta` caller сверяется до callback. Перед/после каждого чтения
проверяются permissions/instructions/model и актуальность project/worktree/MR.
Polling и MCP callback выполняются параллельно и получают отдельные async DI scopes
для проектных EF-зависимостей; один DbContext между ними не разделяется. Research
fixture возвращает prompt receipt до исполнения tools и проверяет именно такой
overlap с настоящим scoped EF/SQLite, а не синхронным singleton settings stub.

После закрытия подключения permissions возвращаются в deny-all; отсутствие cleanup
не сохраняет исполняющий callback. На recovery используется прежний ChatId/input,
детерминированное имя MCP; новые prompt/session не создаются. Завершённый результат
можно прочитать без подключения tools; посторонние инструменты в истории запрещены.
Из завершённого assistant message выбираются text parts с `native.phase=final_answer`;
явный `commentary` не склеивается с JSON. Для старых ответов без phase сохраняется
чтение unphased text. Завершение только с commentary не считается итоговым ответом
и не разрешает повторный input.
Отказанный инструмент нельзя обходить. Недоступность client-MCP сообщает причину
и путь восстановления исходной сессии; неподтверждённый input не отправляется повторно.

Если client-MCP недоступен, plugin сохраняет `ResearchWait` у исходного job и
публикует адресный choice в AInbox с устойчивым ExternalId. В исходной карточке
видны причина, request ID/ссылка и состояние. Варианты: восстановлено→повторить
предусловия/исходную сессию, отложить, отменить продолжение. Согласие не устанавливает
и не реализует отсутствующую возможность. Отсрочка/отмена не возобновляются автоматически;
отдельная явная проверка исходной сессии человеком сохраняет прежний адрес.
При недоступном AInbox отображается неподтверждённая доставка, не фиктивное ожидание
ответа; автоматическая повторная публикация использует тот же ExternalId.
Плагин использует только `IInboxChoiceRequests` (host HTTP-клиент внешнего AInbox),
не хранит обращения/ответы у себя и не подключает Telegram polling.

## Воспроизводимая проверка

Все команды — под `scripts/invoke-verify.ps1 -SessionId '<свой id>'`:

```powershell
node scripts/build-plugin-ui.mjs artifacts/plugins-development --package src/Plugins/GitLabComments
dotnet publish src/Plugins/GitLabComments/GitLabComments.Plugin.csproj -c Debug -o artifacts/plugins-development/gitlab-comments
Copy-Item src/Plugins/GitLabComments/plugin.json artifacts/plugins-development/gitlab-comments/plugin.json -Force
dotnet run --project tests/GitLabCommentsPluginSmoke -- --research
dotnet run --project tests/GitLabCommentsPluginSmoke -- --research --browser
dotnet run --project tests/GitLabCommentsPluginSmoke -- --independent --browser
dotnet run --project tests/GitLabCommentsPluginSmoke -- --reviews
dotnet run --project tests/GitLabCommentsPluginSmoke -- --reviews-tail
```

В одной защищённой цепочке следующий шаг запускается только при успехе предыдущего.
`--reviews-tail` — самостоятельный ограниченный срез restart/stale/batches после
общего initial analysis; он не выдаётся за полный `--reviews` suite. Это позволяет
проверить оставшийся участок отдельно, если монолитный fixture исчерпал общий deadline.
Research fixture использует реальный Git, SessionManagement/SQLite и MCP WebSocket,
но scripted model/GitLab/AInbox. Это не доказательство качества ответа живой модели
или доставки через настоящий AInbox/Telegram.
Chrome scenario — `tests/GitLabCommentsPluginSmoke/independent-browser.mjs`;
состояния ожидания/недоставки — `tests/GitLabCommentsPluginSmoke/research-browser.mjs`;
installed readonly scenario — `tests/GitLabCommentsPluginSmoke/research-installed.mjs`.
Installed identity сверяет единственную worktree-contribution с текущим manifest
(slot/element/title/entry), backend DLL и точный served UI hash. В текущем разделе
«Замечания» тест открывает адресную карточку GitLab; полный reply появляется без
второго раскрытия/пересказа. После reload проверяется тот же reviewId.
Для installed-проверки удерживайте также update-lock, чтобы соседняя выкладка не
остановила API посреди теста (wrapper сам получает build/test lock в правильном порядке):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-update.ps1 -SessionId '<свой id>' -Command 'node tests/GitLabCommentsPluginSmoke/research-installed.mjs'
```

`recover-completed-review.mjs <RequestId> <ChatId>` — отдельная явная reconciliation
известного завершённого результата, не обычный readonly smoke. Нужны обе блокировки,
точная связь job/worktree/chat, один исходный input и готовый JSON-ответ. POST `/check`
разрешён этим helper только для `Unknown/Sent`; `MaySubmit=false` в сервисе запрещает
повторный prompt. После чтения проверяются тот же ChatId и неизменный один input.
Helper не создаёт сессию, не запускает новый платный анализ и не меняет GitLab.
Фактические результаты, screenshots и непроверенные пути фиксируются в
`.agent-work/tasks/gitlab-review-research/index.md` после выполнения проверок.
