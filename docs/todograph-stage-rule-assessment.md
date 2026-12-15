# Серверная оценка покрытия правил этапа

Readonly assessment собирает полный [план исполнения](todograph-stage-rule-plan.md), assignments, текущий dispatched round, ответы, [structural receipts](todograph-stage-rule-reports.md), [operator dispositions](todograph-stage-rule-decisions.md) и сохранённую review-историю задачи.

Это **диагностическая проекция**, а не разрешение перехода. Нет полей Allowed/Ready/Passed/Verified, записи gate receipt, автоматического enrollment или вызова checker. Отсутствие перечисленных review blockers не доказывает истинность мнения модели или достаточность runtime evidence.

## API

```text
GET /api/projects/{projectId}/tasks/{taskId}/process-runs/{runId}/stage-executions/{executionId}/rule-checks/assessment
```

GET работает и до создания batch, возвращая каждый известный requirement с отсутствующими identity/результатами. Он не создаёт assignments/round/dispatch/validation/decision. Чужие project/task/run/execution дают 404, повреждённые durable источники — 409 без частичного «зелёного» ответа. Ответ `Cache-Control: no-store`.

Основные поля:

- `plan`: полный exact host-derived план с provenance/verification kinds и различием LegacyUnknown/NotPublished/Published empty;
- `batchId`, `currentRoundId`, `inputsSha256`: только существующие identity. Prepared round не выбирается как current; среди явно dispatched round batch должен иметь ровно один current;
- `executionScope`: Active, Inactive либо Historical;
- `inputFreshness`: Current, StaleOrUnavailable, NotCaptured либо NotChecked;
- `knownRulesReportCoverage`: NotDispatched, Incomplete либо StructurallyComplete;
- `answerSavedCount`, `wellFormedReportCount`: разные счётчики raw ответов и структурно корректных мнений;
- `checks`: один элемент на **каждый** requirement в исходном порядке, с RequirementKey, CheckId/AttemptId, phase, validation status/error, model outcome, decision revision и всеми finding dispositions;
- `reviewBlockers`: диагностические причины с exact RunId/ExecutionId/RoundId/RequirementKey/AttemptId/FindingId, насколько применимо;
- `acceptedRisks`: только текущие явно принятые риски текущего round, отдельно от model outcome;
- `priorFindings`: прежние WellFormed Violation findings задачи с original run/execution/round/attempt identities и latest operator disposition;
- `limitations`: явные границы вывода, включая NotATransitionGate, ModelOpinionsAreNotProof, OperatorIdentityNotAuthenticated и FixLineageNotImplemented. UnspecifiedVerificationKind и NoTrustedRuntimeReceipts добавляются, когда применимы к плану.

`stage:A` и `project:A` не объединяются; одинаковые RuleId/текст не сокращают список. Own null verification kind не становится Source.

## Coverage не означает успех

StructurallyComplete означает: текущий **явно dispatched** round содержит WellFormed отчёт на каждый пункт известного плана. В этот счётчик входят WellFormed Blocked/Violation/NotApplicable, поэтому он независим от review blockers.

- Нет assignments/dispatch — AssignmentsMissing/DispatchMissing, но пункты плана всё равно видны.
- Нет ответа — AnswerMissing, CheckerBlocked либо CheckerNeedsReconciliation по operational phase.
- Raw AnswerSaved без structural receipt — ReportValidationMissing, не проверенное правило.
- Invalid receipt — InvalidReport, его error code сохраняется на соответствующем check.
- WellFormed Blocked — ModelBlocked.
- NotApplicable без точного operator confirmation — UnconfirmedApplicability.
- Finding без решения — UnresolvedFinding; NeedsFix — FindingNeedsFix. FindingRejected не удаляет исходную находку, но её disposition виден отдельно.
- RiskAccepted остаётся исключением с reason и неизменным Violation outcome. Старый риск после latest NeedsFix не используется.

Для пустого известного плана StructurallyComplete возможен только после явного empty dispatch: никаких fake checks/ответов не создаётся. LegacyUnknown дополнительно даёт ProjectRulesUnknown; полная структура известной части не становится полным проектным покрытием. Отсутствие проектной публикации не переименовывается в опубликованный пустой набор и не включает новую блокировку процесса.

