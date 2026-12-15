# Независимый read-only анализатор — ITR-002

## Текущий основной сценарий: HistoryNavigation — ITR-064–068

Новый анализ — адресное исследование, а не полный scan/synthesis. Старые разделы ниже описывают архивную реализацию и её исторические проверки. Production dispatch и controls старого режима отключены; нет FullAudit toggle.

Агент сначала получает компактные переходы/длительности и выданные HTTP ссылки. Ответ JSON `{action, conclusion, links}`: `inspect` открывает 1–4 точных выданных URL, `finish` сохраняет адресный отчёт. Каждый turn persisted; контекст — bounded working summary + новые запрошенные материалы, не весь архив/все старые notes. Общие лимиты 100/30, deny-all, no arbitrary HTTP/tools. Completed не означает exhaustive review. Unknown native dispatch/creation/rejected answer требуют отдельного восстановления, не blind resend.

Материалы: `/navigation/history/{page}`, `executions/{index}`, `sessions/{execution}/{page}`, `records/{file}/{section}/{execution|all}/{index}/{offset}`, `sections`, `section/{name}/{offset}`, `files/{page}`, `file/{file}/{offset}`. Все URL внутри одного analysis и read-only snapshot reader. Последние два пути позволяют выбрать sidecars, но не требуют их полного чтения.

