# Структурная валидация отчётов проверяющего

После [dispatch](todograph-stage-rule-dispatch.md) host может проверить сохранённый `AnswerSaved` и записать immutable receipt `WellFormed` либо `Invalid`. Валидация не вызывает модель, не исправляет raw answer и не включает stage gate.

**WellFormed означает только корректную структуру и ссылки на существующие закреплённые фрагменты.** Это не доказательство правильности вывода, одобрение человека или успешная Behavior/Execution проверка. `NoViolation`, `Violation`, `NotApplicable`, `Blocked` сохраняются как разные модельные мнения. Отдельный слой [явных решений оператора](todograph-stage-rule-decisions.md) фиксирует неприменимость и разбор находок; исправления, достаточность доказательств и gate не подменяются структурным receipt.

## API

Префикс:

```text
/api/projects/{projectId}/tasks/{taskId}/process-runs/{runId}/stage-executions/{executionId}/rule-checks/attempts/{roundId}/dispatch/{attemptId}/validation
```

- `POST` принимает только обязательный `expectedAnswerSha256`: SHA256 **декодированного текста** `answerText` в UTF-8, не SHA JSON-экранированного представления поля и не внутренний dispatch checksum. Отчёт/outcome/решения клиент передавать не может.
- `GET` читает существующий receipt; при его отсутствии и наличии подходящего source answer — 404. Отсутствующий `AnswerSaved`/непоставленная попытка — 409. Чужие project/task/run/execution/round/attempt — 404; sibling attempt никогда не возвращает чужой receipt.
- Ответ содержит `attemptId`, `roundId`, `createdAt`, `contractVersion`, `inputsSha256`, `answerSha256`, `structuralStatus`, `report`, `errorCode`. Все ответы `no-store`.
- `WellFormed`: typed `report`, `errorCode: null`.
- `Invalid`: `report: null`, стабильный диагностический `errorCode`; сырой ответ сохраняется в dispatch без переписывания. Это HTTP 200 с результатом анализа, не транспортная ошибка и не фиктивный Blocked/NoViolation.
- Другой expected hash, повреждения источников/receipt или недопустимое новое lifecycle/freshness — 409. Некорректный request JSON/лишние поля — 400.

Одна immutable запись на AttemptId. Новая запись разрешена только для current dispatched round, активного текущего execution неархивной задачи, свежих DB/file editions и без блокирующего supplement. Сначала проверяются все прежние jobs/attempts/dispatch checksums и точная ownership/source identity.

Повтор того же запроса и GET уже сохранённого receipt возвращают историческую запись после stop/supersession/file removal/restart, не перечитывая живые файлы и не активируя работу. Историческое чтение не утверждает текущую свежесть или применимость мнения. Изменённый source answer не переопределяет прежний receipt даже при согласованно пересчитанном dispatch checksum.

## Что проверяет `stage-rule-report-validation-v1`

В raw JSON обязательны ровно восемь root-полей:

```json
{
  "attemptId": "<точный UUID>",
  "checkId": "<точный UUID>",
  "requirementKey": "stage:A",
  "inputsSha256": "<точный hash пакета>",
  "outcome": "NoViolation",
  "summary": "Смысловое мнение проверяющего",
  "evidence": [{ "path": "files/src/example.cs", "offset": 0, "length": 1 }],
  "findings": []
}
```

- Case-sensitive имена полей; missing/extra и duplicate/case-alias поля запрещены на root и во вложенных objects. Markdown fences, несколько JSON-документов, null/массив вместо объекта не принимаются.
- Outcome — точная строка `NoViolation|Violation|NotApplicable|Blocked`. Числа, варианты регистра, неизвестные/комбинированные значения запрещены.
- Все четыре identity-поля совпадают с host assignment и pinned input, без подмены namespace stage/project или inference по одинаковому RuleId/тексту.
- Summary непустой, до 16000 UTF-16 символов. Evidence/findings — обязательные массивы, до 100 элементов каждый; null-элементы запрещены. Общий raw ответ — до 100000 символов, depth до 32.
- Каждый не-Blocked outcome требует хотя бы один evidence. Blocked может не иметь evidence, но если ссылки есть, они тоже валидируются.
- Violation требует findings, другие outcomes не могут их содержать. Finding имеет ровно `id`, `description`, `location`; UUID непуст и уникален внутри отчёта, description непуст до 16000 символов. Location имеет ту же форму, что evidence. Смысловые дубли разных правил не объединяются.
- Evidence/location имеет ровно `path`, `offset`, `length`. Path совпадает с **exact виртуальным путём**, реально предоставленным native material tools: `materials/task-stage.json`, `rules/assignment.json`, `files/<выбранный путь>`. Живые абсолютные пути, traversal, другие файлы и регистровые alias не разрешаются.
- Offset/length — Int32, offset ≥ 0, length > 0. Сумма считается в Int64 и должна попадать в UTF-16 длину сохранённого текста. Пустые/выходящие за границы/переполняющиеся диапазоны не принимаются.