NoViolation остаётся модельным мнением для Source/Behavior/Execution/null. Assessment не изобретает ручной approval всех NoViolation, не классифицирует неизвестный kind и не заменяет trusted runtime receipts структурно допустимой ссылкой на код/журнал/base64. Будущая gate policy должна отдельно решить применимость и достаточность доказательств.

## Freshness и история

Active — выбранный current run/current execution неархивной задачи в Running/WaitingForUser/WaitingForFeedback/Blocked. Для существующего current round выполняется прежняя проверка DB/file editions. Изменение или недоступность входов даёт StaleOrUnavailable и InputsChangedOrUnavailable, сохраняя старые отчёты как сохранённые мнения, не переписывая их.

Блокирующий task supplement отмечается PendingSupplement; freshness не выдаётся за Current, если проверка не выполнялась. Stopped/недопустимый lifecycle — InactiveExecution. Прежний run/execution — HistoricalExecution. Для Inactive/Historical live files не читаются, freshness явно NotChecked: можно читать сохранённую историю даже после удаления worktree.

SQLite даёт согласованный DB read boundary. Файловая система не образует с ним атомарную транзакцию; Current — наблюдение в момент этого чтения, не гарантия будущей неизменности и не durable approval.

### Прежние findings не забываются

Assessment читает предыдущие dispatched round **этой задачи**, включая другие stage execution и заменённые run. Новый чистый отчёт сам по себе не стирает прежнюю находку.

Все прежние Violation findings остаются в `priorFindings`, включая отвергнутые оператором. Для отсутствующего решения, NeedsFix и RiskAccepted показывается PriorFindingRequiresReview. FindingRejected остаётся исторически видимым без этой причины. Прежний RiskAccepted не становится current accepted risk нового round, даже если RuleId совпадает.

Сохранённый raw answer прежнего round без validation отмечается PriorAnswerNotValidated: содержимое не угадывается и не выдаётся за доказанный NoViolation/Violation. Прежние queued/unknown работы без ответа не становятся выдуманными findings.

Это не реализация cross-stage/fix lineage и не новая gate-политика. Здесь нет автоматического «исправлено» по свежему NoViolation, переноса исключения или готового workflow разрешения каждого исторического blocker. Finding → исправление → recheck/FixVerified и безопасная обработка невалидацированной истории требуют отдельного слоя до реального переходного gate.

[Заявление об исправлении](todograph-stage-rule-fix-claims.md) уже может закреплять source finding и новый round. Сам claim не является recheck/closure и не снимает перечисленные assessment blockers.

## Целостность и отсутствие побочных эффектов

Все данные восстанавливаются из существующих durable таблиц в одной transaction. Новая таблица/миграция/изменяемый registry оценки не добавляются. Полные round/dispatch проверяются прежними readers; internal pinned readers повторно используют уже проверенный пакет в той же transaction, не перечитывая и не десериализуя большой общий input на каждое решение.

Повреждения batch assignments, current pointer, immutable inputs, dispatch/raw checksum, validation receipt или decision history текущего либо прочитанного прежнего round дают 409. Они не преобразуются в обычный missing/stale ответ и не ремонтируются автоматически. File freshness failures отдельно представлены диагностикой.

GET не меняет task metadata/log/lifecycle, assignments, попытки, phases, ответы, receipts или operator history; не создаёт комментарии/исправления/чаты и не вызывает модель. Auth/UI, analyzer memory и installed update не добавляются.

## Проверки

`tests/StageRuleAssessmentSmoke` использует production HTTP/SQLite, настоящую публикацию project-stage правил и сохранённые dispatch/validation/operator данные с управляемым checker, без живой модели.

Повтор из корня:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId rule-review-design-7e81a4cf -Command '& ./.agent-work/tasks/rule-driven-review/verify-stage-rule-assessment.ps1'
```

Runner включает выбранные прежние decisions/reports/dispatch/attempts/jobs/plan/capture/recovery/resume/native/storage/collector/review регрессии и прежний видимый Google Chrome. Нового UI нет, установленный TodoGraph и пользовательская БД не обновляются.