Повтор новой controlled проверки (без платной модели):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-уникальный-ID>' -Command 'dotnet run --project tests/TaskAnalystSmoke -c Release -- --navigation --browser'
```

Точный browser script: `C:\Users\denis.aktuganov\Desktop\boy-scout\tests\TaskAnalystSmoke\navigation-browser.cjs`. Fixture запускается автоматически. Видимый Google Chrome, maximized/viewport:null, затем явно проверяется узкое окно. Проверяются report-first, lazy timeline16→20, точные seconds/null, реальные source links, archive780 только по запросу, A→B→A и idempotent lost-pause-response. `NavigationChecks.cs` проверяет HTTP/native adapter/SQLite, pre-use contracts, restart, finish gate, unknown dispatch/drain, budget, default POST и запрет legacy actions.

`--navigation-snapshot <existing snapshot directory>` читает frozen bytes без live DB writes/model calls и сравнивает все compact timings/79 executions с исходником. Не доказывает качество реального отчёта.

`invoke-installed-navigation-canary.ps1` запускает private fixture на exact published DLL/UI bytes; это не настоящий новый live analysis. `navigation-installed.cjs <loopback-task-url> <output>` отдельно проверяет работающий UI GET-only, не создаёт/не возобновляет анализ. `invoke-navigation-preservation.ps1 capture|verify -Output <new-or-existing-directory>` сохраняет backup/fingerprints и сверяет ALL historical SQL/API notes, исходный original543, inactive native chats/runtime. Все проверки — через invoke-verify. Полный update запускается отдельно штатной командой, не внутри verify.

## Изолированный реальный benchmark — ITR-055

`RealModelBenchmark.cs` — отдельный **платный эксперимент**, не обычный smoke/CI и не часть controlled `--range-prototype`.
Не запускайте реальные вызовы без отдельного согласия пользователя на модель/число/время. Текущий сценарий:
8 независимых whole-unit root packets из private ITR-054 plan, сначала serial8, затем parallel8/max4;
`openai/gpt-6.1-sol/high`, один общий максимум16dispatch/20min. Это не resume/управление живым анализом№7.

- `--real-model-benchmark prepare <private-plan.json> <NEW-artifacts-directory>` — build/проверка plan и подготовка входов, **0 модельных вызовов**.
- `--real-model-benchmark execute-authorized-16 <private-plan.json> <prepared-artifacts-directory>` — только после отдельного согласия;
  создаёт16новых deny-all native sessions через existing authenticated shared-service connection, проверяет model/instructions/input,
  сохраняет ответ/тайминги/usage. One-shot `execution-started.json` запрещает повтор даже при неизвестном исходе.
  Не удаляйте marker и не повторяйте model call ради «починить проверку». Ошибка после отправки требует разбора/решения человека.
- Нет host retry/repair/judge calls. При native retry/tool/compaction/error отправки останавливаются; cleanup касается только своих sessions
  и подтверждает отсутствие их в active. Сохранённые raw answers/messages/context не удаляются.
- `audit-real-benchmark.cjs <completed-artifacts-directory>` — отдельная **offline** проверка всех8пар byte identity/model/JSON/IDs/tokens;
  создаёт `paired-audit.json` и `paired-conclusions.md`. Не отправляет запросы модели и не заменяет ручную проверку смысла по источникам.
- Все три команды выполнять через `scripts/invoke-verify.ps1 -SessionId <свой-ID> -Command '...'`.
  Входы/ответы содержат частные материалы задачи; не публиковать artifacts автоматически.

Serial-first порядок, provider cache/load и stochastic ответы ограничивают выводы. Один замер8root packets не доказывает
качество/длительность полного832-file анализа или готовность production range receipts/repair/synthesis.

## Общие блоки и крупные текстовые пакеты — ITR-048

Новые текстовые запросы используют `projectionVersion=3`, `shared-records-v3`. Существующие v1/v2 не меняют caps/offsets.
При явном продолжении Paused v1/v2 создаётся единственный successor на прежнем snapshot, ВСЕ completed notes сохраняются
как Historical; новое projection coverage начинается с нуля. Установка/просмотр ничего не запускают. Запросы с изображениями
пока сохраняют v2 path: для них не подтверждён visual token budget, автоматического перехода на v3 нет.

V3 готовится по всему pinned набору в FileId-порядке. Точные v2 blocks сравниваются по SHA и node content. Первая
definition хранит содержимое; последующие — `["shared-ref",id,{fileId,snapshotId,path,sourceSha256,offset,end}]` при
сохранении OWN firstLocation/occurrence. Canonical offsets относятся к закреплённой v3 projection, не raw source.
Обратная сборка alias проверяется точно. Кэш analysis/version-scoped; все per-file hashes/lengths закреплены в БД.
Если части кэша нет, восстанавливается весь детерминированный набор, а не независимый файл с другими смещениями.

Host не отправляет новые shared refs без смысла: canonical bytes уже находятся в текущем packet либо `content.sharedContext`
содержит saved completed Review notes с source slices, покрывающими canonical definition. До канонического Review
зависимый alias ждёт, а очередь читает другие готовые sources. Historical notes не являются canonical coverage.
Shared context — интерпретации, не исходный текст/новая authority; перед первым/повторным dispatch это сообщается analyst,
ALL notes остаются в синтезе. Прежняя передача фидбек-координатору удалена;
отчёт остаётся доступен пользователю в анализе задачи.

Review data ≤96000 chars, shared interpretation context ≤24000 chars, input JSON ≤384KiB; units целые, максимум16 sources.
При исчерпании context места остаток unit остаётся в очереди; conclusions не обрезаются. Перед свежим v3 вызовом host
читает authenticated native `api/model?location[directory]=...` и проверяет выбранный OpenAI model active/enabled/limits.
UTF-8 bytes(input+system)+16384 — консервативная верхняя граница byte-level text tokens, не приблизительный tokenizer.
Она должна поместиться в input и context с резервом ВСЕГО advertised output. Неизвестный provider/missing limits/малый
budget дают сохраняемую паузу без отправки/обрезания. Recovered completed answer повторного model вызова не требует.
Самостоятельный BPE не реализуется; Microsoft.ML.Tokenizers/SharpToken исследованы, но неподтверждённый mapping GPT6.1
не выдаётся за точный подсчёт. Новых packages нет. Циклы100/30 и ручные паузы не меняются.

`--cumulative` включает `SharedAnalysisChecks.cs`: real production HTTP/native adapter/model preflight, v2→v3 upgrade,
canonical dependency contexts, 96k actual packets, bounded full notes/ALL synthesis, cache rebuild/integrity и parent fencing.
`--cumulative --browser` показывает v3 в видимом Chrome/start-maximized/viewport:null, затем проверяет узкое окно.
Controlled adapter не доказывает качество/стоимость/скорость реальной модели.

Production-plan replay существующего snapshot, БЕЗ модели и live DB:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-уникальный-ID>' -Command 'dotnet run --project tests/TaskAnalystSmoke -c Release -- --shared-projection C:/Users/denis.aktuganov/AppData/Local/todo-graph-v2/material-snapshots/37db93da01114b8fba22db7b003d91bb/d32863e96c0b4d0ea73d8240569cfdaf/176e5046ed7a49a6876c8bb2e486b9ff artifacts/task-analysis-shared-projection/<новый-каталог>'
```

