# Чат координатора задачи

Изолированная проверка чата на основной вкладке «Диалог». Не вызывает установленный TodoGraph, не меняет пользовательские задачи и не запускает проектные приложения. HTTP endpoints, SQLite migrations/repositories, coordinator и stage worker настоящие; ИИ, реестр чатов и native OpenCode adapter управляемые.

## Повтор

Из корня `D:\Projects\boy-scout`:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId task-supplements-recheck-7b92c4 -Command 'npm.cmd run build:todo-graph; if ($LASTEXITCODE -eq 0) { dotnet run --project tests/TaskSupplementsSmoke/TaskSupplementsSmoke.csproj -- --browser }'
```

Для другой агентской сессии использовать её собственный стабильный SessionId. `--browser` открывает видимый Google Chrome с `--start-maximized`, `viewport:null`; затем изменяет размер реального окна до 500 px. Без флага выполняется только HTTP/SQLite/worker часть.

Фокусированная цепочка solution/UI/new smoke с собственными configured approval/native stop guards + migration/late-result/independent-runs regressions под одной блокировкой:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId task-supplements-recheck-7b92c4 -Command '& ./tests/TaskSupplementsSmoke/verify.ps1'
```

UI script: `D:\Projects\boy-scout\tests\TaskSupplementsSmoke\browser.cjs`. Он запускается fixture автоматически, когда её ephemeral HTTP host работает. Зависимость Playwright берётся из существующего `%USERPROFILE%\.config\opencode\node_modules\playwright` либо `TODOGRAPH_PLAYWRIGHT`; новые npm dependencies не добавляются.

Старый `ITR103WorkflowSmoke` исключён из этой цепочки: его browser.cjs жёстко использует headless Edge (BSR-000304) и имеет отдельную устаревшую проверку вкладок (BSR-000245). Не запускается другим браузером без согласования и не изменяется ради этой задачи. В новом сценарии настоящий requiresApproval + обязательный checkbox остаются неотвеченными после отправки дополнения.

Старый `ITR089StopSmoke` запускался с каноническим Temp root: доходит до paused-save race и падает HTTP 500 / SQLite locked — уже известный BSR-000239. Он не исправлен и не считается прошедшим. Для воспроизведения включить `-IncludeLegacyStop` в вызов `verify.ps1`; тогда цепочка возвращает ненулевой код при этом отказе. Проверки остановки именно нового coordinator/worker выполнены отдельными сценариями нового smoke, но не заменяют статус этой старой регрессии.

Каждый запуск создаёт собственный `artifacts/task-supplements/<guid>/`: SQLite, `fixture.json`, `result.json`, `browser-result.json`, wide/narrow screenshots. Исходники script сохраняются в репозитории, fixture screenshots/БД — в ignored artifacts.

