# Явный запуск адресной перепроверки находки

TodoGraph запускает только явно поставленный [prepared recheck](todograph-stage-rule-finding-recheck-jobs.md). Подготовка задания, preflight и чтение истории не создают чат и не вызывают модель. Один RecheckId связан с одним immutable claim и отдельным registered readonly чатом.

`AnswerSaved` — сохранённое модельное мнение, **не** accepted receipt, подтверждение исправления или разрешение перехода этапа. Даже `Resolved` не закрывает исходную находку, не меняет assessment и не заменяет полный набор проверок правил.

## API

```text
/api/projects/{projectId}/tasks/{taskId}/process-runs/{runId}/stage-executions/{executionId}/rule-checks/attempts/{sourceRoundId}/dispatch/{sourceAttemptId}/findings/{findingId}/fix-claims/{claimId}/recheck/dispatch
```

POST принимает только обязательные `expectedRecheckId` и `expectedInputsSha256` из prepared задания. Нельзя передать чат, профиль, материалы, outcome или разрешение нового turn. Пустой UUID/hash, missing/extra fields — 400; несовпавшее задание/hash — 409. GET до постановки и чужой route возвращают 404; неверный FindingId в существующем report сохраняет прежний source contract (400).

GET/POST возвращают `recheckId`, `createdAt`, `phase`, `chatId`, `error`, `answerText`, `answerSha256`. Ответы не кешируются. Наличие фазы не сообщает Allowed/Passed/Verified.

Первая постановка требует latest claim, current dispatched target того же execution/batch, исходного NeedsFix и свежих DB/file материалов, активного run без archive/blocking supplement. Проверки выполняются до записи и после readback в одной транзакции. PK RecheckId и SQLite transaction не допускают двух постановок. Точный replay существующей постановки возвращает её состояние без current/live checks, реактивации или нового turn; неизвестный исход не превращается в retry через повтор POST.

## Durable boundaries и восстановление

```text
Queued → CreatingChat → Ready → Sending → AnswerSaved
                           ↘ Blocked / NeedsReconciliation
```

- Worker выбирает только explicit dispatch rows. Lease на 60 секунд, heartbeat каждые 10 секунд, новый owner и монотонный epoch; прежний epoch не сохраняет поздний ответ. Общий timeout попытки — 10 минут.
- Eligibility ограничена latest claim/current target и lifecycle. Полный material guard дополнительно проверяет закреплённые источники/NeedsFix/DB/files перед работой, на callbacks adapter и перед commit ответа.
- `CreatingChat` записывается **до** внешнего create. Чат создаётся без родителя, с title `Перепроверка находки этапа · <RecheckId:N>` и pinned target directory. Registered title/directory проверяются перед adapter. Unique ChatId запрещает повторное использование чата другой перепроверкой.
- Восстановленный `CreatingChat` или неизвестный результат create требуют `NeedsReconciliation`, не второго create. При потере прав после create модель не запускается; возможный orphan чат требует отдельной сверки.
- `Sending` записывается **до** adapter. Только переход из `Ready` допускает новый model turn. Восстановленный `Sending` вызывает adapter с `allowNewTurn=false`: читает уже сохранённый native ответ или требует сверки, но не отправляет новый POST.
- Host cancellation сохраняет durable фазу для восстановления. Другой отказ в `CreatingChat`/`Sending` даёт `NeedsReconciliation`, до внешней работы — `Blocked`. Terminal записи автоматически не подхватываются. Отозванная по SQL eligibility работа может остаться исторической Queued/Sending, но не исполняется, пока недопустима; это не отдельное событие завершения.

Adapter использует принятый [readonly finding-recheck contract](todograph-stage-rule-finding-recheck.md), pinned model/variant и два ограниченных инструмента. Runner независимо разбирает raw ответ; supplied typed report не является authority. `Resolved`/`StillPresent` требуют target evidence, `Blocked` не превращается в успех.

## Сохранение и целостность

Additive migration `20261118075103_DispatchStageRuleFindingRechecks` добавляет только `stage_rule_finding_recheck_dispatches`: PK/FK на prepared RecheckId, unique nullable ChatId, immutable metadata/checksum и mutable runtime lease/phase/raw поля. Исторический task review FK не меняется.

После fresh/ownership guards raw text, его binding checksum и `AnswerSaved` записываются атомарно. Повторный readback заново проверяет весь durable assignment, shape/identity raw и checksum; затем повторяется freshness перед commit. SQL failure/ignored update/tamper/readback mismatch/замеченная файловая гонка откатывают ответ. Старый или отозванный исполнитель не закрывает исходную finding.

GET/replay читают pinned историю после stop/supersession/restart и удаления live files; проверяют metadata, фазу, ChatId/raw binding и исходный assignment, не ремонтируют corruption. Checksum не является защитой от согласованной перезаписи БД. SQLite и filesystem не образуют общей транзакции: freshness описывает наблюдение при guards, а не неизменность файлов после commit. Readonly transport не является OS sandbox.

## Границы и проверка

Нет accepted-result receipt, operator closure/FixVerified, ручной сверки unknown, новых retry semantics, изменения assessment/gate, cross-run mapping, UI/auth, analyzer memory или автоматического запуска всех prepared jobs. Живое качество/стоимость модели не подтверждаются controlled transport.

`tests/StageRuleFindingRecheckDispatchSmoke` проверяет production HTTP/SQLite с управляемыми chat/checker: явную постановку, три мнения, конкуренцию двух host, lease/epoch ABA, отзыв прав, неизвестные create/send, saved-only restart, corruption/ownership, SQL/readback/file-race rollback и отсутствие closure/gate.

Повтор из корня с уникальным SessionId:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId <session-id> -Command '& ./.agent-work/tasks/rule-driven-review/verify-stage-rule-finding-recheck-dispatch.ps1'
```

Полный runner включает prepared/native adapter/fix-claim/assessment и выбранные прежние регрессии, включая видимый Google Chrome. Installed TodoGraph и пользовательская БД не обновляются. Результаты запусков фиксируются в ITR-033.

Полный прогон `47b9f4e7c3964db39f12ba5f9a0d8df7` — PASS без пропусков. Dispatch evidence: `artifacts/stage-rule-finding-recheck-dispatch/12718fb7f7f74dada3287cee70ad60e1`. Подтверждены controlled dispatch/recovery/rollback и прежние регрессии; live model pilot и семантическая правильность мнений этим не подтверждены.