`SharedProjectionReplay.cs` создаёт private byte-identical копии материалов/отдельную schema-only SQLite и вызывает
настоящие shared projection/planner/encoder/budget/VerifyCompletion. Вместо модели сохраняет явно synthetic coverage notes
по4900 chars для измерения стоимости dependency context. Их нельзя считать выводами/качеством анализа. Все files/units,
alias dependencies, offsets, actual serialized input и окончания coverage проверяются. Результат `shared-projection-result.json`
содержит только агрегаты. Исходные источники/live DB не пишутся; runtime не используется. Реальное число production packets
с контекстом может отличаться от436 у прежнего упрощённого ITR-047 spike.

## Компактная очередь и ETA — ITR-045

ITR-045 ввела `projectionVersion=2` (`typed-records-v2`); теперь это совместимый прежний текстовый/image path. Уже сохранённый v1 не меняет представление/offsets.
В complete/partial immutable snapshot раскрываются JSON-объекты/массивы, сохранённые внутри строк (максимум 8 уровней);
точные длинные повторы и большие структурные группы заменяются типизированными content-addressed ссылками **внутри файла**.
Короткие уникальные скаляры остаются inline: ссылки не должны раздувать их. Unknown fields, distinct array occurrences,
original SHA/JSON pointers и derived decodedPointer сохраняются. Исходное форматирование encoded JSON остаётся в архиве;
нормализованное покрытие не равно raw/visual coverage. Не-JSON/неподдержанный текст не пропускается.

Очередь состоит из целых bounded JSONL units (≤7000 chars; Review envelope ≤12000 chars/96KiB), большие строки — явные
строковые части с SHA/порядком. Facts перед definitions/refreshes; источники обходятся раундами, большой файл не
блокирует transcript до своего полного чтения. Все размеры вычисляются до первого модельного пакета. Derived cache
хранится рядом с material-snapshots в `analysis-projections/<analysisId>/`, hash/length закреплены в БД; он не меняет архив.

