# Пожелание №6: Jira → GitLab MR → worktree

## Итог принят человеком — 17.12.2026

Пользователь «Да» принял итоговый мультиселект/ITR-011. Установленный результат:
tasks0.1.34, releasecommit `fda9376`; предыдущие принятые этапы и их ограничения
сохранены ниже. Идеи финального концепта, включая стрелку раскрытия, не применены.

Перед локальным finish чистая main `afbbbf3` интегрирована в ветку без конфликтов;
собственные исходники Tasks/GitLab от этого не менялись. Повторно PASS на новой
базе: Tasks build, loading35, terminal16, search15групп, display20, MR19+
addressed recovery29, actual private DLL/HTTP/restart/6collections. Evidence —
`artifacts/wish6-integration-*`. Повторная установка/host update не выполнялись:
это проверка интеграции уже принятого результата, не новая runtime-фича.

До закрытия worktree в основной репозиторий `D:\Projects\boy-scout` скопированы
все130 `wish6*` artifact roots и `.agent-work/tasks/wish-000006`;3306файлов
сверены SHA256, без перезаписи чужих путей. Ledger:
`D:\Projects\boy-scout\artifacts\wish6-preservation.json`. Относительные пути
скриншотов/протоколов ниже теперь доступны из основной копии; точный original
установленного пакета сохранён в `artifacts/wish6-tasks-0134-final/tasks`.
Локальная интеграция не является публикацией: push не выполняется по исходной
границе «локально, без push»; согласие на приёмку не трактуется как разрешение push.

## ITR-011 — компактный мультиселект статусов, tasks0.1.34

Пользователь предложил мультиселект и ответил «Да» на описанную замену. В owner
`tasks` добавлено одно поле «Статусы: все / выбраноN» вместо постоянного ряда
checkbox. Обычный native Popover содержит поиск по имени/ID, checkbox options с
прежними цветами/счётчиками, Все/Снять всё и Закрыть. Выбор применяется сразу и
сохраняется в прежнем browser-local key, без новой копии preference. All/None,
неизвестные saved IDs, query union/page/reset и ошибка storage не изменены.
Terminal settings, Jira loading, API/host/dependencies/agent tools не менялись.

Готовый multiselect SDK отсутствует. Рассмотрен Slim Select (MIT, новая зависимость,
DOM sync/theme); выбран native Popover + уже подключённый Floating UI1.8.0 MIT,
UI-003 buttons и native inputs. Один конкретный потребитель — локальный компонент,
а не новый generic SDK/дублирование tooltip. Native Escape/outside dismissal,
focus return, positional cleanup и сохранение ввода при polling проверены.

Проверки: `wish6-multiselect-browser-final134` final actual-bundle Chrome PASS;
`wish6-multiselect-source-regression`20cases; `wish6-multiselect-loading-final134`5/
`wish6-multiselect-terminal-final134`6 final Chrome regressions;
`wish6-multiselect-private-final` actual new DLL/HTTP/restart/6collections PASS.
Backend source unchanged; новая Git informational-version метка объяснила отличие
хеша DLL от предыдущего релиза, поэтому новый пакет проверен privately отдельно.
Final0.1.34backend SHA совпал с private-tested0.1.31backend.

Scoped update0.1.31 `4bd5f07c-5784-4a46-8af1-f5229b9d1c94` прошёл, но визуальный
самопросмотр actual13-status popup обнаружил нижнее обрезание. До готовности
исправлено size middleware + list-only flex scroll, не уменьшением текста и не
изменением окна.0.1.32 `fca45ed7-39dc-49a4-8909-3248acfb7db3` Succeeded/Completed,
original — `artifacts/wish6-tasks-0131-final/tasks`, новый —
`artifacts/wish6-tasks-0132-final/tasks`. Host/другие пакеты не перезапускались.
Ошибочная первая original-path строка0.1.32 отклонена до принятия; исходный Status
подтвердил отсутствие receipt, затем тот же UUID использован с правильным original.

До завершения этапа воспроизведён ещё один edge:129й выбор правильно отклоняется,
но нативно переключённый checkbox оставался отмеченным при неизменном bound value.
В0.1.33 применён готовый Lit `live` directive, добавлен red→green browser regression
(`wish6-multiselect-limit-red` → `wish6-multiselect-browser-final133`). Лимит не
повышался и реальный выбор не расширялся. Промежуточный scoped update
`fb95f591-f3f8-41d9-9031-9166cc7dd0d1`0.1.32→0.1.33 Succeeded/Completed; original
`artifacts/wish6-tasks-0132-final/tasks`, новый `artifacts/wish6-tasks-0133-final/tasks`.
Final0.1.34 добавляет local requestUpdate после checkbox event: повторный отказ
с тем же сообщением не обязан менять parent state, но DOM всё равно сверяется с
принятым значением. Repeated-rejection regression PASS. Scoped update
`1b55cb9c-45b7-453d-89ee-675755a0fc72`0.1.33→0.1.34 Succeeded/Completed; original
`artifacts/wish6-tasks-0133-final/tasks`, новый `artifacts/wish6-tasks-0134-final/tasks`.

Installed Chrome: `artifacts/wish6-multiselect-installed-0134`, actual Review2+
INPROGRESS3 →5из169, reload сохранил выбор, All восстановлен, writes/errors пусты.
Реальный поиск опций сохранил выбор; Escape закрыл popup и вернул focus.
Шрифт labels/buttons14px; popup полностью внутри реального maximized окна, поиск
и действия остаются видимыми при прокрутке списка. Screenshot открыт и оценён:
`selected-statuses.png` (выбор открыт), `compact-status-filter.png` (закрыт).
Повтор: `tests/TasksStatusSelectionSmoke/README.md`, scripts `browser.mjs` и
`installed.mjs` через invoke-verify с PLAYWRIGHT_MODULE/своим SessionId/new output.

Непроверено: узкий экран/другие разрешения (не запрашивались),4096опций, синхронизация
между браузерами (не контракт). Реальные Jira/Git writes, смена terminal policy и
полный known refresh не запускались. Этап принят17.12.2026; push не выполнялся.

Завершающий ChatGPT cycle: models подтвердил `openai/gpt-image-2`, подключение
Images runtime/deny-other неизменно; exact prompt `Улучши UI`, input — реальный
исправленный0.1.32open-popup screenshot (`wish6-multiselect-installed-final/selected-statuses.png`).
Концепт `artifacts/wish6-multiselect-concept.png` показан нативным read. Полезное
предложение — добавить стрелку раскрытия к компактному полю, чтобы его назначение
было понятнее. Не переносить постоянную правую панель (против цели компактного
popup), декоративные градиенты/рамки/зелёную подсветку задач без пользовательского
смысла. Концепт не применён; стрелка тоже ждёт отдельного выбора, не часть релиза.
После финального усиления installed сценария показан current closed screenshot
`wish6-multiselect-installed-final2/compact-status-filter.png`; код UI не менялся,
повторная генерация не запускалась.
После boundary correction0.1.34 повторно показан и оценён final screenshot
`wish6-multiselect-installed-0134/selected-statuses.png`. Компоновка неизменна;
концепт не перегенерировался и его идеи не применялись.

## ITR-010 — new-only discovery и раздельный refresh, tasks0.1.30

ITR-009 принят пользователем «Да». Следующий согласованный срез реализован
в том же owner `tasks`, без host/SDK/dependency/agent-tool изменений. Discovery
читает только ID/key/status/assignee (`fields=status,assignee`, page50); полный
Issue read получают только новые IDs. Ранее известные не перечитываются, их
ReadAt/ошибки/история/связи не заменяются discovery-ответом. Старый вновь назначенный
ID не пропускается, high-water/огромного NOT IN списка известных IDs нет.

Отдельный refresh читает сохранённые по одной задаче. Независимые durable cursors
и due times (раз в час каждый), bounded pending<=50, прежний admission1/Jira1;
при одновременной готовности направления чередуются. Каждый результат сохраняется
сразу. Terminal policy и replay/CAS/поздние ответы защищены;404сохраняет данные и
локальную ошибку. Прежние snapshots/commands/receipts читаются без eager rewrite.
UI: две обнаружимые кнопки, независимые состояния и подтверждённые времена.

Проверки:
- Real Jira read-only probe:169назначений; minimal page2вернул только
  `assignee,status`, root ID/key и stable assignee/status IDs. Без токенов в evidence.
- `artifacts/wish6-loading-source-final`: PASS35source checks.
- `wish6-loading-terminal-final`16, `wish6-loading-search-final`15групп,
  `wish6-loading-selection-final`20 и `wish6-loading-reader-final`loopback reader PASS.
- `wish6-loading-private-final`: PASSprivate HTTP/DLL/real temporary Git,
  new-only trace/partial result/held next task/pause/restart/6collections.
- Final package `artifacts/wish6-tasks-0130-final2/tasks`; backend SHA совпал с
  приватно проверенным final. Actual final UI: `wish6-loading-browser-final`5,
  `wish6-loading-selection-browser-final`10, `wish6-loading-policy-browser-final`6 PASS.
- Scoped Update `0bc5e501-665b-44cd-a310-0ef0892f2c07`: Succeeded/Completed,
  tasks0.1.29→0.1.30, host/другие пакеты не перезапускались. Original —
  `artifacts/wish6-tasks-0129-final/tasks`.
- `artifacts/wish6-loading-installed-final3`: PASSactual installed maximized Chrome,
  кнопка Find new → подтверждённый новый UI timestamp → reload.176known rows и их
  ReadAt/данные/связи неизменны, terminal policy неизменна, исходная связь сохранена.
  Только одна локальная monitor/discover команда за final прогон; Jira/Git writes нет.
  Screenshot: `installed-independent-loading.png`; replay —
  `tests/TasksLoadingSmoke/README.md`.

