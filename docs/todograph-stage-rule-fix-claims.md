# Заявление об исправлении находки этапа

Поверх [сохранённых отчётов](todograph-stage-rule-reports.md) и [operator решений](todograph-stage-rule-decisions.md) TodoGraph хранит неизменяемую связь конкретной находки, заявления об исправлении и свежего закреплённого пакета того же исполнения этапа.

**Это заявление оператора, а не результат повторной проверки или подтверждённое исправление.** Запись не запускает checker, не закрывает finding, не меняет исходный Violation/NeedsFix и не снимает blockers [assessment](todograph-stage-rule-assessment.md). Нового stage gate нет.

## API

Source route:

```text
/api/projects/{projectId}/tasks/{taskId}/process-runs/{runId}/stage-executions/{executionId}/rule-checks/attempts/{sourceRoundId}/dispatch/{sourceAttemptId}/findings/{findingId}/fix-claims
```

`POST` принимает только обязательные поля:

```json
{
  "requestId": "<новый UUID>",
  "expectedRevision": 0,
  "expectedDecisionRevision": 1,
  "expectedSourceAnswerSha256": "<hash исходного raw answer>",
  "targetRoundId": "<новый round того же execution/batch>",
  "expectedTargetInputsSha256": "<hash выбранного пакета>",
  "description": "Что изменено для исправления именно этой находки",
  "evidence": [
    { "path": "materials/task-stage.json", "offset": 0, "length": 100 }
  ]
}
```

Пример диапазона иллюстративен: он обязан попадать в фактическую выбранную редакцию. Description — непустой текст до 16000 символов. Нужны 1–100 неповторяющихся ссылок с exact path и UTF-16 offset/length; отрицательные значения, нулевая length, overflow или выход за конец материала не принимаются.

Доступны только существующие virtual paths:

- `materials/task-stage.json`: закреплённые task/stage/artifacts/comments/log editions;
- `files/<selected path>`: выбранные при capture текстовые файлы.

`rules/assignment.json` не является материалом исправления и не принимается. Указание невыбранного/live файла не приводит к его чтению. Все поля каждой evidence-ссылки обязательны; неизвестные поля request/evidence отвергаются. Один текст «готово» без ссылок недостаточен. Host проверяет наличие и редакцию материалов, **не смысл исправления**. Не требуется искусственно менять bytes; нет обязательного Git commit.

Ответ POST — одно immutable событие: `id`, `requestId`, `revision`, `createdAt`, `targetRoundId`, host-derived `targetAttemptId`, `targetInputsSha256`, `sourceDecisionRevision`, `description`, `evidence`. Нет outcome, approved, FixVerified, статуса «исправлено», actor или transition permission.

`GET` возвращает полную source identity (project/task/run/execution/round/attempt/finding), RequirementKey, source input/answer hashes, текущую `revision` и всю `history` в порядке редакций. Первое чтение возвращает revision=0/history=[] без создания head. Каждый finding имеет отдельную историю: UUID находки без AttemptId и route ownership недостаточен.

## Условия новой записи

1. Source — сохранённый WellFormed Violation с указанной exact находкой. Полные round/dispatch/validation и operator history должны быть целыми.
2. Latest решение именно этой находки — NeedsFix. `expectedDecisionRevision` относится к общей редакции source operator history; другое решение соседней находки также меняет эту CAS-редакцию.
3. Target — другой round **того же execution/batch/плана**, созданный не раньше NeedsFix. Host получает target CheckId/AttemptId по исходному заданию, не принимает их от клиента. Совпадения текста/RuleId между разными execution недостаточно.
4. Target уже явно dispatched и является current round. Prepared round не активируется автоматически; source становится историческим без снятия прежних write guards.
5. Target принадлежит текущему активному execution неархивной задачи, нет блокирующих supplements, DB/file editions по-прежнему совпадают. Свежесть повторно проверяется после фактической записи перед commit.

Свежесть старых source файлов не требуется: их immutable editions уже закреплены. Target не обязан иметь raw/validated отчёт полного rule-check: claim не использует такой отчёт как доказательство и не создаёт адресную перепроверку. Наличие нового общего NoViolation ничего дополнительно не закрывает.