`CompactProjectionChecks.cs` проверяет deterministic projection, unknown/hostile tags, encoded JSON, точную сборку строк,
границы Unicode, bounded records, исходные hashes. Read-only replay реального снимка (не анализирует его моделью):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-уникальный-ID>' -Command 'dotnet run --project tests/TaskAnalystSmoke -c Release -- --compact-projection C:/Users/denis.aktuganov/AppData/Local/todo-graph-v2/material-snapshots/37db93da01114b8fba22db7b003d91bb/d32863e96c0b4d0ea73d8240569cfdaf/176e5046ed7a49a6876c8bb2e486b9ff --all'
```

Результаты `artifacts/task-analysis-algorithm/compact-result.json`, `compact-all-result.json`: объём и CPU подготовки,
а **не** доказательство скорости/качества живой модели. Model calls/source writes=0.

`--cumulative --browser` дополнительно проверяет whole-unit packets, pre-measure, cache integrity, незастревание на большом
файле, v1 Paused → один linked v2 successor на прежнем снимке с ВСЕМИ прежними notes, запрет resume parent после successor.
UI показывает original/normalized/remaining, долю полного измеренного набора, warming-up и range ETA/цикл. Fixture ETA
использует явно заданные sample durations; действия анализа выполняются только в изолированной БД.

Detail API: `canOptimize=true` только для v1 cumulative Paused без successor. Явный POST `.../analyses/{id}/continue`
с `{requestId}` создаёт v2 successor (idempotent); просмотр/установка приложения этого не делает. Старый report/notes/
offsets не переписываются; новое projection coverage начинается с нуля. Обычное `pause|resume` для v2 сохраняет тот же ID.

`progress.estimate`: rolling активное время последних пакетов с учётом worker cadence/наблюдаемого промежутка внутри
одного budget cycle. Ручные паузы и неизвестные recovered timings не используются как скорость. Менее 3 measured reviews
→ WarmingUp. Диапазон охватывает pending text + приближённое дерево all-note synthesis; неизвестные источники/пока
неизмеренный synthesis явно помечены. `estimatedCycleSeconds` ограничен остатком времени/пакетов и общего разбора;
Paused не имеет тикающего cycle countdown. Это прогноз при текущих условиях, не SLA или денежная квота.

`compact-installed-guard.cjs capture|verify <task-url> <paused-analysis-id> <output-directory>` — GET-only pre/post-update:
постранично хеширует ВСЕ notes, report/files/analysis, требует Paused без successor и отсутствия активных runtime проекта.
Capture создаёт `paused-before.json` только если файла ещё нет; verify требует неизменность baseline и доступность
explicit v1 optimization (`canOptimize=true`), ничего не запускает. Для новой установки используйте отдельный output,
не перезаписывайте прежнее доказательство. `installed-recovery.cjs` отдельно сохраняет/проверяет terminal historical details.
`frozen-chain-installed.cjs capture|verify <task-url> <output>` дополнительно хеширует все Paused/terminal analyses и
все их notes постранично (без computed ETA/canOptimize). Активные analyses не приостанавливает, а отказывается от capture.
`compact-installed-guard.cjs` сохраняет исходную projectionVersion (v1/v2); после upgrade приложения старый анализ не
должен изменить её автоматически, но должен показать canOptimize=true. Каждый update использует новый каталог baseline.

## Offline замер количества вызовов — ITR-047

`PacketVolumeChecks.cs` / `--packet-volume <snapshot-directory> <new-output-directory>` сравнивает текущие v2 whole units
с точным sharing уже выделенных blocks **между файлами**. Hash и node content сверяются вместе; сохраняются каждое
появление/firstLocation, file/SHA и границы units. Проверяется побайтовое восстановление каждого заменённого unit и
полное покрытие всех files/units каждым расписанием; никаких summaries или удаления записей. Inline literals и похожие,
но не идентичные тексты не объединяются. `global-ref` — только test experiment, production этот формат не поддерживает.

Dry run сравнивает 12k/48k/96k/192k chars с отдельными input UTF-8 caps 96KiB/256KiB/512KiB/1MiB, whole-unit packing,
round-robin и максимумом 16 sources. Actual serialized JSON проверяется, контракт system считается отдельно; envelope
содержит запас 1024 chars. Большие caps не выдаются за допустимые текущие limits или за проверенный token/context budget.
Synthesis calls — явно обозначенные сценарии длины notes, не прогноз качества/скорости. Model/DB/source writes=0.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-уникальный-ID>' -Command 'dotnet run --project tests/TaskAnalystSmoke -c Release -- --packet-volume C:/Users/denis.aktuganov/AppData/Local/todo-graph-v2/material-snapshots/37db93da01114b8fba22db7b003d91bb/d32863e96c0b4d0ea73d8240569cfdaf/176e5046ed7a49a6876c8bb2e486b9ff artifacts/task-analysis-packet-volume/<новый-каталог>'
```

Результат `packet-volume-result.json` содержит только counts/hashes/limits, не исходные документы. Режим запускается до
создания smoke-host, не подключается к live runtime и не использует его derived cache/DB. Тестовые/документальные изменения
не требуют установки приложения. Меньше вызовов не означает пропорциональное ускорение модели.

## Выводы на первом экране — ITR-043

`--cumulative --browser` проверяет текущую структуру вкладки анализа: выбранный анализ виден при закрытой истории;
«Выводы / Итоговый отчёт / Материалы» доступны с клавиатуры. Более 20 сохранённых заметок загружаются через настоящую
пагинацию API, новые сверху; historical/review/synthesis различимы. Переключение вкладок, polling и новый вывод не
переключают раскрытое заключение. Проверяются отдельный final report, legacy report, группировка ограничений,
обработанные символы/частично прочитанный файл, notes GET failure/retry, пауза/возобновление и composer нового анализа
с lost accepted response. Из браузера шесть writes только в изолированную fixture: pause/resume/retry и new request/retry;
вопрос/состояние исходной fixture-задачи неизменны. Preview — начало сохранённого текста, не новый модельный вывод.