Визуальная оценка final: раздельные кнопки, состояния и времена видимы без раскрытий;
таблица/filters доступны при работе, шрифт действий14px, горизонтальных обрезаний нет.
Sequential full refresh может занимать дольше прежнего batch50; цель — независимость
и ранняя публикация, не обещание ускорения всего обхода. Live known refresh/реальный
LLM/wall-clock час не запускались; known refresh проверен privately с задержкой.

История проверки: первый installed report рано снял queued screenshot. Усиленное
ожидание обнаружило ошибку самого теста: `waitForFunction(async()=>false)` в доступном
runtime возвращает false без timeout. Воспроизведено диагностикой04; диагностика03
подтвердила UI обновление через штатный poll и ту же DOM identity. Final test ждёт
синхронно именно UI completion, не backend ACK; runtime не менялся ради PASS.
Неполные прогоны сохранены, не объявляются проверкой финального скриншота.

Этап ожидает принятия; UI-концепты предыдущих этапов не применялись. Push не выполнялся.

Final ChatGPT image cycle выполнен с actual installed screenshot,
`openai/gpt-image-2`, exact prompt `Улучши UI`; models/Images runtime проверены,
концепт `artifacts/wish6-loading-concept.png` показан нативным read. Не переносить
декоративный фон/новые тени, меню«…» и зелёную галочку возле неподтверждённого
чтения: они не улучшают текущий сценарий, последняя создаёт ложное подтверждение.
Полезная потенциальная доработка затронутого UI — компактнее представить выбор
множества статусов, сохранив состояния/счётчики и все действия. Пользователь спросил
«Может мультиселект сделать?». Предложено одно подписанное поле с числом выбранных,
поиском и checkbox options/Все/Снять всё внутри обычного выбора. Это относится
только к display filter, не terminal policy. В ITR-010 не реализовано, ждёт
согласования отдельного UI-среза; согласие на следующий loading этап не трактуется
как согласие на концепт-redesign.

## ITR-009 — завершающие статусы, tasks0.1.29 (16.12.2026)

После принятого ITR-008 реализована owner-local политика `tasks`: отдельные
checkbox «Завершающий» в Настройки → Статусы и цвета, явное сохранение с CAS и
receipt. По умолчанию false, Done/Resolved не угадываются; display-filter независим.
Выбранные numeric IDs (до128) исключаются из assignment JQL. Уже известные
terminal observations не обновляются автоматически; active→terminal читается
один раз. История/связи не удаляются, изменение политики инвалидирует старый
monitor cursor/revision и не применяет старый in-flight response.

Прежние AI searches останавливаются до native work; fresh Start/явный resume
получают ограниченное разрешение только текущего поколения. Restart/replay и
старый setup retry его не восстанавливают. Ручной MR-поиск и привязка доступны.
После асинхронного чтения каталога policy проверяется повторно перед native work.
SessionManagement, AInbox, ownership/disabled, prompt identity и существующие
лимиты сохранены. Host/SDK/agent tools не менялись; поисковый агент по-прежнему
получает только исходную задачу/каталог и не меняет policy. Новых библиотек нет.

Проверки:
- `artifacts/wish6-terminal-search-final`: PASS15групп поиска.
- `artifacts/wish6-terminal-policy-final`: PASS16production-source policy checks.
- `artifacts/wish6-terminal-browser-02`: PASS6actual-bundle Chrome checks,
  controlled API без live writes, screenshot/draft/CAS/replay/hints.
- `artifacts/wish6-terminal-private-final`: PASSactual private HTTP/DLL,
  policy save/replay/skipped cycle/history+links/restart/6collections;
  fake Jira/planner, real temporary Git creator, no live LLM.
- `artifacts/wish6-terminal-reader-regression-02`: PASSloopback Jira reader.
  Его старый compile-list дополнен текущими production sources/contracts, без
  ослабления проверок. `wish6-terminal-selection-regression-01`: PASS20display checks.
- Scoped Update `94c87eb5-1eef-4310-b71b-2cb3d02d5449`: Succeeded/Completed,
  tasks0.1.28→0.1.29, host/другие пакеты не перезапускались. Original —
  `artifacts/wish6-tasks-0128-final/tasks`, новый — `artifacts/wish6-tasks-0129-final/tasks`.
- `artifacts/wish6-terminal-installed-01`: PASSactual installed maximized Chrome,
  settings/reload/saved-checkbox parity, no browser POST/errors,176stored tasks,
  0terminal selected. Исходная связь TRAVELLINE-35160 сохранена.
  Screenshot: `installed-terminal-policy.png`; script/replay —
  `tests/TasksTerminalPolicySmoke/README.md`.

Визуальная оценка installed screenshot: подписи14px, checkbox и действия не
обрезаны; существующая компоновка и цвета сохранены. Save находится ниже списка,
не добавлялись скрытые секции или уменьшение текста. Live save/реальный LLM не
проверялись; сохранение политики проверено в private host/controlled browser.
ITR-010 new-only lightweight discovery/отдельный refresh не начат. Прежние
assignment discovery и refresh batch50 всё ещё действуют для незавершающих задач.
Этап ожидает принятия человеком; push не выполнялся.

Завершающий ChatGPT image cycle: `openai/gpt-image-2` обнаружен через models,
Images runtime/deny-other проверены в `opencode.jsonc`; единственный prompt
`Улучши UI`, input — реальный installed screenshot. Концепт
`artifacts/wish6-terminal-policy-concept.png` показан нативным read. Полезные
предложения: уменьшить вертикальные промежутки строк без уменьшения текста;
общие заголовки колонок «Статус / Завершающий / Цвет / Порядок» облегчат сравнение.
Не переносить декоративный градиент, новые тени, drag handles без согласованного
поведения и скрывающее действия меню«…». Ничего из концепта не применено;
нужен выбор пользователя. Изображение не заменяет проверенный установленный UI.

## Исходная граница исследования

Сессия `ses_d86104431ffeFMFmGyhDgqW95Z`, рабочая копия
`D:\Projects\boy-scout-wish-000006`, ветка `wishes/wish-000006`.
Только чтение и документирование. Никаких привязок, записи в Jira/GitLab,
создания worktree, установки пакетов или изменения контрактов.

R001 / ITR-001, discovery: проверить доступные источники связи и границы
сопоставления без предположения о Jira key в имени ветки.
Исследовательский статус до поручения реализации: **blocked — публичный find
вернул HTTP 409 из-за недоступного полного Git-статуса**.
Реализация после отдельного «Делай» описана в ITR-003 ниже; сквозной успех пока не объявлен.

## Подтверждённые наблюдения

Дата чтений: 2026-12-15. Только безопасные проекции ответов, без токенов,
пользовательских профилей и полного содержимого задач.

1. Реестр wishes: №6 active, владелец pool-2, указанная выше сессия.
   Других active нет; №5 waiting, №1–4 review. Пересечения исходников нет:
   текущий результат — отдельный исследовательский документ.
   После ответа пользователя: №5 также active; её код/сценарии не менялись.
2. Jira MCP/read resources в доступном наборе инструментов нет.
   `JIRA_BASE_URL` и `JIRA_TOKEN` отсутствуют в окружении процесса, но присутствуют
   в пользовательских переменных Windows. Использован этот явно настроенный
   источник, не поиск credentials по файлам/БД.
3. GET `/rest/api/2/serverInfo`: HTTP 200, `deploymentType=Server`,
   `version=8.20.28`. GET `/rest/api/2/myself`: HTTP 200, активный
   аутентифицированный пользователь. Bearer отправлялся только настроенному
   HTTPS origin, автоматические redirects отключены, timeout 15 секунд.
   Эти ответы не доказывают доступ к конкретной задаче или development tools.
4. Работающий TodoGraph: `http://127.0.0.1:5207`.
   Проект ServiceManagement `37db93da-0111-4b8f-ba22-db7b003d91bb` обнаружен
   через GET `/api/projects`; он выбран только для проверки доступности
   контрактов, не как доказательство принадлежности будущего примера.
5. GET `/api/plugin-catalog/{id}?projectId=…` вернул available=true,
   contractVersion=1.0 для `tasks` 0.1.23, `gitlab-mr-search` **1.2.2**,
   `git-worktrees` 2.3.15 и `gitlab-connection` 1.0.0.
   В исходной рабочей копии manifest поиска имеет **1.2.3**: выводы по коду
   нельзя выдавать за проверку всех деталей установленной версии.
6. Объявленный GET `gitlab-connection/.../connection` вернул configured=true,
   authenticated=true, serverUrl=`https://gitlab.tl-lan.ru/`.
   `verifiedAt` относится к прежней проверке подключения, не к свежей проверке MR.
   Секреты не возвращаются. Write-capable настройка не даёт разрешения на запись.
7. Объявленный GET `git-worktrees/.../catalog` вернул loaded=true,
   error=null, repositoryPath=`C:\projects\service-management`, 24 worktree.
   Часть строк имеет gitError (20-секундное ожидание Git), часть gitPending=true.
   Это inventory/last-good, не свежая атомарная проверка всех веток.
   Ошибки не исправлялись; каталог не превращался в доказательство отсутствия MR.

## Jira: что можно читать

Для установленного Server 8.20.28 документированы:

| GET endpoint | Значение | Ограничение |
|---|---|---|
| `/rest/api/2/issue/{issueIdOrKey}?fields=summary,description,issuelinks` | ID, ключ, постановка, явные ссылки в тексте | Нужны Browse Projects и доступ через issue security; ссылки в тексте — кандидаты, не подтверждение GitLab |
| `/rest/api/2/issue/{issueIdOrKey}/remotelink` | Явные external links: `object.url`, title, relationship, application | Пустой список означает отсутствие доступных remote links, не отсутствие связанных MR во всех интеграциях |
| `/rest/api/2/issue/{issueIdOrKey}/comment` | Дополнительные явно опубликованные URL | Пагинация и видимость комментариев; не подменять полным чтением истории без необходимости |
| `/rest/api/2/mypermissions?issueKey=…` | Права в контексте именно примера | Успех `/myself` не заменяет проверку прав задачи |

Результат чтения предоставленного пользователем примера — ниже. Пример
из документации, ключ из ветки и произвольная задача не выбирались.

Development API не равен обычному issue API:

- Atlassian DC KB описывает `/rest/dev-status/1.0/issue/summary?issueId=…`
  и `/rest/dev-status/1.0/issue/detail?issueId=…&applicationType=…&dataType=pullrequest`.
  Другой официальный KB прямо называет dev-status **internal REST API**.
  Числовой issueId надо получить из задачи; applicationType должен быть
  подтверждён конкретной интеграцией, не угадан как `gitlab`/`stash`.
  KB для Bitbucket (`stash`) не доказывает GitLab integration в этой Jira.
- Эти ресурсы не найдены как стабильный публичный development-read контракт
  в изученной Server platform REST reference. Поддержка DC KB не является
  гарантией Server 8.20.28. Нужны проверка конкретной интеграции, View Development
  Tools, доступ к задаче и интегрированному провайдеру. Вызовов internal API
  пока не было; отсутствие интеграции не установлено.
- Cloud `/rest/devinfo/0.10/repository/{repositoryId}` — другой продукт и
  integration API: наиболее свежие 400 entities известного repository,
  scope `read:dev-info:jira`, app/integration authentication. Это не универсальный
  GET всех MR по issue key, не основание применять Cloud API к Server или
  получать доступ к данным другой интеграции. Write `/bulk` не нужен и запрещён
  границами этого пожелания.
- Development custom field/summary может быть агрегатом или устаревшим кешем;
  счётчик MR не содержит достаточной идентичности. Не разбирать Java `toString`
  или HTML как официальный MR API. JQL `development[…]` не заменяет список MR.

## Действующие плагины и направление поиска

Источники: `src/Plugins/{Tasks,GitLabMrSearch,GitWorktrees,GitLabConnection}/plugin.json`,
`docs/todograph-plugins.md`, `docs/plugin-development-and-self-improvement.md`,
`src/Plugins/Host/PluginPublicApi.cs`.

- Каталог — GET `/api/plugin-catalog[/{pluginId}]?projectId=…`.
  Installed consumer использует `IPluginPublicApi.CatalogAsync/DescribeAsync/ReadAsync`.
  Discovery не даёт прав: ownership/disabled/доступность перепроверяет host.
- `tasks` владеет Jira account/monitoring и локальной ссылкой на worktree.
  Его public `tasks.list` явно **local-only**, не Jira issues/development API.
  Публичного Jira→MR чтения и универсального proxy произвольного Jira URL нет.
- `git-worktrees/catalog.read`, GET
  `/api/plugins/git-worktrees/projects/{projectId}/catalog`, даёт exact path/branch
  inventory и состояния. Он не предоставляет GitLab source project identity.
- `gitlab-mr-search/find` (contract 1.0), GET
  `/api/plugins/gitlab-mr-search/projects/{projectId}/merge-requests?directory=…`,
  принимает только зарегистрированный worktree, не Jira key и не MR URL.
  Ответ модели: directory, branch, observation token, connectionRevision,
  projects, candidates и warning. Candidate: url/project/projectId/iid/title/
  state/sourceBranch/targetBranch/draft. Схема manifest описывает лишь часть полей.
- По исходникам `WorktreeMrSearch.cs`, `GitLabReader.Search.cs` и
  `GitLabSdk/MrContracts.cs` поиск читает remotes настроенного сервера, разрешает
  project path в ID, затем GET `/api/v4/projects/{encodedPath}/merge_requests`
  с `scope=all&state=all&source_branch={exactBranch}&per_page=100&page=N`.
  Повторно проверяет worktree/remotes/connection revision/disabled.
  Это не поиск Jira key и не чтение labels. Запросы последовательны по remotes;
  максимум 10 проектов, 20 страниц на проект, 4 MiB/ответ, 16 MiB/проект,
  deadline find 90 секунд; общий SearchCapacity=2 с отказом при занятости.
- **Fork gap:** проверка `source_project_id == projectId` исключает чужие forks
  из target project. MR в upstream из локального fork нельзя гарантированно
  найти, даже при известной ветке. При null source_project_id MR также пропускается.
- У `find` нет адресной проверки URL/IID, отдельного sourceProjectId в DTO,
  reverse lookup или гарантии полной выдачи fork MR. Прямой вызов transport
  владельца подключения вместо `find` не является разрешённым здесь обходом.
  Ручная подписка `gitlab-comments` может иметь побочные эффекты и в этом
  исследовании не используется.

## Правила интерпретации будущего сквозного чтения

Идентичность Jira: configured instance + numeric issueId, key для отображения.
Происхождение каждой ссылки: endpoint/поле/remote-link id/время.
MR: configured GitLab server + target project ID + IID/canonical URL.
Worktree сопоставляется **с source repository ID/path и exact source_branch**,
а не с target project, labels, Jira key или одинаковым SHA разных репозиториев.
Path + project/owner и свежая observation/revision фиксируют конкретный worktree.
Совпадение SHA может поддержать наблюдение, но локальный HEAD может отставать
или содержать непушенные коммиты. Оно не является единственным идентификатором.

| Случай | Корректный результат |
|---|---|
| Несколько MR / worktree | Список всех доказанных кандидатов, явная неоднозначность; не выбирать первый/самый новый |
| Fork с тем же именем ветки | Проверить source project отдельно; нынешний find имеет ограничение, не утверждать «MR нет» |
| merged/closed | Сохранить идентичность и состояние, не считать отсутствующим; наличие исторического MR не означает актуальность ветки |
| Draft | Отдельный признак, не closed; отсутствующий draft/work_in_progress → unknown, не false |
| Источник удалён, source_project_id=null | MR может существовать, точное worktree соответствие не подтверждено |
| 401/403/timeout/disabled/unsupported API | unavailable с причиной и путём восстановления, не пустой список |
| 404 | Недоступен или отсутствует; без дополнительных свидетельств не утверждать удаление |
| Успешный пустой find | Нет кандидатов **в покрытии этого поиска** при этих remotes/branch/revision, не отсутствие MR Jira вообще |
| Нет подходящего remote / detached HEAD / неполная пагинация | unknown/unavailable, не «нет MR» |
| Нет worktree | Только после полного доступного inventory в выбранном project scope; отсутствие в stale/частичном каталоге не доказательство |

Нужные права: Jira read/Browse/issue security, дополнительно development tools
и доступная интеграция для development; GitLab `read_api` (или более широкий
уже настроенный scope) плюс видимость target/source project и MR. Запись,
approval, reviewer permissions, Git push, fetch и installation не требуются.

## Минимальная следующая область (предложение, не разрешение)

Владелец пользовательского сценария — существующий `tasks`, область проекта:
в карточке Jira «Проверить связанные MR» → ссылки с происхождением → read-only
кандидаты worktree и причины неопределённости. Пользователь сразу видит несколько
MR, ошибки источников и возможность повторить только неудачное чтение. Никакой
автопривязки/автозапуска ИИ. Существующий ручной выбор worktree остаётся независимым.

Сначала проверить пример. Если прямые remote links достаточны, минимальная
следующая исследовательская/проектная итерация — согласовать в владельце
`gitlab-mr-search` адресное read-only чтение известного MR и source repository
identity, включая forks; Jira extraction остаётся у `tasks`, GitLab credentials
у `gitlab-connection`, inventory у `git-worktrees`. Недостающий owner API —
не повод менять host или читать чужое хранилище. Это требует отдельного поручения
и согласования контрактов, не выполняется здесь.

Если есть только internal dev-status, отдельно решить допустимость version-bound
адаптера либо оставить поддерживаемые явные ссылки; не обещать универсальную
интеграцию. Не добавлять обязательную lifecycle dependency `tasks` на optional
GitLab источник: его недоступность не выключает Jira и ручные действия.
Будущие запросы имеют bounded общий лимит/очередь, cancellation, поэлементные
результаты; права и параметры перепроверяются перед чтением/действием.

## Runtime evidence: TRAVELLINE-35160

Пользователь предоставил пример после перехода №6 в waiting; перед продолжением
выполнен resume с исходной сессией. Предложение временно отвязать существующий
worktree не использовано: сохранённая связь не является входом `find`, её удаление
не требуется для read-only проверки. Связь не читалась из внутреннего хранилища,
не изменялась и не использовалась как доказательство.

