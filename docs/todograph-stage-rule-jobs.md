# Сохраняемые задания по правилам этапа

На основе [exact execution plan](todograph-stage-rule-plan.md) host может создать отдельный stable `CheckId` на каждый requirement key. Создаётся весь набор атомарно; повтор возвращает прежние batch/check IDs. Проверяющий не передаёт свой сокращённый список.

Это слой **назначения заданий**, не их выполнение. Следующие отдельные слои [закрепляют входы и попытки](todograph-stage-rule-attempts.md) и [явно запускают readonly checker](todograph-stage-rule-dispatch.md). Принятие отчёта и разрешение на переход этапа ещё не подключены. Существующий worker процесса эти операции автоматически не вызывает.

## API

Префикс:

```text
/api/projects/{projectId}/tasks/{taskId}/process-runs/{runId}/stage-executions/{executionId}/rule-checks
```

- `POST` с единственным полем `expectedPlanHash` создаёт полный набор либо возвращает прежний. Request не принимает keys, CheckId, status или содержимое требований; неизвестные поля и пропущенный hash отклоняются.
- `GET` возвращает созданный набор. Если набора нет, возвращает 404, не создавая его.
- Ответ содержит `id`, `createdAt`, закреплённый `plan` и `checks: [{ requirementKey, checkId }]`. Проверки перечислены в порядке требований плана. `Cache-Control: no-store`.
- Чужие project/task/run/execution identities возвращают 404. Неверный expected hash, недопустимый новый lifecycle или повреждённое сохранённое состояние — 409; некорректный request — 400.

Идентичности заданий формирует host. `stage:A` и `project:A` получают разные CheckId; одинаковый текст не объединяется. Содержимое требований не копируется в редактируемые job rows — восстанавливается из immutable run/stage snapshots и проверяется по PlanHash/contract.

## Когда допустима постановка

Новый набор создаётся для текущего execution текущего запуска неархивной задачи в состоянии Running/WaitingForUser/WaitingForFeedback/Blocked. Остановленное/останавливаемое/завершённое/заменённое исполнение и уже пройденный этап не получают новые задания.

Повтор запроса с тем же планом при **уже существующем** наборе — чистый replay. Он возвращает прежние IDs и после stop/advance/switch/archive, ничего не активируя и не возобновляя. GET истории также не меняет работу. Новый execution при повторе этапа имеет отдельный набор; retry/model change/stop-resume того же execution не меняют прежние identity. Поздняя публикация проекта не подменяет pinned требования старого запуска.

Пустой план создаёт отдельную batch с нулём jobs, а не фиктивное выполненное задание. LegacyUnknown, NotPublished и Published/явно пустой проектный набор остаются различимыми в плане. Задания по известным own rules старого запуска не доказывают полноту неизвестных проектных требований. Null verification kind собственных правил не превращается в Source.

## Хранение и полнота

Миграция `20261117150233_AddStageRuleCheckAssignments` добавляет:

- `stage_rule_check_batches`: batch ID, RunId/ExecutionId, PlanHash/contract, время и `AssignmentsSha256`; unique ExecutionId не позволяет создать второй набор для того же исполнения;
- `stage_rule_check_jobs`: CheckId, BatchId и RequirementKey; unique `(BatchId, RequirementKey)` и глобальный PK CheckId обеспечивают разделение identity;
- FK связывают набор с настоящими run/execution, а jobs — с batch. Удаление всего соответствующего run/execution удаляет принадлежащие ему записи; сами операции постановки историю не удаляют.

В общей SQLite-транзакции проверяются ownership, актуальный RunId/ExecutionId/lifecycle и expected plan hash. Затем host создаёт все GUID, вызывает `DemandExactAssignments`, сохраняет header/jobs и **повторно читает фактические строки** до commit. Ошибка, частичная запись или исчезнувший child откатывают всю операцию. Два независимых host сериализуются через SQLite и возвращают один набор, не полагаясь на локальный semaphore.

При каждом read/replay выполняется exact coverage и проверка checksum. `AssignmentsSha256` связывает batch identity, RunId/ExecutionId, PlanHash/contract, время и канонический список key/CheckId (ordinal order). Это обнаруживает и подмену корректного, но другого CheckId, которую одни unique constraints не распознают.

Усечённый/чужой/добавленный job, повреждённый hash/contract или неверная связь с run не чинятся автоматически. Endpoint возвращает конфликт, не выдаёт subset за полный и не генерирует заменяющие ID. Checksum — проверка целостности, не подпись против оператора, способного согласованно переписать всю БД.

## Проверки

`tests/StageRuleCheckJobsSmoke` использует настоящие endpoints, approval API, SQLite и repositories. Два независимых HTTP host проверяют concurrent idempotency. SQL fault и AFTER INSERT удаление child проверяют rollback; corruption fixtures — потерю/лишний/чужой key, пустой/подменённый CheckId, header hash/contract/run и отсутствие автоматического ремонта. Проверяются stop/advance/repeat/archive/completed/superseded/history/restart, пустые/legacy планы и отсутствие запуска агентов. Данные остаются в отдельном `artifacts/stage-rule-jobs/<id>`.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId rule-review-design-7e81a4cf -Command '& ./.agent-work/tasks/rule-driven-review/verify-stage-rule-jobs.ps1'
```

Runner также выполняет выбранные прежние plan/capture/recovery/resume/native/storage/collector/review регрессии. UI заданиями не расширяется; прежние browser-сценарии выполняются в видимом Google Chrome. Установленный TodoGraph, пользовательская БД и живые модели не затрагиваются.

Подтверждённый прогон 2026-11-17: полный runner `f0b00e5e435f45d694c10502bda16ff4` — PASS. Evidence `artifacts/stage-rule-jobs/fd5774050c704c08ac50f4dde0c321f5`; сохранённые `before-restart.json` и `after-restart.json` точно совпадают. Корректность реальных attempts/worker/model dispatch и переходного gate этим результатом не утверждается.