GET-only проверка установленной UI на существующем cumulative анализе (НЕ запускает/останавливает его):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-уникальный-ID>' -Command '$env:TODOGRAPH_PLAYWRIGHT = Join-Path $env:USERPROFILE ''.config/opencode/node_modules/playwright''; node tests/TaskAnalystSmoke/conclusions-installed.cjs http://127.0.0.1:5207/projects/37db93da-0111-4b8f-ba22-db7b003d91bb/tasks/d32863e9-6c0b-4d0e-a73d-8240569cfdaf artifacts/task-analysis-conclusions-ui'
```

Скрипт: `C:\Users\denis.aktuganov\Desktop\boy-scout\tests\TaskAnalystSmoke\conclusions-installed.cjs`.
Headful Chrome/start-maximized/viewport:null, узкое настоящее окно, screenshots/размеры/overflow/errors и проверка
отсутствия writes. Ручной источник живой модели — данные существующего анализа, не результат проверочного запуска модели.

## Накопительный анализ — ITR-042

Основной старый запуск ниже проверяет legacy-протокол с явным test-only отключением cumulative default.
Новый production default проверяется отдельно, включая HTTP/SQLite/реальный adapter и видимый Chrome:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-уникальный-ID>' -Command '$env:TODOGRAPH_PLAYWRIGHT = Join-Path $env:USERPROFILE ''.config/opencode/node_modules/playwright''; npm.cmd run build:todo-graph; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/TaskAnalystSmoke -c Release -- --cumulative --browser }'
```

Без браузера: тот же `dotnet run ... -- --cumulative` через invoke-verify.ps1.
`CumulativeChecks.cs` проверяет полный bounded projection queue, отдельные notes/provenance и all-note synthesis,
паузы budget/user (в том числе до worker visit), exact restart delivery, отвергнутую prose-сводку без продвижения,
lost-response resume/revision/ownership guards и legacy upgrade с 25 сохранёнными notes/пагинацией без переписывания отчёта.
`cumulative-browser.cjs`: вкладка «Анализ», настоящий pause/resume POST, lost accepted response/тот же requestId,
same analysisId после reload, conclusions-first UI и composer (см. ITR-043 выше), visible Chrome/start-maximized/viewport:null
и narrow реальным окном, 14px controls/16px body.
Модель/native interrupt контролируются fixture: это не live-model доказательство качества аудита пользовательской задачи.

После штатной установки:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-уникальный-ID>' -Command '$env:TODOGRAPH_PLAYWRIGHT = Join-Path $env:USERPROFILE ''.config/opencode/node_modules/playwright''; $env:TODOGRAPH_SMOKE_UI = ''artifacts/todo-graph/wwwroot''; dotnet run --project tests/TaskAnalystSmoke -c Release -- --cumulative --browser --installed-api artifacts/todo-graph'
```

API/Infrastructure SHA сверяются с опубликованными; isolated host обслуживает опубликованные UI-файлы.
Данные установленного приложения и live analysis POST не используются. `installed-recovery.cjs capture|verify`
отдельно сверяет неизменность реальных прежних отчётов/receipts и API/UI ready только GET-запросами.

Новые read-only API: GET `.../analyses/{id}/notes?after=<last-id>` (20 выводов/страница).
POST `.../analyses/{id}/pause|resume` принимает `{requestId,expectedRevision}`: resume разрешает новый цикл с теми же
сохранёнными лимитами; retry requestId не обновляет квоту второй раз. Статусы Paused/Pausing не terminal и не handoff.
Limits приходят в history page до запуска, current budget/progress — в detail. Completed означает законченный разбор
доступной полной текстовой проекции и синтез всех notes, а не наличие отсутствующих источников/визуальную оценку UI.

Из корня репозитория:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId task-analysis-8f3a61 -Command 'dotnet run --project tests/TaskAnalystSmoke/TaskAnalystSmoke.csproj'
```