Parser переиспользует типы `RuleCheckOutcome`, `RuleReviewEvidence`, `RuleReviewFinding`, но не старый project-wide gate и не его решения. Stage-owned nullable verification kind не меняется, модель не может прислать собственную классификацию вместо закреплённой.

Проверка границы текста **не проверяет**, подтверждает ли эта цитата вывод. Например, ссылка на фрагмент JSON технически существует, но может не доказывать поведение приложения. Нет автоматической проверки достоверности утверждений в журналах, визуального прочтения изображения/base64, выполнения тестов или человеческого подтверждения NotApplicable. Эти ограничения не маскируются структурным WellFormed.

Основные error codes: `InvalidSize`, `InvalidShape`, `DuplicateField`, `InvalidOutcome`, `InvalidJson`, `ForeignIdentity`, `InvalidSummary`, `MissingEvidence`, `InvalidFindings`, `InvalidFinding`, `InvalidEvidenceRange`. В receipt не сохраняется произвольный текст исключения с содержимым модели.

## Хранение и целостность

Additive migration `20261117175504_ValidateStageRuleReports` создаёт `stage_rule_report_validations` с PK AttemptId и FK к dispatch attempt/immutable round. Хранятся source ChatId, input hash, plain raw hash, bound dispatch answer checksum, версия валидатора, время, structural status, canonical typed report либо error code и общий checksum receipt.

Создание выполняется в одной SQLite-транзакции. После записи читается фактическая строка, проверяются её checksum/связи и соответствие тому же raw answer; перед commit повторяется проверка свежести. SQL ошибка, пропавшая либо изменённая INSERT-trigger строка или замеченное изменение выбранного файла между preflight и commit откатывают запись.

Read/replay перепроверяет источник, receipt metadata/checksum и воспроизводит результат parser по закреплённому пакету. Повреждения не чинятся и не регенерируют результат. Raw AnswerSaved/phase, task log, stage lifecycle и модельные findings/outcome не переписываются. Checksums — контроль целостности, не подпись против оператора, способного согласованно переписать/удалить всю БД.

## Проверка

`tests/StageRuleReportsSmoke` включает pure parser negatives и настоящий HTTP/SQLite через production dispatch/validation services, с управляемым checker без живой модели. Два host, readback rollback, replay/restart, source/receipt tamper, ownership и lifecycle/freshness проверяются отдельно от semantic оценки.

Повтор из корня:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId rule-review-design-7e81a4cf -Command '& ./.agent-work/tasks/rule-driven-review/verify-stage-rule-reports.ps1'
```

Runner также запускает выбранные прежние dispatch/attempts/jobs/plan/capture/recovery/resume/native/storage/collector/review регрессии и прежние сценарии видимого Google Chrome. Нового UI и изменений установленного приложения/пользовательской БД нет. Семантическое принятие результата и gate этим срезом не утверждаются.

Подтверждённый прогон 2026-11-17: полный runner `e0cc335a69544d629950d9100ed999dd` — PASS. Evidence `artifacts/stage-rule-reports/0341110d3d6040e9b1647b355cdfceb3`; `before-restart.json` и `after-restart.json` точно совпадают. Проверены schema/type/identity/range/findings negatives, immutable WellFormed/Invalid без model retry, два host, source/receipt corruption, lifecycle/history/restart и SQL/readback/file-race rollback. Структурная корректность не подтверждает semantic истинность отчёта или разрешение перехода.
