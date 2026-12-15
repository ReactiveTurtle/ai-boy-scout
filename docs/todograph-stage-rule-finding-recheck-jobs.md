# Подготовленное задание перепроверки находки

TodoGraph явно сохраняет stable host RecheckId для одного immutable [fix claim](todograph-stage-rule-fix-claims.md) и его [адресного контекста](todograph-stage-rule-finding-recheck.md). Это **подготовка**, не постановка в очередь и не выполнение проверки.

Запись не создаёт chat, не вызывает модель, не хранит мнение/receipt и не закрывает находку. Full rule-check coverage, assessment blockers и stage gate не меняются.

## API

```text
/api/projects/{projectId}/tasks/{taskId}/process-runs/{runId}/stage-executions/{executionId}/rule-checks/attempts/{sourceRoundId}/dispatch/{sourceAttemptId}/findings/{findingId}/fix-claims/{claimId}/recheck
```

POST принимает ровно три обязательных поля:

```json
{
  "requestId": "<новый UUID>",
  "expectedClaimRevision": 1,
  "expectedInputsSha256": "<общий hash finding recheck context>"
}
```

ExpectedClaimRevision — собственная revision **заявления об исправлении**, не source decision revision и не revision отдельного задания. ExpectedInputsSha256 — hash из `StageRuleFindingRecheckMaterials`, не hash одного target round. Он закрепляет source finding/rule/NeedsFix/claim и оба source/target package, включая model/variant выбранного target.

Для HTTP потребителя до первого POST доступен `GET <этот prefix>/input-state`. Он возвращает ровно `claimId`, `claimRevision`, `inputsSha256`. Клиент переносит эти ожидаемые значения в POST и создаёт свой RequestId. GET не открывает большой context, не создаёт RecheckId и не сообщает CanRun/Ready/gate permission. Он читает также исторические editions; допустимость нового POST всё равно проверяется отдельно и атомарно. При уже сохранённом задании preflight дополнительно проверяет его целостность.

Нельзя передать RecheckId, свободный model/profile/input, outcome, approved или сокращённый source. UUID запроса должен быть непустым, revision — положительной, SHA256 — ровно 64 lowercase hex символа. Missing/extra fields или неверная форма — 400.

Ответ POST и GET содержит только существующее prepared задание:

- `recheckId`, `claimId`, `requestId`, `createdAt`;
- `contractVersion`, `inputContractVersion`, `reportContractVersion`;
- `inputsSha256`.

Нет полей queued/running/ready/allowed/passed или принятого мнения. Первый GET до успешного POST возвращает 404 и не создаёт запись. Ответы `Cache-Control: no-store`.

## Одно задание на immutable claim

Один ClaimId имеет ровно один RecheckId. Он выделяется host внутри atomic записи, не берётся из модели/клиента.

- Новый POST требует совпадения ExpectedClaimRevision/hash, latest claim, current dispatched target, того же NeedsFix и active/fresh execution без archive/blocking supplement/stop/switch.
- CAS на создание — проверка ожидаемых источников и отсутствия задания, подкреплённая unique ClaimId. Два разных RequestId для одного claim не создают две работы: один побеждает, другой получает 409.
- Точный replay того же RequestId/body/source возвращает прежнюю запись без live reads/current guard и без реактивации.
- Тот же RequestId для другого body/claim — 409. Другой RequestId для уже подготовленного claim — 409, не новый RecheckId.
- Неуспешная запись не резервирует RequestId. Уточнение исправления создаётся как следующая immutable claim edition и не переписывает старое prepared задание.

Политика будущих retries и привязка model turn к durable lifecycle здесь не устанавливаются. Наличие RecheckId не является разрешением запускать модель.

## Read/replay и материализация assignment

GET/replay доступны после нового claim/target, file removal, stop/archive/supersession/restart. Они читают pinned SQL editions, не перечитывают live files, не меняют current и не активируют работу.

Trusted host может вызвать `StageRuleFindingRecheckJobs.ReadAssignmentAsync`: он получает существующий `StageRuleFindingRecheckAssignment` с тем же RecheckId и заново проверенным exact контекстом. Это historical read, не вызов adapter. До будущей работы host должен отдельно обеспечить current/fresh guards, chat ownership, lease/fencing и lifecycle.

