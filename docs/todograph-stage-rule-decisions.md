# Явные решения по отчётам проверяющего этапа

Поверх [структурной валидации отчёта](todograph-stage-rule-reports.md) TodoGraph сохраняет решения оператора по неприменимости и находкам. Решение не переписывает raw/typed report, не вызывает модель и не включает stage gate.

Граница соответствует согласованной модели review: отдельное подтверждение NotApplicable и разбор находок, а не новый обязательный ручной клик на каждом NoViolation. Политику принятия NoViolation для Source/Behavior/Execution/null этот слой не устанавливает.

## Доступные действия

| Исход typed report | FindingId | Kind | Смысл |
| --- | --- | --- | --- |
| NotApplicable | явный null | NotApplicableConfirmed | Оператор подтвердил неприменимость с основанием |
| Violation | точный UUID одной из находок отчёта | FindingRejected | Оператор считает конкретную находку необоснованной |
| Violation | точный UUID находки | RiskAccepted | Явное исключение для данного отчёта/снимка, не отсутствие нарушения |
| Violation | точный UUID находки | NeedsFix | Находка требует доработки и остаётся незакрытой |

Для каждого действия требуется непустой reason до 16000 символов. Guid.Empty не означает весь отчёт. Чужая находка, неверный kind, комбинированные/числовые/регистровые варианты kind и отсутствие основания отклоняются.

NoViolation не получает нового действия NoViolationAccepted в этом срезе. Невалидный receipt и WellFormed Blocked нельзя превратить в успешную проверку решением оператора. `FixVerified` не предоставляется: для него ещё нужны связь с исправлением, свежий recheck и отдельное подтверждение. NeedsFix не создаёт task/comment, не запускает исправление и не подтверждает его выполнение.

## API

Префикс:

```text
/api/projects/{projectId}/tasks/{taskId}/process-runs/{runId}/stage-executions/{executionId}/rule-checks/attempts/{roundId}/dispatch/{attemptId}/decisions
```

`POST` получает ровно обязательные поля:

```json
{
  "requestId": "<новый UUID>",
  "expectedRevision": 0,
  "expectedAnswerSha256": "<hash raw answer из validation receipt>",
  "findingId": "<UUID конкретной находки либо явный null>",
  "kind": "NeedsFix",
  "reason": "Конкретное основание решения оператора"
}
```

Request не принимает outcome, report, allowed/approved, actor или список сокращённых находок. Одно действие меняет решение только для одного exact subject. Ответ — сохранённое событие: `id`, `attemptId`, `requestId`, `revision`, `findingId`, `kind`, `reason`, `createdAt`.

`GET` возвращает `attemptId`, `roundId`, hashes ответа/входов, текущую `revision`, полный host-derived список `subjects[{findingId,currentDecision}]` и полную `history`. Для NotApplicable subject один, с null FindingId; для Violation перечислены **все** находки исходного отчёта, в исходном порядке, включая те, по которым ещё нет решения (`currentDecision: null`). Для остальных исходов subjects пусты; это не означает успешный gate.

Первый GET имеет revision=0/history=[] и ничего не пишет в БД. Если structural receipt ещё нет — 404. Источники проверяются через прежние round/dispatch/validation integrity boundaries. Ответы `no-store`; чужие project/task/run/execution/round/attempt — 404, невалидное действие/request — 400, конфликт hash/revision/current/freshness/integrity — 409.

### Повторы, конкуренция и изменение решения

- Новый RequestId требует точной ExpectedRevision. Один успешный POST добавляет событие и увеличивает общую revision данного AttemptId на 1, даже если меняется решение другого finding.
- Два разных запроса на одну редакцию не перезаписывают друг друга: один побеждает, второй получает 409. Неуспешный запрос не резервирует RequestId.
- Повтор того же RequestId с теми же параметрами возвращает **прежнее событие**, даже если позже приняты другие решения. Он не делает старое событие снова current и не меняет revision.
- Тот же RequestId для другого тела или другого AttemptId — 409. Входной JSON канонизируется сериализацией полей; текст reason не исправляется и не сокращается.
- Текущее решение вычисляется как последнее событие **для соответствующего subject**, не как последнее событие вообще. История append-only. Например, RiskAccepted → NeedsFix сохраняет прежний риск в истории, но текущим решением становится NeedsFix; другая находка не пропадает.