| UTC 2026-12-15 | Действие | Фактический результат |
|---|---|---|
| 13:54:13 | GET Jira `/rest/api/2/issue/TRAVELLINE-35160?fields=summary,description,issuelinks,attachment` | HTTP 200; numeric ID **1206367**; заголовок «[SM] Добавить обработку не валидных запросов в public availablility»; issuelinks=[], attachment=[] |
| 13:54:13 | GET Jira `/rest/api/2/issue/TRAVELLINE-35160/remotelink` | HTTP 200, одна remote link **93596**, relationship=`mentioned on`, `object.url` — MR ниже, title начинается с `Merge request - TRAVELLINE-35160` |
| 13:54:13 | GET Jira `/rest/api/2/mypermissions?issueKey=TRAVELLINE-35160` | HTTP 200; BROWSE и BROWSE_PROJECTS=true; development permission этой проекцией не подтверждено |
| После 13:54 | Повторное чтение summary/description и GET `/rest/api/2/issue/TRAVELLINE-35160/comment?startAt=0&maxResults=50` | HTTP 200; total=1, вся страница прочитана. Комментарий 3246964: алерт пока не менять, посмотреть реальные данные. Дополнительных MR URL нет |
| После 13:54 | GET owner `git-worktrees/catalog.read` для ServiceManagement | loaded=true, error=null; строка кандидата ниже exists=true, gitPending=false, gitError о незавершённой за 20 секунд Git-проверке |
| **13:56:29** | GET owner `gitlab-mr-search/find` для точного каталога кандидата | **HTTP 409**, `{"error":"Полный Git-статус worktree недоступен."}`; **не пустой список MR** |

Постановка и единственный комментарий прочитаны. Вложения отсутствуют; в описании
нет изображений/макетов, только две диагностические Sentry-ссылки. Исследование
самого дефекта Service Management/Sentry не входит в №6 и не начиналось.

Подтверждённая Jira-ссылка:

```text
https://gitlab.tl-lan.ru/solutions/reservation/service-system/service-management/-/merge_requests/1023
```

Таким образом, **из этой Jira получить MR URL поддерживаемым обычным REST API
можно**: development API не понадобился. `object.status.resolved=false` у remote
link не используется как состояние GitLab MR; название/иконка GitLab не доказывают
его существование или source identity. Доказан факт ссылки в Jira, не валидность MR.

Проверенный кандидат из owner inventory:

```text
projectId: 37db93da-0111-4b8f-ba22-db7b003d91bb
directory: C:\projects\service-management\.worktrees\feature-TRAVELLINE-35160-handle-invalid-public-availability-requests
branch: feature/TRAVELLINE-35160-handle-invalid-public-availability-requests
inventory head: 3fb03e1a3983c9c0a065a0c5c86ab0ab6f109b0b
```

Строка выбрана как **кандидат**, а не подтверждённая связь: совпадение key в branch
не является доказательством. Свежий `find` должен был подтвердить remote project и
exact source branch с URL `!1023`, независимо от прежней Jira↔worktree привязки.
На фактическом HTTP 409 этого подтверждения нет. MR state/draft/source_project_id/
target_project_id и полнота связанного набора MR остаются **unknown**.

Исходник `src/Plugins/Shared/PluginGit.cs:64–79` объясняет эту границу:
`Observe` требует зарегистрированную строку с `Summary.State == "Ready"` до
чтения remotes/сетевого поиска. `WorktreeMrSearch.FindAsync` использует этот путь.
Это объяснение по коду, а не trace исполнения установленной DLL; точное внутреннее
условие срабатывания в runtime не инструментировалось. Защита не отключалась,
другие endpoints/снимки tags/прямой GitLab transport для её обхода не использованы.

**Вывод по примеру:** Jira→MR URL подтверждено; проверка GitLab через назначенного
владельца недоступна на worktree-precondition. Точное MR→worktree соответствие не
подтверждено и не опровергнуто. Результат нельзя обозначать полным успешным E2E.

## ITR-002: почему поиск отвергает существующую строку worktree

Пользователь отдельно попросил проверить предположение о проблеме в плагине
поиска. Это уточнение исследования №6, не разрешение на исправление. После
waiting выполнен resume; пересечение проверено: №5 active, её файлы не затронуты.

### Повторное наблюдение

- 2026-12-15 **14:08:41 UTC**: публичный `catalog.read` снова вернул точный
  path/branch/head кандидата, exists=true, locked=false, prunable=false.
  Но **summary.state=Unavailable**, message=«Проверка Git не завершилась вовремя»,
  accessible/isDirty/changedFileCount/hasConflicts=null, gitPending=true.
  `summary.observedAt=2026-12-15T14:32:41.4054382+03:00` — старое наблюдение
  (11:32:41 UTC), не время свежего inventory. Строка есть; полного Ready-статуса
  в этом ответе нет. Нельзя смешивать наличие регистрации с успешным status.
- **14:10:15 UTC**: повторный GET `find` вернул HTTP 409 за **93.21 секунды**,
  теперь «Истекло ожидание поиска GitLab. Поиск можно повторить после
  восстановления доступа; ручной URL сохранён».
  Это воспроизведённая недоступность, но не trace конкретной зависшей команды:
  для этого повторного запроса стадия timeout и наличие GitLab HTTP-вызовов
  не установлены. По одному тексту нельзя обвинить GitLab/network.

### Что установлено по коду

1. `src/Plugins/GitLabMrSearch/WorktreeMrSearch.cs:10–16,39–49,51`:
   `find` вызывает `PluginGit.Observe` **до** Capture подключения/remotes/GitLab,
   а после поиска вызывает Observe ещё раз. Он **не читает готовый snapshot**
   `git-worktrees/catalog.read` и не использует сохранённую Jira-связь.
2. `src/Plugins/Shared/PluginGit.cs:64–79`: Observe читает fresh
   `IGitWorktreeSummaryReader.ReadWorktreeAsync` и отказывает при
   `Summary.State != "Ready"`. Помимо identity он вычисляет fingerprint index.
   Из общего результата поиск берёт Directory, Branch и Token, а не dirty/count/
   conflicts/upstream. Token включает index, поэтому изменения staging также
   могут влиять на завершение read-only поиска.
3. `src/Modules/GitWorkspaces/GitWorktreeSummaryReader.cs:11–25,71–117`:
   fresh read заново получает registry/branch metadata/identity, затем выполняет
   **полный** `git status --porcelain=v2 --branch --ahead-behind -z
   --untracked-files=all --ignore-submodules=none --renames`. `Ready` возникает
   только после успешного status; неуспех/15-секундный timeout `ReadOne` превращает
   результат в Unavailable. Общий путь ReadWorktreeAsync имеет 90 секунд,
   включая metadata до ReadOne; у find также 90-секундный общий deadline.
4. `src/Plugins/GitWorktrees/WorktreeCatalog.Progress.cs:43–57,71–87`:
   каталог отдельно показывает registry (path/branch/head) и отдельно status,
   может сохранять прошлый Ready при ошибке нового чтения. Поэтому даже видимый
   старый статус не означает, что fresh Observe поиска вернёт Ready. В текущем
   runtime ответе статус был именно Unavailable, а не сохранённый Ready.
5. Уже есть **другой путь внутри владельца поиска**:
   `MrTagWorktree.ReadAsync` + `FindTagAsync` проверяют registry, toplevel,
   common/git-directory, HEAD и exact branch **без полного status**. Это
   техническое свидетельство возможности разделить identity и full status,
   не разрешение использовать tags как обход `find` или доказательство привязки.

### Вывод и граница исправления

**Да, в пути `find` есть избыточная связность с полным Git-статусом:** для
read-only поиска по source repository/branch используются общие предусловия
более широкого worktree observation. Наличие registry identity не помогает,
когда полный status недоступен. Это локализовано в выборе `PluginGit.Observe`
плагином `gitlab-mr-search`; не установлено, что сам плагин вызывает замедление
Git, и причины задержки конкретной команды не исследованы.

Минимальная отдельная доработка (после поручения) — у владельца
`gitlab-mr-search` отделить свежую **identity-проверку** read-only `find` от
полного dirty/untracked/ahead-behind status. Сохранить project ownership,
registered path/common-dir, HEAD/exact branch, remotes, connection revision,
disabled и повторную проверку идентичности после сети. Не удалять общий guard
`PluginGit.Observe` у других потребителей. Проверить отдельно независимость
поиска от медленного status и прежние rejection cases. Влияние на токен,
потребителей и совместимость прежде согласовать; текущий контракт не менялся.
Существующий lightweight tags-path — кандидат на переиспользование, а не готовый
патч: у него другой observation token и набор требований к входу.

Изменены только исследовательские заметки. Код, установка, existing link и
remote-системы не менялись; сборки/fixture-тесты не запускались. Два live вызова
find подтверждают проблему доступности, а не работоспособность предлагаемой правки.

## Осталось для фактической проверки

1. После штатного восстановления полного Git-статуса владельцем повторить тот же
   read-only `find` и сравнить canonical URL MR, server/project ID/source branch.
   Не начинать исправление соседнего сценария или обход guard в №6.
2. Либо по решению пользователя завершить исследование с документированной
   недоступностью этого этапа, без утверждения о сквозном успехе.
3. Development integration, forks, удалённые/merged/closed/draft MR, отсутствие
   прав и другие негативные случаи разобраны по контрактам/документации, но не
   воспроизведены на живых специальных примерах. Никаких тестовых MR/задач не создавалось.
4. Проверить diff и актуальную main, локальный commit и штатный finish после
   решения о завершении. Только документация — сборка/деплой/браузер не нужны.

## ITR-003: порученная доработка поиска

После исследования пользователь поручил реализацию. Первый отдельный срез —
identity-only `find` у `gitlab-mr-search`, без нового endpoint/DTO или host-контракта.
Адресное чтение MR по URL и Jira UI остаются следующими отдельными этапами.
Затем пользователь явно разрешил запуск scoped updater из `D:\Projects\boy-scout`
только для этого плагина; исходники/сборка остаются в worktree №6.