Чужие project/task/run/execution/source round/attempt/claim дают 404. Неверный FindingId в существующем report — 400 по прежнему source contract. Несовпавшие ожидаемые revision/hash, устаревание/неактивность, duplicate или integrity conflict — 409.

## Хранение и целостность

Additive migration `20261118065956_PrepareStageRuleFindingRechecks` добавляет только `stage_rule_finding_rechecks`:

- PK Id (= RecheckId);
- unique ClaimId и RequestId;
- FK к immutable fix claim с прежним каскадным lifecycle;
- время, версии job/input/report contract, InputsSha256, canonical request JSON и checksum всей записи.

Материалы уже durable: source/target rounds, receipt, claim и NeedsFix history. Второй изменяемый registry и копия больших пакетов не создаются. Старые таблицы и исторический DB-only task review FK не меняются.

Чтение проверяет job identity/contracts/checksum/canonical request и hash восстановленного контекста через существующие integrity readers. Изменённый job/source/claim/target не выдаётся за новый успешный assignment и не ремонтируется автоматически.

Перед записью и после readback выполняется current/fresh guard в одной DB transaction. SQL failure, исчезновение строки после Save, подменённый checksum или замеченная файловая гонка откатывают всю запись. Filesystem не образует атомарной транзакции с SQLite; freshness — наблюдение при проверках, не гарантия неизменности после commit.

Checksum — не криптографический аудит против оператора БД. Полное внешнее удаление prepared строки неотличимо от её отсутствия: отдельного вечного журнала удаления нет. Обнаружение частичной подмены не объявляется защитой от согласованной перезаписи всех источников.

## Границы

Не добавлены chat creation/binding, scheduler/lease, model dispatch, raw/typed result/validation receipt, operator closure/FixVerified, изменения assessment/gate, cross-run mapping, UI/auth, analyzer memory или live model pilot. Подготовленный recheck не заменяет полный rule-check и не закрывает исходную или соседнюю находку.

## Проверки

`tests/StageRuleFindingRecheckJobsSmoke` использует production HTTP/SQLite и реальные сохранённые finding/NeedsFix/claim/rounds. Проверяются stable assignment, два host/RequestId/absence CAS, strict request/ownership, tamper job/contracts/source/claim/target, SQL/readback/file-race rollback, lifecycle/freshness, historical reads/replay/restart и отсутствие chat/model/dispatch/closure side effects.

Повтор из корня с собственным уникальным SessionId:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId <session-id> -Command '& ./.agent-work/tasks/rule-driven-review/verify-stage-rule-finding-recheck-jobs.ps1'
```

Runner включает adapter/fix-claim/assessment и выбранные прежние регрессии с прежним видимым Google Chrome. Установленное приложение и пользовательская БД не обновляются.

Текущая проверка: focused HTTP/SQLite `742cfe4048264510b4a407e5fcdb9c71` — PASS. Полный runner `9b0d55fae3414f2086bd68253162509e` повторно прошёл новый smoke (evidence `artifacts/stage-rule-finding-recheck-jobs/c2e9239385a148ab90973fd80c8d2796`), но остановился в прежнем native cancellation test на гонке типов fail-closed исключений (BSR-000309). Полный PASS пока не подтверждён, тест не пропускался.

После отдельной ITR-032 тест отмены адресно PASS без изменения production semantics. HTTP jobs smoke теперь получает все selection hashes через настоящий `GET .../input-state`, не через in-process обход. Выполняется полный повтор с этим путём и исходной cancellation проверкой.

Полный повтор `bca84732a8c24ac1ad34b091e0cc65c2` — PASS, включая настоящий HTTP preflight/POST/read/replay, stable assignment/restart, исправленный cancellation test и все выбранные прежние регрессии. Evidence `artifacts/stage-rule-finding-recheck-jobs/e68b8d4fd4bf47b6bccf89f5c27f8a29`; before/after restart совпадают, исходные findings/blockers остаются видимы в assessment. BSR-000309 resolved. Подготовка не стала dispatch/результатом/закрытием.