## Сценарии
- `ObservationChecks.cs`: сохраняемое advisory-only ядро на настоящем SQLite/repositories. Running baseline без модели; новое событие и дедупликация параллельных сканирований/реконструкции; сохранность реального wait/approval/Stop; запрет action в JSON; явный retry и отказ устаревшему retry; новый ввод не блокируется моделью и отменяет старый разбор; тот же chat/turn после отмены хоста; архив не вызывает модель; UTF-8 budget и пагинация истории. Реальный native adapter проверяется с управляемым transport: фактический advisory/provenance/artifact-role контракт, deny-all до/после saved/new ответа, запрет изменённых permissions и остановка только observer session при отмене.
- `ObservationWorkerChecks.cs`: настоящий hosted worker/HTTP/SQLite, 25 задач, четыре model slots, полный обход, ошибка модели без auto-retry, реальный HTTP retry с восстановлением другого экземпляра worker, scope/архив и отсутствие fake supplements/изменения вопроса.
- `observer-browser.cjs` (`--browser`): реальный fixture host-event без supplement → worker → API → нейтральная реплика → reload → настоящий TaskChat follow-up. Проверяется фактически переданный обычному координатору context с предложением, отсутствие ответов за человека, wide/narrow, 16 px Markdown, JS errors и неожиданные API writes. Отдельные browser-only fixtures проверяют слияние двух страниц истории без пробела и исчезновение Superseded pending note. Браузер/размер окна такие же, как в основном сценарии. Реальная production-модель не вызывается.
- Кнопка «К последним сообщениям» при чтении старого диапазона занимает собственную строку под transcript, не перекрывает текст наблюдения; geometry assertion проверяет это на обоих размерах. Отказ GET observations не блокирует отправку настоящего нового TaskChat-сообщения; наблюдатель при этом не создаёт обходных сообщений.
- Upgrade со схемы до Source: старая строка сохраняет точный текст, получает Unknown, а не выдуманное пользовательское авторство. TaskChat/Agent/Unknown проходят HTTP roundtrip и source входит в идемпотентность requestId.
- Chrome: legacy/Agent не имеют подписи «Вы» и пользовательского bubble; прямой ввод через composer сохраняет TaskChat и подпись после reload. Реальный dispatch/context координатора получает происхождение до работы, старый context без source трактуется как Unknown.
- Архив: сохранённый чат/изображение читаются без восстановления задачи, новые POST и retry запрещены. UI показывает статический прежний запрос вместо активной формы ответа/ложного busy.
- Running без артефактов: немедленный HTTP 202 и постоянное сообщение, async coordinator.
- Реальный stage worker ожидает controlled native turn: interrupt → подтверждённый idle → прежние run/execution/chat → новый prompt с исходным сообщением.
- Поздняя запись старого turn отвергается repository fence.
- Новый supplemental resume sequence имеет приоритет над старым ещё PendingUserResponse; настоящий ответ не теряется и старый turn не выбирается повторно.
- WaitingForUser и native question не отвечаются/не одобряются дополнением; ручной Stopped не возобновляется.
- Новое сообщение во время coordinator turn отменяет устаревшую оценку; новая оценка содержит обе вводные.
- Coordinator unavailable и unconfirmed interruption сохраняют сообщение/ошибку; execution hold при ошибке остановки остаётся durable. Явный retry восстанавливает сохранённое решение без нового model turn.
- `record` не прерывает native work и не меняет идентификатор текущего turn.
- `reroute` возвращает из обычного ожидания URL MR на внутреннее ревью: прежние run/документы/выполнения/чаты сохранены, старый вопрос записан в истории без фиктивного ответа, целевой worker получает исходное замечание и задание до работы.
- Цель выбирается только из фактически переданных `returnTargets` текущего снимка. Вперёд, в чужой/отсутствующий этап, через Stop, обязательное принятие или native question/permission перейти нельзя. Старое принятие не становится новым approve.
- Поздняя запись прежнего этапа, новое сообщение во время оценки и retry после неподтверждённого native stop не меняют цель/состояние скрытно; сохранённый target переживает реконструкцию host без повторного решения модели.
- Дубли requestId, пустой/слишком длинный текст, чужой проект, устаревший run; стабильные страницы истории.
- Chrome: отправка настоящего HTTP POST с первой вкладки → coordinator → видимый статус → reload; не из «Артефактов». Черновик сохраняется между вкладками, 16 px textarea, кнопки ≥14 px, wide/narrow без overflow; нет посторонних HTTP mutations.
- Chrome lost-response: настоящий HTTP POST уже сохранён сервером, его ответ намеренно теряется; во время ожидания повторная отправка заблокирована, после ошибки сохранён draft, retry использует тот же requestId и не создаёт второй записи.
- Чат: основной progress tab «Диалог», открытый composer, Ctrl+Enter и вторая мысль во время обработки первой; исходное approval не изменено. История по хронологии, единый общий ответ на batch, optimistic/saved не дублируют сообщение, возврат к последним, кнопка фокуса composer; wide/narrow Chrome без обрезания и уменьшения текста.
- Настоящий TaskSupplementAgent adapter получает контракт пользовательского ответа/диалоговых follow-ups до model dispatch. Сохранённый turn переиспользуется после восстановления без повторного dispatch; deny-all проверяется до и после.

Проверка установленного чата без отправки сообщения:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId <свой-ID> -Command 'node tests/TaskSupplementsSmoke/deployed.cjs "http://127.0.0.1:5207/projects/<projectId>/tasks/<taskId>?panel=progress"'
```

Результаты и screenshots: `artifacts/task-supplements/deployed-chat-<timestamp>/`. Скрипт блокирует все не-GET API-вызовы, не создаёт задач и не отправляет проверочный draft.

Проверка не является доказательством результата реальной модели/реального native сервиса или работы на установленной пользовательской задаче. Публикация выполняется отдельно штатной update/deploy-командой по правилам корневого AGENTS.md.

## Проверка установленного приложения без отправки сообщений

Script `D:\Projects\boy-scout\tests\TaskSupplementsSmoke\deployed.cjs` принимает точный URL задачи (без него выбирает существующую незавершённую), читает настоящий API истории и проверяет основной чат в видимом maximized/narrow Chrome. Текст вводится только в несохраняемый локальный draft, submit не нажимается; все не-GET browser API requests блокируются. После reload composer остаётся открытым, черновик пуст. Ни одной задачи/чата для проверки не создаёт и не возобновляет.

Явный URL может указывать на архивную/завершённую задачу: тогда проверяется disabled composer без ввода draft, source-подписи и отсутствие активного запроса ответа. Автоматический выбор при отсутствии активных задач завершается отказом, не создаёт искусственную задачу. Исторический text не меняется ради проверки.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId task-supplements-recheck-7b92c4 -Command 'node tests/TaskSupplementsSmoke/deployed.cjs'
```

Evidence: `artifacts/task-supplements/deployed-chat-<timestamp>/` — результат и screenshots. На установленной задаче этим проверяется доступность функции, не новое выполнение реальной модели. Сквозная отправка/корректировка проверяется отдельно в изолированной fixture выше.