Пакет 1.2.4 сохраняет contract 1.0, общий SearchCapacity=2, лимиты сетевого поиска
и проверки project/registry/common-dir/HEAD/exact branch/remotes/connection revision/
disabled до и после сети. Переиспользован существующий owner identity reader
`MrTagWorktree`; общие host/Shared safeguards и потребители не переписываются.
Сохранён прежний токен Directory/HEAD/full ref/index SHA256, поскольку UI
`gitlab-comments` сравнивает его с собственным worktree observation. Никаких новых
библиотек не нужно: существующий Git-reader и стандартная SHA256 .NET достаточны.
Пользовательский эффект — поиск не зависит от сканирования dirty/untracked файлов;
экраны, настройки и сохранённые привязки не меняются.

Первый fixture успешно собрал три пакета, но первый `find` получил 90-секундный
timeout; следующие проверки не запускались. Замер на крошечном локальном fixture:
worktree list=5.94s, rev-parse metadata=5.31s, symbolic-ref=4.87s, remote=6.31s.
То есть даже короткие Git-команды здесь имеют значительную задержку. Для
сокращения процессов target location/HEAD/ref читаются единым rev-parse; все поля
сверяются с registry, unborn обрабатывается отдельно. Production deadline не
повышался. Отдельный последовательный identity fixture имеет 20-минутный budget
для негативных случаев на этой машине, это не настройка работающего API.

Проверяемый original 1.2.2 найден по журналу предыдущего успешного scoped update:
`D:\Projects\boy-scout\artifacts\plugins-prepared\mr-tag-122-83ca-release\gitlab-mr-search`.
Чтение portable PDB document SHA256 показало совпадение исходников SearchPlugin,
GitLabReader.Search, MrTagCache/Snapshots и GitLabSdk с текущей копией после
нормализации CRLF→LF. Отличаются только два изменённых в этой итерации C# файла.
Это проверка границы исходников, не замена installer fingerprint/compatibility checks.

Сохраняемый read-only operational сценарий:
`tests/GitLabCommentsPluginSmoke/identity-search-installed.ps1` через invoke-verify
с исходным SessionId. Он заново читает Jira remote links, затем публичный `find`,
сравнивает точные URL и пишет безопасную проекцию в `artifacts/wish6-installed-find.json`.
Не открывает вкладку comments и не вызывает автоматическую локальную подписку.

Отдельное наблюдение: npm ci по существующему lockfile сообщил одну moderate
vulnerability. Зависимости не обновлялись, npm audit fix не выполнялся. Boy Scout
MCP list для этой абсолютной worktree отказал: project/worktree unknown/ambiguous
или plugin disabled; отчёт не записан и ID нет. Для регистрации нужно подключение
этого проекта/worktree и включённый Boy Scout, подмена другим проектом не делалась.

Проверки `--identity-search` и `--addressed-tags` на r2 прошли. Первая проверка
использует throwing summary provider: ни один read-path не вызвал полный summary.
Сравнение токена с прежним `PluginGit.Observe` выполнено с Ready identity fixture
и реальным Git/index; это проверка совместимости, не замер производительности
старого full-status reader. Проверены dirty/untracked, index/HEAD/remotes change,
чужой репозиторий, вложенный путь, detached HEAD и disabled без лишних GitLab reads.
Вторая проверка покрывает metadata timeout, отсутствие потери last-good, общий cap
API/worker, quota/coalescing. Полный прежний `--search` suite после первого timeout
не запускался; новый endpoint/forks сценарий не реализован и не проверен.

После интеграции актуальной main (изменения пожелания №5 только в другом UI и
его тестах) готовится финальный `artifacts/wish6-release-124/gitlab-mr-search`:
backend пересобран штатным selected publisher, UI inventory и содержимое каждого
UI-файла сохранены из verified original 1.2.2 **в подготовленном пакете**, до
проверок/установки. Установленные assets вручную не меняются. Причина: обычная
пересборка дала другой UI-бандл; этот backend-срез не включает такой UI diff.
Повторные fixtures проверяют именно финальный пакет. PluginSupport/ModuleContracts
PDB source checksums совпали с original после нормализации LF: иные DLL hashes
не означают добавление других исходников в этот срез.

Повторные fixtures финального backend-only пакета остановились на первом find
по 90-секундному timeout; addressed-tags после него не запускался. Пакет не установлен.
Отдельный диагностический `--identity-search --identity-search-probe` на **том же
финальном пакете** затем прошёл, summaryCalls=0. В `artifacts/wish6-find-trace.jsonl`
Git TRACE2 показывает у metadata-команд внутренние длительности около 0.4–1.4s,
но между стартами последовательных Git-процессов примерно 4–8s. Где именно
возникает эта дополнительная задержка (launch/scheduling/ожидание завершения)
не установлено; утверждать, что всё время занимает сам Git обход, нельзя.
Полный финальный набор повторяется с TRACE2 для адресной диагностики возможного
сбоя, production timeout/guards не ослабляются. Прежний PASS r2 не подменяет
проверку финального пакета; нет утверждения о стабильной производительности.

Финальный набор с TRACE2 прошёл: `--identity-search` и `--addressed-tags` PASS.
Затем штатный scoped update **6a39d061-9b3b-4ce0-89ec-c0a746c12731** завершился
Succeeded/Completed, runtime Running, **1.2.2 → 1.2.4**. Host и другие пакеты
не перезапускались. Установлены только артефакты `gitlab-mr-search`; connection и
comments из fixture output не устанавливались. Original UI оставлен побайтово.

**Installed-проверка не прошла**: сохранённый read-only сценарий 2026-12-15
**15:30:53 UTC** снова прочитал единственный Jira MR URL `!1023`, каталог подтвердил
плагин 1.2.4, но find вернул HTTP409 / общий timeout за **92.568 секунды**.
Evidence: `artifacts/wish6-installed-find.json`. Точный участок ожидания внутри
рабочего запроса не установлен: коротких измерений fixture недостаточно, чтобы
приписать живой timeout Git status, GitLab network или другому слою. Результат
**не объявлен работоспособным/проверенным релизом**, Jira↔worktree не менялась.
Автоматический rollback после исполнения новой DLL не делался; Update под новым
ID не повторялся. Штатный Status исходного OperationId допустим при необходимости.

Изолированное доказательство: новый find не зависит от summary reader и сохраняет
identity/token guards. Неподтверждённое: успешная связь реального MR с worktree.
Следующий выбор — адресная диагностика стадий живого find (identity/connection/
remotes/GitLab/recheck) либо отложить; не увеличивать deadline, не обходить owner API
и не выдавать более лёгкий reader за устранение всех причин задержки.

Статус ITR-003: **blocked на operational verification**. Реальная версия уже 1.2.4;
следующие этапы (MR URL API и Jira UI) не начинались. Исходники и тесты сохраняются
локальным коммитом как незавершённый результат, не как принятие итерации человеком.

### Повторная operational проверка после просьбы продолжить

Перед внесением новых диагностических изменений повторён тот же сохранённый
read-only сценарий на установленной **1.2.4**. Время evidence:
**2026-12-15 21:43:54 UTC** (локально уже 16 декабря). Результат:

- Jira remote links снова содержит точный URL `…/service-management/-/merge_requests/1023`;
- `gitlab-mr-search/find`: **HTTP 200 за 3.6336 секунды**, warning=null;
- projects содержит только `solutions/reservation/service-system/service-management`;
- candidate projectId=**385**, iid=**1023**, URL точно равен Jira remote link;
- sourceBranch=`feature/TRAVELLINE-35160-handle-invalid-public-availability-requests`,
  targetBranch=`main`, state=**merged**, draft=**false**;
- результат адресован точному directory исходного worktree, connectionRevision
  сохранилась `3d25184566854deab26dde3005f7b03d`.

Фактическая цепочка **Jira remote link → подтверждённый GitLab MR → кандидат
точного worktree по repository/source branch** проверена на этом примере без
чтения/изменения прежней локальной привязки и без вывода идентичности из Jira key
в имени ветки. Подтверждена историческая связь с merged MR, не необходимость
продолжать разработку или право автоматически привязать/изменить worktree.
Candidate DTO не добавляет source_project_id: равенство source project проекту
remote обеспечено существующим фильтром владельца поиска. Fork coverage по-прежнему
ограничен прежним контрактом, это не универсальный reverse lookup.

Evidence: `artifacts/wish6-installed-find-20261216.json`. Версия 1.2.5 не создавалась,
диагностические изменения не вносились и повторная выкладка не понадобилась.
**Один успешный живой прогон не объясняет прежние таймауты и не доказывает
стабильную производительность при любой нагрузке**. Происхождение прежней задержки
остаётся неизвестным; не выдаётся за исправленную отдельную платформенную проблему.

Повтор из корня worktree, PowerShell 7:

```powershell
./scripts/invoke-verify.ps1 -SessionId ses_d86104431ffeFMFmGyhDgqW95Z -Command '& ./tests/GitLabCommentsPluginSmoke/identity-search-installed.ps1 -Output artifacts/wish6-installed-repeat.json'
```

Актуальный статус ITR-003: **ready для человеческого принятия**, operational
проверка этого примера прошла. UI/браузер не проверялись: в этом backend-срезе
установлены прежние UI bytes, новые экраны/действия ещё не реализованы. Новые API
чтения известного MR URL и пользовательский Jira UI-путь остаются отдельными
незавершёнными этапами порученных доработок.

## ITR-004: чтение известного MR URL (backend)

После подтверждения пользователем реализован следующий отдельный срез.
Дополнительно согласованы узкий read-only allowlist в `gitlab-connection` и scoped
обновление **двух** пакетов; прежнее разрешение только на mr-search не расширялось
молчаливо. Host/новые зависимости/сохранение связей/Jira UI не меняются.

### Владельцы и API