UI + новый изолированный API + видимый Google Chrome (production UI собирается под той же блокировкой):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId task-analysis-8f3a61 -Command 'npm.cmd run build:todo-graph; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/TaskAnalystSmoke/TaskAnalystSmoke.csproj -- --browser }'
```

Браузерный сценарий: `C:\Users\denis.aktuganov\Desktop\boy-scout\tests\TaskAnalystSmoke\browser.cjs`; его HTTP/SQLite fixture — `BrowserUiFixture.cs` в том же каталоге. Команда выше создаёт новый живой изолированный host и fixture.json; старый fixture.json после остановки host не является самостоятельным стендом для повтора. Chrome запускается headful/start-maximized/viewport:null; narrow проверка изменяет настоящее окно через CDP, не viewport.

Сохранённый сценарий: `tests/TaskAnalystSmoke/Program.cs`, модельный/native wire: `tests/TaskAnalystSmoke/Wire.cs`. Результаты — `artifacts/task-analyst/<guid>/result.json` и изолированная SQLite с evidence snapshots.

## Что действительно исполняется
- Production queue/runner/worker, endpoints, model adapter и forensic collector на изолированной SQLite.
- Authenticated настоящий WebSocket MCP; реальный caller-bound bridge и fragment/read/review persistence.
- История нынешнего и Superseded runs, дочерний чат, архивные captures и более 20 файлов для проверки пагинации.
- Отдельные read receipts и содержательные review notes; хвост файла не создаёт full-read receipt, optimistic report не делает pending coverage полным.
- Отказ для missing/foreign caller, paths вместо alias, лишних аргументов, oversized read, shell/edit и преждевременного Reviewed.
- Готовый ответ → durable raw-result checkpoint → host shutdown до сохранения итогового отчёта → новый runner забирает тот же ответ без нового модельного вызова. Ответ, не закреплённый до потери tools/host, консервативно не принимается.
- Mid-review shutdown → тот же chat и сохранённый read-through; прерванный message fence-ится новым recovery message ID, истёкшая abandoned lease восстанавливается, конкурирующий runner не запускает вторую работу.
- Unknown chat creation и unexpected permissions fail-closed, без нового неявного чата/перезаписи сторонних прав.
- Native outage, исторические материалы и SHA corruption → честный Partial/Blocked.
- Известный пропуск task supplement/coordinator источника — явный gap BSR-000306, не fake Completed.
- Настоящие handlers завершают **изолированную fixture-задачу**, затем scheduler → material worker → analyst worker сохраняют отдельный automatic итоговый отчёт. Ответ человека для завершения задаёт тест, **не анализатор**.
- До явного fixture completion сравнивается точная неизменность task question/interaction/state и определения процесса; нет implicit feedback handoff.
- Public history скрывает model input, lease owner и полные отчёты; detail API проверяет project ownership.

## Чего сценарий не доказывает
Ответы native/model управляемые; это не проверка реальной модели, её качества, стоимости или live-native dispatch idempotency. Полнота понимания не выводится из количества прочитанных символов. Чтение и метаданные review проверены независимо.

В режиме `--browser` дополнительно проверяется production UI:
- Отдельная вкладка задачи «Анализ», не этап процесса: запрос анализа сохраняет настоящий human question/interaction.
- История из 25 seeded terminal UI-состояний, paging, interim/final/manual/automatic/failed/partial и file read/review/gaps; эти старые отчёты — fixture-данные, не вывод реальной модели.
- Настоящий ручной POST → queue/material/analyst workers → новый сохранённый отчёт; повтор active button без POST.
- Потерянный уже принятый HTTP-ответ, disabled double-click, повтор с прежним requestId и ожидание завершения **именно повторно выбранного** анализа, без ложного совпадения со старым готовым отчётом.
- Необязательный комментарий ручного запуска: многострочный ввод → настоящий POST/SQLite → frozen input/native prompt; отображение в истории как текст, без исполнения HTML. Потерянный ответ сохраняет и ID, и comment; поле блокируется до подтверждения. Automatic-отчёт не получает выдуманного комментария.
- Запоздалый detail не заменяет другой выбранный отчёт; polling не закрывает coverage; история/detail GET failures имеют безопасные retries.
- Sanitized Markdown (script не исполняется), no-run disabled и reload сохранённой истории.
- Настоящие широкое/узкое окна Chrome: 14px buttons, 16px report/body, отсутствие page overflow/обрезания длинных русских строк. Сохраняются `analysis-controls-{maximized,500}.png`, `analysis-report-{maximized,500}.png` и `browser-result.json`.
- От браузера ровно пять записей: первый POST, lost-response/retry пара нового анализа и lost-response/retry пара historical continuation. Никаких task answers/approvals/stop/refresh/process writes. Fixture release вызывается вне страницы, только на её изолированном host.

Автоматическая передача координатору, применение предложений, parallel improvements и self-update здесь не реализуются. Общий OpenCode, установленные API/UI, пользовательские процессы/задачи и ServiceManagement runtime не запускаются и не меняются.

Ожидаемые warnings в негативных случаях: неизвестный исход создания чата и посторонние permissions. Они должны дать сохранённый Failed, а не перезапуск/новые полномочия.

## Адресные материалы исполнения — ITR-037

`StructuredChecks.cs` проверяет фактически переданный каталог/контракт `analysis_entries`, фильтр по execution/run/stage,
messages с продолжением большой записи, ссылки вместо inline-base64, caller/alias/input guards и неизменность raw coverage.
Оригиналы остаются доступными через `analysis_read`; offsets проекции нельзя цитировать как offsets исходного файла.
Существующий in-flight envelope не переписывается: старый анализ может продолжать пользоваться прежними raw tools.

Read-only повтор нового инструмента на **существующем** снимке, без модели, живых task/analysis POST и без чтения живой БД:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-уникальный-ID>' -Command 'dotnet run --project tests/TaskAnalystSmoke -- --replay-snapshot http://127.0.0.1:5207/projects/37db93da-0111-4b8f-ba22-db7b003d91bb/tasks/d32863e9-6c0b-4d0e-a73d-8240569cfdaf d4eaf2df-81b3-4d62-9777-ffe455702e7f 6df3612b-4793-4289-bd30-3ba15794996b'
```