Чужие project/task/run/execution/round/attempt дают 404; несуществующая source validation — 404. Неверная находка/форма/диапазоны дают 400; не-Violation, не NeedsFix, неверные SHA/revisions, чужой/noncurrent/prepared target, stale/inactive или повреждённый durable источник — 409. Ответы `Cache-Control: no-store`.

## История, повторы и целостность

Новая запись требует `expectedRevision` истории заявлений конкретного `(SourceAttemptId, FindingId)`. Можно добавить уточнение описания/ссылок либо связать более новый round, не переписывая прежнюю запись. Каждое успешное действие увеличивает revision на 1. Это последняя **редакция заявления**, не «последнее доказанное исправление».

Одинаковый RequestId и то же тело/source возвращают прежнее событие. Replay не переставляет его в конец и не перечитывает live files, даже после stop/archive/supersession/restart. Другое тело/subject с тем же RequestId — 409. Два новых запроса на одну revision не перезаписывают друг друга: только один сохраняется. Неуспешная запись не резервирует RequestId.

Additive migration `20261117203546_RecordStageRuleFixClaims` добавляет:

- `stage_rule_fix_claim_heads`: composite PK source attempt/finding, CAS revision и checksum последнего claim;
- `stage_rule_fix_claims`: immutable UUID, unique RequestId, unique source attempt/finding/revision, target round FK, contract version, source validation/NeedsFix event checksums, canonical request, previous/current claim checksums.

FK следуют каскадному lifecycle существующих stage-review записей. Старые таблицы и исторический DB-only FK task review не меняются. В штатном API claim history append-only; checksum не является подписью против оператора БД, способного согласованно переписать все источники.

Read/replay проверяет непрерывность всей истории, head, request/source/target binding и сохранённые источники каждой записи. Запись закрепляет точный NeedsFix event в source history на выбранной редакции. Исторические target читаются без требования current/live freshness. Потерянный/изменённый claim, receipt/decision, target input/dispatch или head не ремонтируется и не выдаётся за пустую успешную историю.

Запись head/claim, readback и повторная проверка target freshness выполняются в одной DB transaction. SQL failure, исчезновение claim после Save, проигнорированное обновление head либо замеченная файловая гонка откатывают всю новую запись. Файловая система не образует атомарную транзакцию с SQLite: свежесть — наблюдение на проверках, не обещание будущей неизменности.

## Намеренно не реализовано

Durable dispatch/result адресного recheck, подтверждение closure/FixVerified и изменение assessment требуют следующих отдельных срезов. История claim сама по себе не разрешает переход, запуск приложения, push или выполнение исправления. Cross-run correspondence/изменённое правило, разбор старых raw answers, перенос риска, UI и новая аутентификация оператора здесь не добавляются. API следует прежней trusted local operator границе; readonly checker MCP этот endpoint не предоставляет.

Отдельный [readonly recheck contract/native adapter](todograph-stage-rule-finding-recheck.md) уже собирает контекст одной находки и разбирает модельные мнения. Durable запуск/сохранение результата и operator closure ещё не подключены; сам claim по-прежнему ничего не закрывает.

## Проверка

`tests/StageRuleFixClaimsSmoke` использует production HTTP/SQLite, настоящие сохранённые stage reports/NeedsFix/rounds и управляемый checker только для подготовки fixture, без живой модели.

Повтор из корня с собственным уникальным SessionId:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId <session-id> -Command '& ./.agent-work/tasks/rule-driven-review/verify-stage-rule-fix-claims.ps1'
```

Runner затем выполняет assessment и выбранные прежние регрессии, включая прежние сценарии видимого Google Chrome. Нового UI нет; установленное приложение и пользовательская БД не обновляются.

Подтверждённый полный прогон: `cfcb4e75a27747bd82ca9ff637ce985d` — PASS. Evidence `artifacts/stage-rule-fix-claims/23392008b94b48c38ce1fedcdd9a0a74`; `before-restart.json` и `after-restart.json` совпадают. `assessment-after-claim.json` сохраняет обе исходные находки и причины их незавершённого review: заявления не стали проверкой или закрытием.