- `gitlab-connection` **1.0.1**: существующий caller-bound `read` contract1.0
  допускает для установленного `gitlab-mr-search` GET конкретного MR по canonical
  project path и GET metadata проекта по положительному numeric ID. Последнее —
  только точный `projects/{id}` без query/подмаршрутов, не numeric MR/write route.
  Остальные caller/ресурсы и токен остаются у прежнего владельца.
- `gitlab-mr-search` **1.3.0**, additive operation **`lookup`**, contract1.0:
  GET `/api/plugins/gitlab-mr-search/projects/{projectId}/merge-request?url=…`.
  Вход: один явный MR URL настроенного GitLab; чужой origin, credentials и query
  отклоняются до внешнего запроса, fragment удаляется канонизацией.
- Обнаружение/вызов у потребителя: `DescribeAsync` выбранного владельца, затем
  `ReadAsync("gitlab-mr-search", "lookup", "1.0", projectId, {url}, token)`.
  Операция объявлена в manifest; discovery не разрешает доступ в другом проекте
  и не отменяет disabled. Нет прямого credential/transport fallback.
- Прочитанные upstream endpoints: GET `projects/{encodedTargetPath}`,
  GET `projects/{encodedTargetPath}/merge_requests/{iid}`, при fork —
  GET `projects/{sourceProjectId}`. Проверяются canonical URL, target project ID,
  IID и source metadata ID/path/origin. Никаких Git-процессов или worktree read.

Ответ соответствует следующему потребительскому сценарию, не полному GitLab DTO:
`url`, `targetProject`, `targetProjectId`, `iid`, `state`, nullable `draft`,
nullable `sourceProjectId`/`sourceProject`, `sourceBranch`, `sourceStatus`, nullable
`sourceHttpStatus`, `connectionRevision`, `observedAt`.
Для worktree использовать **source identity + exact branch**, не target project,
labels или Jira key. `lookup` сам не сопоставляет/не привязывает worktree.

### Неопределённость и ограничения

- MR проверен, source metadata доступна: SourceStatus=Available, canonical path.
- `source_project_id=null`: SourceStatus=Unknown; удаление не угадывается.
- Fork source403/404/другой HTTP-неуспех: MR identity сохраняется, SourceStatus=
  Unavailable, source ID и upstream status сохранены, source path=null. 404 не
  считается доказанным удалением или отсутствием MR.
- Сам MR/target недоступен: HTTP502, `code=GitLabMrUnavailable` и upstreamStatus;
  результат не заменяется пустым списком. Несовпадающий ID/URL, malformed/unknown
  state → код compatibility, неподтверждённое чтение. Draft без признака — null.
- Состояния opened/closed/merged/locked сохраняются; draft не превращается в closed.
- Caller cancellation распространяется; timeout30s — отдельный failure code.
  Повторяются проверки revision/disabled перед применением результата.
- Общий **с find** admission SearchCapacity=2, без новой очереди/неограниченного
  fan-out. До3 последовательных GET,4MiB/ответ12MiB/lookup. Не добавлен обход
  существующей bounded фоновой очереди, lifecycle/leases остаются у host.
- Это backend-срез: нового человеческого экрана ещё нет; существующий UI и
  его assets не меняются, завершённая Jira UI-фича пока не объявляется готовой.

### Проверки и подготовка

`GitLabCommentsPluginSmoke --known-mr` на r1 прошёл: real private plugin host и
контролируемый public API, обычный MR и fork с веткой **без Jira key**, merged/
closed/locked/draft/null draft, null source и недоступные source403/404,
MR403/404/malformed/foreign/mismatch/redirect, запрет прямого numeric transport,
disabled и повторный отказ in-flight результатов, общий lookup/find cap2,
освобождение slots. Полный summary provider запрещён и не вызывался; GitLab
запросы только аутентифицированные GET, redirects не следовали, токен не выдавался.
При отключении in-flight host может вернуть403 либо503; тест принимает только
эти явные отказы, не успех/пустой результат.

`--connections` прошёл: DPAPI,2 проекта, validation аккаунта/секрета, revisions,
pinned in-flight credentials, disconnect/restart. Первый прогон known-mr выявил
слишком узкое ожидание теста403 вместо допустимого host503 при disable; production
guards не ослаблялись, уточнено только ожидание fixture.

Verified original подключения1.0.0 найден по прежнему fixture inventory:
`D:\Projects\boy-scout\artifacts\plugins-prepared\mr-search-addressed-048f-final\gitlab-connection`.
Original поиска1.2.4 — пакет первой итерации. Финальный output
`artifacts/wish6-known-mr-release` готовится отдельно, только два target пакета
подлежат установке. UI каждого сохраняется побайтово из его original до финальных
fixtures; вручную установленные DLL/assets не заменяются.

Operational сценарий после установки: тот же сохраняемый PowerShell script с
`-Lookup`; он заново читает Jira remote links и вызывает новый owner API, не Git:

```powershell
./scripts/invoke-verify.ps1 -SessionId ses_d86104431ffeFMFmGyhDgqW95Z -Command '& ./tests/GitLabCommentsPluginSmoke/identity-search-installed.ps1 -Lookup -Output artifacts/wish6-installed-lookup.json'
```

Финальные пакеты `artifacts/wish6-known-mr-release` прошли четыре набора:
`--known-mr`, `--connections`, `--identity-search`, `--addressed-tags`.
UI inventory и SHA каждого UI-файла сверены с original; пакеты после проверок
не менялись. Живого fork-примера пользователь не давал: fork доказан только
детерминированным fixture, не чужим произвольно выбранным MR.

### Блокировка установки (без обхода original fingerprint)

Запущен только scoped update подключения:
`OperationId=e03f53e1-daf6-4f85-8391-514279c845b1`, expectedVersion=1.0.0,
PreviousPackagePath=`D:\Projects\boy-scout\artifacts\plugins-prepared\mr-search-addressed-048f-final\gitlab-connection`,
PackagePath=`D:\Projects\boy-scout-wish-000006\artifacts\wish6-known-mr-release\gitlab-connection`.

Результат **Failed / phase=not prepared / runtime=Running / version=1.0.0**:
`Installed managed file differs from original previous package: GitLabConnection.Plugin.dll`.
Status того же OperationId подтвердил этот результат. Контрольная выборка live
каталога: connection1.0.0 available=true, mr-search1.2.4 available=true.
Текущий original был найден по историческому fixture inventory, но его соответствие
нынешнему installed DLL **не подтвердилось**. Причина расхождения не установлена;
это не доказательство ручной замены или повреждения файла.

Установленный плагин не останавливался; search1.3.0 **не устанавливался**, live
lookup не вызывался как якобы доступный. Новые Update IDs/Recover/ручные копии
installed/отключение guard/full host update не применялись. Работавший find1.2.4
остаётся установленным, существующие связи не менялись.

Актуальный статус ITR-004: **blocked на проверенном original подключения**.
Нужен адресный следующий шаг: найти настоящий чистый исходный package1.0.0,
сверить managed inventory штатным guard, затем согласовать продолжение после
конечного Failed receipt. Не подставлять installed directory в качестве original
и не выдавать source API/fixture PASS за доступный operational lookup.

### Точный original найден read-only, новая установка ещё не запускалась

Пользователь подтвердил поиск настоящего original без обхода защит. Сделан
конечный последовательный поиск только подготовленных package-кандидатов:
прямые output-каталоги `artifacts` и `plugins-prepared`, максимум несколько
фиксированных уровней, без обхода БД/credential/runtime data и без исполнения DLL.
Проверено 2434 возможных пути, фактически найдено/хешировано только5 DLL файлов;
installed tree исключён из кандидатов original.

Установленный `GitLabConnection.Plugin.dll`:
SHA256=`7A7992FEBA8B66D1C70E7425510A3431ADF8F6375318F593B8CC788F564022E6`.
Единственный DLL-matching output в этой выборке:

```text
D:\Projects\boy-scout\artifacts\plugins-prepared\mr-tags-e8c4b1-03\gitlab-connection
```

Это clean publisher output известной доработки MR tags: первоначальная запись
`.agent-work/tasks/TASK-MR-BRANCH-TAG/ITR-004-runtime.md` основной копии явно
называет `artifacts/plugins-prepared/mr-tags-e8c4b1-03` пакетом изолированных проверок.
Папка не получена копированием работающего installed.

Проверены не только DLL: `Get-TodoGraphPluginFiles` с прежними plain-path,
4096-entry/256MiB limits перечислил **22 managed файла** candidate. Каждый
сравнен по SHA256 с соответствующим installed-файлом: **mismatches=[]**.
Manifest: id=gitlab-connection, version=1.0.0, runtimeMode=isolated-v1.
Данные/секреты владельца не перечислялись и не копировались.

От прежнего ошибочно выбранного output отличаются только6 DLL/PDB (собственная
сборка, ModuleContracts, PluginSupport); UI/manifest/licenses совпадают.
Следовательно, подготовленный и уже проверенный новый пакет сохраняет также
UI **настоящего** original. Portable PDB source hashes настоящего original
совпали с текущими ConnectionPlugin/ConnectionVerifier/GitLabConnection; отличие
GitLabTransport ожидаемо для порученного allowlist patch. Это не доказательство
повреждения прежнего output и не разрешение менять installer fingerprint.

Исходный Failed receipt `e03f53e1-daf6-4f85-8391-514279c845b1` не повторялся и
не переписывался. Поиск original не подменён новым Update/Recover. Для следующего
шага требуется адресное согласие на новую попытку с **исправленным original path**,
после которого штатный updater заново проверит baseline до stop.
Source/tests/подготовленные новые пакеты не менялись, main не продвинулась;
повторная сборка ради одного поиска original не выполнялась.

### Установка пары и operational PASS