Скачивает архив через GET, проверяет SHA и использует копию в `%LOCALAPPDATA%/Temp/opencode/analysis-entries-<guid>` с изолированной SQLite.
В `result.json` — число вызовов, объём и original JSON pointers. Причину разницы календарного времени этот технический повтор не устанавливает.

После штатной установки тот же replay запускается с `-c Release` и дополнительными аргументами
`--installed-api artifacts/todo-graph/TodoGraph.Module.dll`: до проверки SHA загруженной API-сборки должен совпасть
с опубликованной. Это проверка установленного кода на сохранённом срезе, не новый анализ живой моделью.

## Прогресс записей — ITR-039

Основная команда smoke выше дополнительно проверяет:
- реально переданные native catalog/permissions и analyst contract для `analysis_progress`/`analysis_entry_review`;
- фрагмент -> прерывание host -> новый runner/tools с тем же native chat/turn -> точный read-prefix и note -> оставшееся чтение -> Reviewed;
- новый экземпляр tools получает Reviewed-вывод без повторной выдачи текста;
- 25 записей/две страницы прогресса, exact original indices, отсутствие переноса на другой snapshot/file alias;
- хвост не создаёт полный prefix, source SHA и renderer SHA перепроверяются, revoked lease/foreign caller не пишут прогресс;
- raw whole-file completeness не повышается; итог по-прежнему Partial, никакого автоматического нового модельного прохода;
- rollback/re-upgrade **только новой** AddTaskAnalysisEntryProgress сохраняет прежние analysis/file rows и не backfill-ит receipts. Известный отдельный исторический DropColumn rollback (BSR-000295) этим не исправляется и не объявляется пройденным.

`SnapshotReplayChecks.cs` теперь сохраняет read receipts всех выданных записей в изолированной БД и проверяет
восстановление точной Blocked-заметки новым tools instance без повторной выдачи текста. Технический replay не маркирует
живую историю содержательно разобранной. В `result.json` добавлены `entryReceipts` и `restoredCheckpoint`.
Продолжение завершённого Partial и UI-кнопка добавлены следующим отдельным шагом ITR-040.

