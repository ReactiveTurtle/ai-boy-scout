# Раздельная загрузка Jira — wish6 / ITR-010

Владелец — плагин `tasks`; host, public SDK, agent tools/permissions и зависимости
не меняются. Используются существующие TaskStore, JiraSource/Issue, monitor worker,
общий Jira gate и UI SDK. Новая библиотека для этой небольшой state machine не нужна.

## Контракт

- Discovery читает страницы50 с `fields=status,assignee`: ID/key, статус и стабильный
  ключ исполнителя. Нет summary/спринтов/чтения каталога полей. Терминальные статусы
  исключаются числовым JQL и проверяются в ответе. Отсутствие ID не означает
  переназначение/удаление. Старые вновь назначенные IDs не теряются из-за high-water.
- Только ранее неизвестные IDs (до50durable pending) получают полный `Issue` read,
  по одному за tick. Перед импортом повторно проверяются исполнитель и статус.
  Обнаружение не перезаписывает известные задачи, их ошибки, связи и ReadAt.
- Сохранённые обновляются отдельно по одной задаче, вне зависимости от текущего
  исполнителя. Размер текущего обхода фиксируется до чтения; новые импорты не
  удлиняют его. Terminal rows пропускаются.404сохраняет старые данные/время и локальную
  ошибку, не останавливая соседние задачи. Общие ошибки Jira используют прежний
  addressed AInbox recovery; pending/context не сбрасываются.
- Два независимых cursor/due time живут в optional owner-local `JiraLoading`.
  Старый snapshot читается без eager migration. При одновременной готовности
  направления чередуются под прежним admission1/Jira1; одна работа за tick, без
  второго worker или unbounded queue. NextAt — ближайший due; каждый обход
  планируется через час после своего завершения. Реальный час ожиданием не проверен.
- Новые команды `discover` и `refreshKnown` сбрасывают только своё направление.
  Прежний `refresh` по-прежнему запрашивает оба, digest/receipt replay сохранены.
  `pause`/CAS, связь, аккаунт, настройки и terminal policy защищают от поздних ответов.
- UI: «Найти новые задачи» / «Обновить сохранённые», отдельные время и очередь/ход;
  не менять last success при старте/ошибке. «Обработано» не выдаёт пропущенный
  terminal row за подтверждённое Jira-чтение. Нового экрана/скрытых секций нет.

## Проверки и повторение

`Program.cs`:35production-source checks с синтетическим HTTP: лёгкая проекция,
new-only hydration, lower old ID, сохранение истории, независимый replay/reset,
поштучный результат и задержка, общий gate, fairness, fixed refresh size, restart,
404, terminal/reassigned при hydration, in-flight policy, malformed light page,
JQL injection, capacity retry и legacy snapshot/receipt.

`browser.mjs`:5actual-bundle controlled Chrome checks: отдельные команды, блокировка
дубликата, независимые действия, прежние времена при Queued, частичный результат,
сохранение ввода и данных при ошибке, типографика/overflow. Дополнительно регрессии
checkbox filter10 и terminal editor6 в Chrome.

`../TasksWorktreeActionsSmoke --loading --terminal-policy --status-selection --mr-recovery`:
реальные private hosts/DLL/HTTP, light discovery без reread известных, готовый первый
результат при held second, pause/late guard, restart/6collections. Jira/planner — fixtures,
Git creator настоящий в отдельных временных репозиториях. Начальная загрузка51задачи
теперь поштучная, поэтому timeout fixture увеличен, не ускорялся production worker.

`installed.mjs`: actual installed0.1.30 в видимом maximized Chrome. **Одна локальная
команда discover** через настоящую кнопку и read-only обращения к Jira. Дожидается
нового timestamp именно в UI, проверяет176known rows/data/ReadAt, policy и исходную
связь TRAVELLINE-35160 без изменений. Reload не повторяет команду. Все прочие browser
POST запрещены. Полный refresh известных на live Jira специально не запускается;
эта ветка проверена private host/controlled browser.

```powershell
$id = '<свой-session-id>'
$env:PLAYWRIGHT_MODULE = 'C:\Users\denis.aktuganov\AppData\Local\Temp\opencode\workshop-images-browser-itr048-dc8cee\node_modules\playwright\index.mjs'
./scripts/invoke-verify.ps1 -SessionId $id -Command 'dotnet run --project tests/TasksLoadingSmoke/TasksLoadingSmoke.csproj -- artifacts/loading-source-repeat-01'
./scripts/invoke-verify.ps1 -SessionId $id -Command 'node tests/TasksLoadingSmoke/browser.mjs artifacts/wish6-tasks-0130-final2/tasks artifacts/loading-browser-repeat-01'
./scripts/invoke-verify.ps1 -SessionId $id -Command 'node tests/TasksLoadingSmoke/installed.mjs artifacts/loading-installed-repeat-01'
```

Все output paths должны быть новыми. Installed script требует включённое наблюдение,
доступную кнопку нового поиска и существующую исходную связь, не создаёт их сам.
Скриншот: `artifacts/wish6-loading-installed-final3/installed-independent-loading.png`.
Все прогоны — реальное maximized окно Google Chrome, `viewport:null`; размер не задаётся.

`diagnose-installed.mjs <new-output>` — только GET, 12секунд наблюдает UI/poll/API.
Флаг `--discover` дополнительно нажимает одну локальную discovery-кнопку. На данном
Playwright `waitForFunction(async()=>false)` вернул false вместо timeout; именно
поэтому старый installed test рано фиксировал timestamp и потом ждал его возврата.
Причина подтверждена `artifacts/wish6-loading-ui-diagnostic-04`, UI/poll исправны.
Итоговый сценарий использует синхронный предикат фактического UI; ожидание не
ослаблялось и production код ради теста не менялся.

Ограничения: полный sequential refresh может занимать дольше прежнего batch50, но
сохраняет каждый результат сразу. Скорость реального полного обхода, реальный LLM,
час wall-clock ожидания, другие разрешения/узкий экран не проверены. Изображение
концепта не является установленным UI; его идеи не применяются без выбора человека.