Пользователь отдельно подтвердил новую попытку с найденным точным original и
последующее обновление поиска. Первая отправка операции подключения была
прервана перезапуском сервера инструментов. При восстановлении сначала выполнен
**Status исходного UUID**, который подтвердил отсутствие request receipt;
live catalogue по-прежнему показывал старые1.0.0/1.2.4. Только после этого отправлен
тот же согласованный Update с **тем же UUID и тем же payload**, не новый intent.

Обе штатные scoped операции завершились **Succeeded / Completed / Running**:

| Пакет | Версии | OperationId |
|---|---|---|
| gitlab-connection | 1.0.0 → **1.0.1** | `3915db57-e92e-4d1e-8ec2-186d010f6d54` |
| gitlab-mr-search | 1.2.4 → **1.3.0** | `0c0363e3-c50a-43c9-958a-1e4519fe1814` |

Updater заново проверил correct original до stop; fingerprint/ownership/lifecycle
не обходились. Host/другие пакеты не перезапускались, данные/привязки не менялись.
Обновлялись только два согласованных пакета из уже проверенного final output;
prepared gitlab-comments оставался только fixture-входом, не устанавливался.

На работающем экземпляре **2026-12-16 07:44 UTC**:

- Сохраняемый сценарий заново прочитал Jira remote link для TRAVELLINE-35160.
- Новый `lookup` известного MR URL: **HTTP200 за1.1694s**, targetProjectId=385,
  sourceProjectId=385, обе canonical path=`solutions/reservation/service-system/service-management`,
  iid=1023, state=merged, draft=false, SourceStatus=Available, SourceHttpStatus=200,
  exact sourceBranch=`feature/TRAVELLINE-35160-handle-invalid-public-availability-requests`.
  В lookup-запросе **не передавался worktree directory**, Git не нужен для этого этапа.
- Прежний `find` точного worktree: **HTTP200 за3.7468s**, тот же URL/IID/project/branch,
  warning=null. ConnectionRevision прежняя, наблюдение подтверждено повторно.
- Перечитанный public catalogue подтвердил live версии **1.0.1/1.3.0**,
  available=true, операции find(worktree GET) и lookup(project GET) с contract1.0.
- После приведения поля `matchingCandidates` operational evidence script к
  стабильному массиву оба read-only сценария повторены и снова PASS. Это
  исправление только сохраняемой проекции проверки, не изменение установленных пакетов.

Evidence: `artifacts/wish6-installed-lookup-130.json`,
`artifacts/wish6-installed-find-130.json`, финальные повторы —
`artifacts/wish6-installed-lookup-130-final.json` и
`artifacts/wish6-installed-find-130-final.json`.
Исходник сценария и команды повтора приведены выше и входят в Git; runtime
артефакты/секреты в коммит не включаются. Эти подробные факты в Markdown сохраняют
результат независимо от дальнейшей уборки временной worktree.

Актуальный статус ITR-004: **ready для человеческого принятия**. API и обычный
живой MR проверены. Fork/null/deleted-or-inaccessible source/негативные случаи
проверены на детерминированных fixtures, **живой fork не проверялся**. Новая Jira
UI-интеграция и автоматическая привязка не реализованы; этот backend-результат не
объявляется всей законченной пользовательской UI-фичей. UI assets сохранены
прежними, браузерный сценарий не проверялся, скриншотов новых экранов нет.
Причина исторических общих таймаутов остаётся отдельно unknown; успешные текущие
прогоны не являются доказательством производительности при любой нагрузке.

## ITR-005 — установленный UI Jira → MR → worktree (16Dec2026)

После backend-этапа пользователь явно попросил обновить TodoGraph **для связывания
задач Jira с worktree**. Владелец — существующий `tasks`, без host/SDK изменения,
новых public operations и обязательной зависимости на MR-плагины.

На строке Jira теперь видна кнопка **«Найти по MR»**. Inline-поверхность запрашивает
проект, читает remote links только выбранного numeric issue ID с закреплённым
аккаунтом/global credentials, показывает все подходящие HTTPS MR URL. Кнопка
«Найти worktree» у MR вызывает публичный lookup, получает точную source branch и
source repository (не target для fork), отбирает зарегистрированные worktree с
этой веткой. Проверка каждого кандидата — отдельный публичный find того же
обнаруженного владельца; source remote path и connectionRevision должны совпасть.
Результат каждого worktree показывается сразу. Общий generation budget — 2
активных/0 ожидающих, Jira дополнительно использует прежний общий gate1.

Источник MR обнаруживается по публичным lookup/source и find contracts, не по
имени пакета и не через private storage. Операции read-only; сохранение — прежний
`worktree` POST с original UUID/CAS/receipt. Для уже сохранённой точной связи
показывается «Уже привязан», а не повторная запись. Ошибки источника не превращаются
в пустые совпадения. Обычные remote links не объявляются проверкой скрытой Jira
development-интеграции. Сохранённые данные/время не сбрасываются на повторе;
неподтверждённое критичное чтение блокирует только сохранение соответствующей связи.

### Установка и операционная проверка

Exact original tasks0.1.23:
`D:/Projects/boy-scout/artifacts/ITR-046-jira-tags-prepare-b210a9fc/package/tasks`,
20/20 managed files совпали с installed. Не снимался original из installed данных.

- 0.1.23 →0.1.24, operation `9ae87cf8-e02e-4261-9c20-2037c50f4db5`:
  Succeeded/Completed/Running. Package `artifacts/wish6-tasks-0124-01/tasks`.
- После саморевью last-good/bind blocking уточнён только UI:
  0.1.24 →**0.1.25**, operation `c4e18a37-3f9f-49ac-b225-1c983a4a7c11`:
  Succeeded/Completed/Running. Package `artifacts/wish6-tasks-0125-01/tasks`.
- Оба scoped updates не перезапускали host и другие плагины.
- C# production-source fixtures: **19 PASS**, включая global scope, fork/wrong
  repository, shared budget2, backpressure, cancellation/retry, revision race,
  неизменность сохранённой доски и отсутствие write/import.
- Visible maximized Chrome fixtures: **6 PASS**, partial ready/slow candidate,
  independent actions, local errors, last-good/time, stale guard, double click
  → one mocked original UUID/CAS receipt. Реальных browser POST не было.
- Existing explicit Jira worktree actions regression в actual private owners:
  **PASS** с реальным scratch Git creator, restart и6collections. Первый запуск
  не имел generated `wwwroot`; штатная локальная build:todo-graph подготовила
  fixture shell, после неё regression PASS. Host UI **не выкладывался**.
  Existing Angular stylesheet budget warnings имеют прежние BSR-000455/000409
  и другие reports; не исправлялись этой задачей.
- Installed read-only Chrome0.1.25: открыта настоящая карточка TRAVELLINE-35160,
  выбран ServiceManagement, найден MR!1023 (merged), точная source branch и
  существующий worktree. Показаны «Проверено по репозиторию и ветке» и «Уже
  привязан». Все non-GET блокировались; связь пользователя не удалялась/не менялась.
  Последняя проверка MR17:58:11+03, worktree17:58:27+03.
- Final screenshot: `artifacts/wish6-mr-ui-installed-03/mr-worktree.png`, реально
  просмотрен. Текст/длинные ветка/путь читаются, controls не обрезаны; главный
  поиск виден прямо в строке, результаты inline. Узкие экраны не проверялись.
- Сохраняемые команды/границы fixtures и installed сценария:
  `tests/TasksMrLinkSmoke/README.md`.

Два ранних browser fixture goto не дождались DOMContentLoaded, хотя HTTP200;
последующие прогоны прошли. Причина unknown, не объявлена исправленной. В первом
installed script был race ожидания project picker; добавлено явное ожидание
picker либо MR surface, второй/финальный прогоны PASS.

### Завершающий концепт и оставшиеся границы

Actual screenshot0.1.24 передан через настроенный ChatGPT Images runtime,
`openai/gpt-image-2`, с единственным prompt `Улучши UI`. Модель проверена в
opencode.models. Концепт `artifacts/wish6-mr-ui-concept.png` реально просмотрен и
показан в OpenCode. Предложены, но **не применены**: компактнее сгруппировать
MR-метаданные/время; сделать «Уже привязан» семантически заметнее. Не переносить
новую структуру всей доски, вложенные рамки/тени, выдуманные header controls.
Изменения0.1.25 — независимая обязательная корректность refresh, не применение
концепта. Final screenshot0.1.25 снят после обновления.

Happy path установлен и проверен; вся задача/ITR не accepted. Остаётся отдельная
часть R001: при отсутствующем optional owner новая read-surface пока показывает
причину/настройки/retry, но не создаёт сохраняемое адресное ожидание AInbox.
Эту границу нельзя считать полностью соответствующей «операциям без тупиковых
блокировок». Живой fork/access-failure и новая запись реальной связи не проверялись;
соответствующие matching/explicit binding сценарии проверены fixtures.

Далее по настоящим просьбам пользователя, не смешано в этот patch:
**R002** чекбоксы статусов для показа; **R003** discovery только новых задач,
отдельное периодическое обновление известных, настраиваемые завершающие статусы
для исключения загрузки/автопоиска при сохранении истории.

## ITR-006 — адресное восстановление MR-чтения