## Продолжить анализ из карточки — ITR-040

`ContinuationChecks.cs`: реальный POST/SQLite/native adapter проверяет atomic copy (включая fault rollback), concurrent/retry single successor,
exact snapshot/file/entry notes/image transfer, immutable parent, новый чат/контекст previousPass до tools и отсутствие collector,
active/ownership/Completed/missing-snapshot/request-identity guards. Старый отчёт передаётся как DATA; lineage виден в анализе задачи.

Режим `--browser` (`browser.cjs`) проверяет в видимом maximized Chrome дополнительно реальный linked continuation,
потерянный уже принятый ответ/тот же RequestId, disabled double click, неизменный прежний отчёт/срез, parent/successor navigation,
перенос аналитической заметки без повторного чтения и wide/narrow typography с длинной русской подписью. Фикстура изолирована;
native/model ответы управляемые. Это не live-model проверка качества.

Если Playwright установлен в конфигурации OpenCode, передавайте предусмотренный путь явно (новая установка пакетов не нужна):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-уникальный-ID>' -Command '$env:TODOGRAPH_PLAYWRIGHT = Join-Path $env:USERPROFILE ''.config/opencode/node_modules/playwright''; npm.cmd run build:todo-graph; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/TaskAnalystSmoke -c Release -- --browser }'
```

Read-only проверка **установленной** кнопки на реальной задаче (кнопка НЕ нажимается, non-GET заблокированы):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-уникальный-ID>' -Command '$env:TODOGRAPH_PLAYWRIGHT = Join-Path $env:USERPROFILE ''.config/opencode/node_modules/playwright''; node tests/TaskAnalystSmoke/installed-continuation.cjs http://127.0.0.1:5207/projects/37db93da-0111-4b8f-ba22-db7b003d91bb/tasks/d32863e9-6c0b-4d0e-a73d-8240569cfdaf artifacts/task-analysis-continuation-installed'
```

Сохраняет `installed-result.json` и wide/narrow screenshots, сравнивает исходные report/analysis/file metadata до/после.
Для живого модельного продолжения требуется отдельное явное действие пользователя.

## Восстановление инструментов после перезапуска API — ITR-041

`RecoveryChecks.cs` выполняется основной командой smoke. Настоящий разрыв WebSocket отменяет прежнее ожидание,
прерывает только analysis-chat и заново подключает те же шесть caller-bound tools. Durable AgentTurn/AgentTurnState
отделяют поздний outage-report от нового запроса продолжения. AgentReport checkpoint сохраняется до teardown:
готовый ответ после shutdown не требует нового модельного вызова. Максимум три восстановления на анализ;
перезапуск host не обнуляет бюджет. Терминальный Partial сам не продолжается и старые отчёты не переписываются.

Проверяются реальные HTTP/SQLite/WebSocket adapter/runner, но модель и native interrupt управляются fixture.
Shutdown моделируется отменой host token и новым runner; это не остановка общего установленного OpenCode.
После штатной публикации полный operational smoke проверяет SHA загруженных API/Infrastructure сборок против установленного экземпляра:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-уникальный-ID>' -Command 'dotnet run --project tests/TaskAnalystSmoke -c Release -- --installed-api artifacts/todo-graph'
```

Состояние in-flight до введения checkpoint мигрируется как Running для восстановления, terminal history остаётся неизменной.

`installed-recovery.cjs capture <task-url> <output-directory>` перед обновлением фиксирует хеши terminal analysis detail;
`verify` после обновления проверяет неизменность отчётов/coverage/snapshot metadata и HTTP-готовность API/UI.
Оба запуска — `node tests/TaskAnalystSmoke/installed-recovery.cjs ...` внутри `invoke-verify.ps1` со своим SessionId.
Только GET; live analysis/continuation/исходная задача не изменяются. Сохранённый результат — `installed-result.json`.

Повтор проверки комментария с ID своей сессии (видимый Chrome, изолированные host/SQLite):

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId '<свой-уникальный-ID>' -Command 'npm.cmd run build:todo-graph; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/TaskAnalystSmoke -- --browser }'
```