Новые действия допустимы только для текущего dispatched round, активного текущего execution неархивной задачи, прежних DB/file editions и без блокирующих supplements. GET и точный replay истории остаются доступны после stop/supersession/file removal/restart без активации работы. Решения и исключения не переносятся автоматически на новые round/inputs, даже для того же RuleId/StageId.

Старые находки не считаются исправленными из-за нового чистого отчёта: обязательная связь finding → исправление → recheck ещё относится к отдельному слою. Этот компонент не закрывает прежнюю находку созданием нового round и не решает за будущий gate, какие прежние обязательства применимы.

Отдельный [fix-claim слой](todograph-stage-rule-fix-claims.md) сохраняет заявление об исправлении с exact source finding и новым пакетом материалов. Он не меняет эти решения и пока не выполняет recheck или подтверждение закрытия.

## Граница доверия

Это trusted operator API, как остальные локальные действия TodoGraph. Он **не удостоверяет личность человека отдельной аутентификацией** и не создаёт криптографическое доказательство человеческого согласия. Новый human-only auth и UI в этот срез не входят; API следует вызывать только доверенному оператору/host.

Readonly checker MCP не предоставляет этот endpoint: его каталог остаётся files/read, без HTTP/shell/control tools и без возможности подтвердить applicability или принять риск своим model output. Клиент не может передать actor, чтобы такое поле выдало модельное решение за подтверждённую личность человека.

Операторский RiskAccepted не означает «нарушений нет», FindingRejected не удаляет original finding, NeedsFix не является исправлением. Ни одно событие не является approval всей задачи, разрешением push или stage transition.

## Хранение и проверка целостности

Additive migration `20261117182045_RecordStageRuleDecisions` добавляет:

- `stage_rule_decision_heads`: PK AttemptId/FK к validation receipt, concurrency-token revision, checksum последнего события;
- `stage_rule_decision_events`: immutable event UUID, AttemptId/FK к head, глобально уникальный RequestId, unique `(AttemptId, Revision)`, subject/kind/reason, время, checksum validation receipt, canonical request JSON и previous/current event checksums.

Read/replay проверяет полный исходный receipt и непрерывную историю 1..revision, exact source binding, поля/допустимость каждого решения, canonical request и hash chain до head. Потерянное/подменённое событие, пропущенная редакция, изменённый head/request/reason/source/hash отклоняются без ремонта.

POST сохраняет head/event одной SQLite-транзакцией, читает фактические строки после Save и повторяет свежесть файлов перед commit. SQL ошибка, исчезнувшее событие, проигнорированное обновление head или замеченное изменение файлов откатывают новое действие, не стирая прежние решения.

Checksums — защита от частичного повреждения, не подпись против оператора БД, способного согласованно переписать или удалить все связанные записи. Mutable head — только проверяемый указатель редакции; отдельного редактируемого registry находок не создаётся.

## Проверки

`tests/StageRuleDecisionsSmoke` проверяет Domain action matrix и настоящий production HTTP/SQLite через сохранённые dispatch/validation sources, без живой модели. Проверяются nullable report subject, exact findings, все неразобранные subjects, CAS/idempotency двух host, замена риска на NeedsFix без потери истории, source/head/event corruption, SQL/file-race rollback, stale/archive/stop/supersession и restart.

Повтор из корня:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId rule-review-design-7e81a4cf -Command '& ./.agent-work/tasks/rule-driven-review/verify-stage-rule-decisions.ps1'
```

Runner также выполняет выбранные прежние reports/dispatch/attempts/jobs/plan/capture/recovery/resume/native/storage/collector/review регрессии и прежние сценарии видимого Google Chrome. Нового UI нет; установленный TodoGraph и пользовательская БД не обновляются.

Подтверждённый прогон 2026-11-17: полный runner `0cd0349433af420689fa8eb625c1d7fa` — PASS. Evidence `artifacts/stage-rule-decisions/e627961d2e9c4881a156c2f3b06599d9`; `before-restart.json` и `after-restart.json` совпадают. Проверены action matrix/полные subjects, два host/CAS/idempotency, неизменная история и latest projection, source/head/event corruption без ремонта, SQL/readback/file-race rollback, fresh/current/lifecycle и отсутствие переноса риска. Модель/typed report/gate не изменяются. Проверка не доказывает личность оператора и не включает human-only auth или stage transition gate.