Пользователь принял UI-этап ITR-005 явным «Да». Оставшаяся частьR001 выполняется
отдельно, без смешиванияR002/R003: существующий tasks сохраняет исходные
project/issue/account/link-revision/stage/URL/directory и originalUUID. Явная
кнопка создаёт адресное обращение через прежний IInboxChoiceRequests/HTTP AInbox.
Полный текст/объект/последствия и continue/defer/cancel видны до ACK доставки;
без AInbox нет второго локального согласия. Worker обслуживает один durable
context за tick,API/worker делят admission1/0queue, история ограничена128.
Повторяет stable externalId, сохраняет ReplyIntent и ограждает уже замеченный
ответ от замены. Resolve поддерживает только applied/rejected. Retry проверяет
account/link и прежнее read действие; defer/cancel не запускают чтение. При
устаревшем контексте до первой публикации внешнего обращения нет; после unknown
publish сначала reconcile того же адреса. Повтор/ответ не включает/не ставит код,
не меняет credentials и не записывает связь. MR2/Jira1/ownership/disabled прежние.

Новые owner UI endpoints private; host/public contract/dependencies неизменны.
Данные workflow — additive MrRecoveries в собственном ProjectState, не sharedDB.
Общий UI SDK переиспользован, recovery-компонент owner-local (другого конкретного
потребителя с тем же contract нет, обобщение не нужно).

Установлена tasks**0.1.26**, operation**c8eb8109-9b72-493b-a39f-742976a10366**,
original=`artifacts/wish6-tasks-0125-01/tasks`, new=`artifacts/wish6-tasks-0126-final/tasks`.
Scoped updater Succeeded/Completed/Running без restart host/других плагинов.
Production-source matching19+recovery26 PASS; maximized visible Chrome fixtures11
PASS; actual private HTTP/worker/missing-owner/cancel/cross-project/restart/
6collections PASS. Evidence и команды — `tests/TasksMrLinkSmoke/README.md`.
Final installed readonly Chrome: issue35160→MR1023→exact existing worktreePASS,
recoveryGET loaded=true/hasSavedRequest=false/readError="", browser writes=[]/
errors=[]. Actual final screenshot `artifacts/wish6-mr-recovery-installed-final/mr-worktree.png`
реально просмотрен. Negative UI screenshots также просмотрены; canceled summary
не выглядит активной warning. Реальный fault/Telegram/request не создавался,
externalHTTP transport до настоящего AInbox этой итерацией отдельно не доказан.

Итерация пока verifying, не accepted. Дополнительная проверка невалидных/исчезнувших
MR-ссылок продолжается; не считать один happy-path или fixtures полным доказательством
любых upstream данных. Финальный image-cycle ITR-005 не повторялся бесконечно:
концепт уже показан, идеи не применялись без согласия. Скриншот актуального UI снят
после0.1.26. R002/R003 ещё не начаты.

### ITR-006 final0.1.27 — проверка исчезнувшей ссылки

Дополнительный адресный тест воспроизвёл дефект собственного0.1.26: после
исчезновения MR remote link из Jira ответ retry приводил к ArgumentException
в Check; общий catch помечал его как Undelivered, хотя AInbox был доступен.
Red evidence: `artifacts/wish6-mr-recovery-edge-red`. Исправлен только этот
контракт продолжения: устаревшие входные данные теперь дают Blocked и supported
Resolve outcome=rejected. Дополнительно до durable start проверяются MR path
и положительный числовой IID, даже при отсутствующем owner. Нет новых прав,
расширения host/SDK, автоматического обновления source ссылок или потери истории.

0.1.26 сохранена релизным коммитом **a5a0a11** до этой ограниченной коррекции.
Затем установлен итоговый **tasks0.1.27**, operation
**f4fb8b8c-977a-419e-98b7-44b3923a47e6**,
original=`artifacts/wish6-tasks-0126-final/tasks`,
new=`artifacts/wish6-tasks-0127-final/tasks`, Succeeded/Completed/Running.
Повторены19matching+**29recovery** source cases,11UI cases и actual private
HTTP/worker/missing-owner/cancel/cross-project/restart/6collections — всеPASS.
Installed maximized Chrome0.1.27 снова показал настоящий MR1023, existing exact
worktree/Already linked; recovery loaded=true/hasSavedRequest=false, readError="",
writes/errors empty. Final screenshot
`artifacts/wish6-mr-recovery-installed-0127/mr-worktree.png` фактически просмотрен.
Непроверенные live fork/новая реальная запись связи/реальная outage/Telegram
не объявляются PASS; typed and addressed negative cases — fixtures.

ITR-006 **ready** для человеческого принятия, не accepted. Исторический остаток
R001 (durable AInbox recovery) реализован и проверен в указанных границах.
R002/R003 не подмешивались. Команды повтора и конечные evidence paths — README
проверок. Финальный installed UI screenshot актуален0.1.27; image-концепт уже
был показан в завершающем цикле ITR-005, новые концепты не запрашивались и
не применялись автоматически.

## ITR-007 — чекбоксы статусов показа

Пользователь «ДАвай» принял этап восстановления и разрешил следующийR002.
Владелец — существующий tasks, тот же monitor/board page API; host/public SDK/
manifest operations/обязательные зависимости не менялись. R003 не подмешивался.
Вместо одиночного select — открытая группа checkbox/подписей/цветов/счётчиков;
видны «Все статусы» и «Снять всё». Выбор работает сразу, сохраняется только в
этом браузере. Нулевой явный выбор означает none, не all. All включает новые
статусы; явный subset не включает их сам. Неизвестный сохранённый ID виден;
ошибка хранения/повреждённая запись имеет путь восстановления, фильтр не зависит
от успешного сохранения. Нативный checkbox не имеет отдельного компонента в SDK,
для него не добавлялась библиотека/новый общий эталон. Кнопки — UI-003,
статусы — прежний statusBadge/semantic typography. Owner-local UI, второго
конкретного потребителя нет; выделять общий абстрактный selector не требуется.

Private repeated query`statusIds` (до128ID), omitted=all, empty sentinel=none;
legacy scalar`statusId` сохранён, конфликт/mixedempty отклонён400. Фильтрация
объединением выбранных ID идёт до pagination, counts не зависят от selection.
Page/change сбрасывает index, поздний ответ отсечён прежним abort/epoch; один GET
на monitor, без Jira/Git/network fan-out или изменения worker budgets.

Проверки:
-20production-source cases: bounds/union/multiple pages/clamp/order/none/all/
  assignment/query/legacy+nativeproject/unchanged stored files — PASS.
-10maximized visible Chrome cases с prepared bundle и controlled GET responses:
  keyboardSpace/focus, partial selection, reload, new status, last-good/error,
  late response, storage failure/corruption/unknown ID, long labels — PASS.
-Actual private HTTP: repeated IDs, empty sentinel, legacy parity, conflict400;
  существующие link/create/MR-recovery/restart/6collections — PASS. Первый
  harness run остановился на duplicate local test variable; только имя
  тестовой переменной исправлено, неизменный package повторно использован.

Установлен **tasks0.1.28**, operation
**a23e1617-499a-456c-86c1-5b7dfacbd6ee**,
original=`artifacts/wish6-tasks-0127-final/tasks`,
new=`artifacts/wish6-tasks-0128-final/tasks`: Succeeded/Completed/Running,
без restart host/других пакетов и без замены originals из installed.
Actual installed maximized Chrome на настоящей доске выбрал **Review16616 (2)**
и **INPROGRESS3 (3)**, получил **5из169**. Выбор пережил реальный reload;
затем All вернул169. Browser writes/errors empty, только GET page плюс local
browser preference. Кнопки/подписи14px, overflow=false. Все13статусов видны
без popup/accordion; final actual screenshot
`artifacts/wish6-status-selection-installed-01/selected-statuses.png` фактически
просмотрен. Fixture screenshots также просмотрены, геометрия/длинный текст нормальны.
Команды/скрипты/полные evidence paths — `tests/TasksStatusSelectionSmoke/README.md`.

Непроверенные области: narrow/другие разрешения (не запрашивались), реальная
порча browser storage (смоделирована), межбраузерная синхронизация (не contract),
экстремальный4096-status UI. Real Jira writes/link mutation не выполнялись.
Это не terminal policy: не скрывать остатокR003 (отдельная discovery новых,
refresh известных и исключение заданных завершающих статусов при сохранении истории).

Завершающий image-cycle R002 выполнен один раз: actualinstalled PNG передан
настроенному ChatGPT Images runtime `openai/gpt-image-2` после проверки модели,
prompt строго `Улучши UI`. Получен/реально просмотрен/показан в OpenCode
`artifacts/wish6-status-selection-concept.png`. Полезная отдельная идея — поставить
All/None рядом с чекбоксами, сократив высоту фильтра, но оставить подсказку о
browser-local сохранении видимой. Не переносить исчезновение второго спринта и
истории, скрытые «…» и полную перекомпоновку строк. Ни одна идея не применялась
автоматически. После прерывания сверены Git/owner/catalog: live0.1.28available,
completed tests/update/image не повторялись. ITR-007 ready для human acceptance;
R003 ещё не начат.

## Официальные источники

Просмотрены 2026-12-15; внешняя документация не заменяет runtime evidence:

- [Jira Server 8.20.28 REST](https://docs.atlassian.com/software/jira/docs/api/REST/8.20.28/)
- [Atlassian DC: pull requests через dev-status](https://support.atlassian.com/jira/kb/how-to-retrieve-pull-request-and-bitbucket-repo-and-branch-information-from-an-issue-using-rest-api/)
- [Atlassian DC: internal dev-status](https://support.atlassian.com/jira/kb/access-git-repo-commit-data-via-jira-rest-api-in-development-panel-data/)
- [Cloud Development Information API](https://developer.atlassian.com/cloud/jira/software/rest/api-group-development-information/)
- [Cloud issue development private API warning](https://jira.atlassian.com/browse/JSWCLOUD-16901)
- [GitLab Merge requests API](https://docs.gitlab.com/api/merge_requests/)
