# Точный план проверок конкретного исполнения этапа

`StageRuleCheckPlan` — readonly, детерминированный список требований для одного сохранённого `StageExecution`. Он вычисляется из собственного stage snapshot и [проектного снимка запуска](todograph-run-project-rules.md). Агент не выбирает состав плана и не может сократить его своим ответом.

Сам план — **не результат review и не gate перехода**. Он не требует отдельной таблицы: durable источники уже есть. Отдельные слои [заданий](todograph-stage-rule-jobs.md), [попыток](todograph-stage-rule-attempts.md), [dispatch](todograph-stage-rule-dispatch.md), [structural reports](todograph-stage-rule-reports.md) и [operator decisions](todograph-stage-rule-decisions.md) сохраняют проверяемые источники. [Readonly assessment](todograph-stage-rule-assessment.md) собирает полное известное покрытие и диагностику; переходный gate ещё не подключён.

## Состав

В порядке собственного списка этапа, затем закреплённого проектного списка:

1. Каждое собственное правило выбранного StageId получает ключ `stage:<RuleId>`.
2. Каждое проектное правило, у которого есть binding к этому StageId, получает ключ `project:<RuleId>`.

Одинаковый RuleId из двух источников означает **два пункта**, как и одинаковый текст разных правил. Дедупликации по смыслу/тексту нет. Правила соседних этапов не примешиваются. Если проектное правило привязано к двум этапам, оно присутствует в плане каждого соответствующего execution отдельно.

Пункт содержит key/origin, исходный RuleId и instruction. Для проектного правила сохраняются verification kind, scope, точные цитаты и причина применимости к данному этапу. У собственных правил этих метаданных нет: kind/scope/reason остаются `null`, citations — пустыми. **Null kind не означает Source**; способ проверки этих правил требует отдельного решения перед dispatch.

## Идентичность и неизвестные данные

План содержит contract version (`stage-rule-plan-v1`), RunId/ProcessId/StageId/ExecutionId/ExecutionNumber, состояние выбора проектных правил, identity закреплённой публикации (если она есть), признак явно пустого опубликованного проектного набора и требования. SHA-256 вычисляется по фиксированному JSON этих полей (camelCase, enum names, порядок закреплённых списков).

Model/variant, timing, chat и read-only inference revision старого процесса не входят в требования/identity плана. Смена модели или более позднее уточнение исторической revision не создаёт новый перечень. Новое исполнение повторённого этапа имеет другой ExecutionId и hash; прежнее исполнение сохраняет прежний план. Поздний current проекта не читается.

`ProjectSelection` сохраняет различия:

- `LegacyUnknown` — у старого запуска нет project capture. Показанные own rules не доказывают полноту неизвестных проектных правил;
- `NotPublished` — новый запуск явно закрепил отсутствие публикации;
- `Published` — используется конкретная версия, в том числе с явно пустым проектным набором.

`ProjectSetExplicitlyEmpty` относится ко **всему опубликованному проектному набору**, а не к отсутствию применимых правил на одном этапе. Пустой requirements list не является ни отчётом о проверке, ни разрешением на переход.

## Программная полнота назначений

`DemandExactAssignments(expectedPlanHash, assignments)` требует:

- ожидаемый hash совпадает с host-owned планом;
- для каждого requirement key передан ровно один assignment;
- нет чужих ключей, повторов, пустых CheckId или общего CheckId для разных правил.

Порядок assignments может отличаться от порядка требований. Проверка полноты назначения не оценивает результат, источники runtime, реальное выполнение или допустимость перехода. Пустое назначение к пустому плану структурно корректно, но не означает approval.

## Read API

```text
GET /api/projects/{projectId}/tasks/{taskId}/process-runs/{runId}/stage-executions/{executionId}/rule-plan
```

Доступны текущий и superseded run принадлежащей проекту задачи и его настоящие executions. Чужие project/task/run/execution IDs возвращают 404. Ответ `Cache-Control: no-store`. Endpoint ничего не пишет, не запускает агента и не меняет процесс. Планы не включаются массивом в каждый ProcessRunDto, чтобы не дублировать весь исторический перечень на каждом polling-запросе.

## Проверка

- `tests/StageRuleCheckPlanSmoke`: коллизия ID/одинаковый текст, применимость, виды проверок, immutable lists, пропуски/дубли/чужие keys и CheckId, model/history/inferred-revision hash, новый execution при repeat, три состояния project selection.
- `tests/RunProjectStageRulesSmoke/RulePlans.cs` и `Program.cs`: реальные HTTP/SQLite планы двух этапов, ownership/404/no-store, pinned version после новой публикации/model/retry/resume/restart, старый execution и superseded history, explicit empty/legacy/absent.

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId rule-review-design-7e81a4cf -Command '& ./.agent-work/tasks/rule-driven-review/verify-stage-rule-plan.ps1'
```

Runner также выполняет выбранные прежние capture/recovery/resume/native/storage/collector/review регрессии; browser-регрессии — в видимом Google Chrome. Живая модель, dispatcher, gate, память анализатора и обновление установленного TodoGraph не входят в этот шаг.

Проверено для самого плана 2026-11-17: полный runner `414473e96f284ba6b98d633a58404e8a` PASS; финальный focused Domain + HTTP/SQLite/restart `f9f3ce7c3830474682b244a14ed195a9` PASS. Evidence `artifacts/run-project-stage-rules/8007133fb3274e7a8d66ab584bf77acb`. Новый execution после repeat проверен на уровне Domain; хранение назначений не входило в этот первоначальный срез.

Последующее хранение назначений и HTTP repeat/history проверяются отдельно в `StageRuleCheckJobsSmoke`; это не меняет состав и обязанности самого плана.
