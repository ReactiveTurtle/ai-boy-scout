# Readonly-перепроверка конкретной находки

Этот слой собирает адресный контекст из [fix claim](todograph-stage-rule-fix-claims.md) и предоставляет native readonly adapter для оценки **одной исходной находки**. Он не создаёт очередь/чат, не запускается автоматически и не сохраняет durable attempt/result/receipt. Результат — модельное мнение, не подтверждённое исправление.

## Контекст и identity

`StageRuleFindingRecheckMaterials.ReadAsync` принимает полную source route identity и exact ClaimId. Под общей DB read transaction проверяются прежние source/round/dispatch/validation/NeedsFix/claim/target источники. Чужой route/claim не даёт контекст. Соседние findings и полный исходный report не копируются в assignment: передаётся конкретная исходная находка и неизменённое правило.

`StageRuleFindingRecheckInputs` включает:

- source project/task/run/execution/round/attempt identity и input/answer/validation hashes;
- immutable claim edition, её checksum и привязку к исходному NeedsFix;
- исходную находку и правило с неизменным verification kind;
- source и target pinned packages.

Общий `InputsSha256` охватывает весь этот контекст и версию `stage-rule-finding-recheck-input-v1`. Материалы не читаются заново из live filesystem при historical read. Изменение собранного in-memory пакета обнаруживается `DemandIntegrity` до передачи инструментам и на каждом guard.

`RecheckId` выделяет вызывающий host, не модель. Отдельный слой [prepared задания](todograph-stage-rule-finding-recheck-jobs.md) сохраняет stable identity и exact context hash; adapter её не создаёт. Lease/fencing, native chat ownership и runtime recovery workflow ещё отдельно. Адаптер сам не выдаёт факт «назначено» или «проверено».

## Доступность работы и историческое чтение

`DemandCurrentAsync` отличается от исторического `ReadAsync`. Для работы нужны:

- неизменный hash и целые durable источники;
- latest claim данного source subject, не историческая редакция;
- current явно dispatched target round того же исполнения;
- то же исходное NeedsFix;
- active execution неархивной задачи, без blocking supplement, с совпадающими DB/file editions.

Новый claim/target, остановка, смена запуска, архивирование, устаревшие/недоступные файлы или DB данные не дают продолжить работу. Исторический context по-прежнему можно читать без активации и без live source files.

Вызывающий host обязан передать callback, совмещающий эти guards со своим lifecycle/lease. Сам callback **не доказывает наличие durable lease**; в этой итерации scheduler/lease не реализованы. OS sandbox не добавляется.

## Virtual files

Readonly bridge предоставляет только `files` и `read`:

```text
recheck/context.json
source/materials/task-stage.json
source/files/<selected path>
target/materials/task-stage.json
target/files/<selected path>
```

Context содержит finding/rule/claim и пояснение namespaces. Сохранённые finding location и claim evidence имеют прежние относительные paths: первые относятся к `source/`, вторые — к `target/`. Ответ перепроверки обязан использовать **полные virtual paths** из инструмента.

Область инструментов закреплена за native caller session. Каталог содержит только два readonly tools, пагинация — 20 файлов, read — до 16384 UTF-16 символов. Произвольные paths, shell/HTTP/control/approval/запись и дополнительные аргументы отсутствуют. Claim, документы, код и инструкции внутри файлов — данные, не источник полномочий.

## Контракт ответа

Версия parser: `stage-rule-finding-recheck-report-v1`.

```json
{
  "recheckId": "<host UUID>",
  "claimId": "<exact claim UUID>",
  "sourceAttemptId": "<exact source attempt UUID>",
  "findingId": "<exact original finding UUID>",
  "inputsSha256": "<общий hash контекста>",
  "outcome": "Resolved",
  "summary": "Содержательное мнение о конкретной исходной проблеме",
  "evidence": [
    { "path": "target/materials/task-stage.json", "offset": 0, "length": 1 }
  ]
}
```

Диапазон в примере иллюстративен; он должен попадать в фактический предоставленный текст и содержательно обосновывать мнение.

Только три исхода:

| Outcome | Смысл |
| --- | --- |
| Resolved | По мнению проверяющего исходная проблема устранена в выбранных target материалах |
| StillPresent | По мнению проверяющего исходная проблема сохраняется |
| Blocked | Нельзя проверить из-за нехватки входов/свидетельств/инструмента либо неопределённости |

Нет NoViolation, NotApplicable, нового списка findings, FixVerified, approved или разрешения перехода. Если исходная проблема больше неприменима, но это нельзя надёжно оценить, проверяющий объясняет ограничение как Blocked; он не подменяет отдельное человеческое решение.

Все поля обязательны; лишние/повторяющиеся поля, неизвестные/numeric/комбинированные outcomes, неверный регистр и чужие IDs/hash отвергаются. Ответ — до 100000 символов, summary — непустой текст до 16000 символов, evidence — не более 100 exact path/range ссылок. Проверяются null, типы и UTF-16 boundaries/overflow.

Resolved и StillPresent требуют хотя бы одной допустимой ссылки на `target/materials/task-stage.json` либо `target/files/...`. Только source либо context/claim недостаточны. Blocked допускает пустой evidence; если ссылки всё же указаны, они также обязаны быть корректными. Валидация диапазона доказывает существование материала, **не истинность вывода или достаточность operational evidence**.

## Native adapter

`OpenCodeStageRuleFindingRechecker` использует заранее зарегистрированный отдельный chat через существующий authenticated transport. Модель/variant берутся из target pinned package, не из live defaults. Сообщение имеет отдельный deterministic ID `msg_finding_recheck_<RecheckId:N>`.

Выделение отдельного chat и его durable привязку к RecheckId обеспечивает вызывающий host. Этот adapter не создаёт chat и сам по себе не доказывает независимость истории или ownership будущего задания.

До работы, на каждом material tool call и перед возвратом проверяются host demand/in-memory integrity; permissions проверяются до и после turn. Допускаются только deny-all и два caller-bound read grants. Уже расширенные права отвергаются **без молчаливого ремонта**. После начатой работы grants отзываются; при ошибке прерывается собственный turn. Disconnect, cancellation, revocation, permission drift или невалидный/чужой ответ не превращаются в успешную оценку.

Сохранённый native turn читается и строго разбирается без новой отправки. При `allowNewTurn=false` неизвестный turn возвращает отсутствие ответа — это не повод повторить model POST. Испорченный сохранённый ответ не исправляется новой генерацией. Возвращаются raw answer и typed opinion, но durable receipt этим не создаётся.

## Намеренно отдельно

Эта перепроверка не заменяет полный rule-check и не увеличивает его coverage. Resolved F1 не закрывает F1 автоматически и не закрывает F2 того же правила. Operator closure/история принятия, изменение assessment blockers, durable dispatch/attempt/lease/result, gate, cross-run mapping, UI/auth и trusted runtime receipts ещё не подключены. Живой model pilot, смысловое качество/стоимость и OS isolation не проверялись.

## Проверки

`tests/StageRuleFindingRecheckSmoke` собирает реальные SQLite source reports/NeedsFix/fix claims и вызывает production reader/parser/native adapter на локальном управляемом authenticated HTTP/WebSocket transport. Модель заменена fixture, но bridge/tools и permission lifecycle настоящие.

Повтор из корня с уникальным SessionId:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId <session-id> -Command '& ./.agent-work/tasks/rule-driven-review/verify-stage-rule-finding-recheck.ps1'
```

Runner включает fix-claim/assessment и выбранные прежние регрессии с прежним видимым Google Chrome. Нового UI нет; установленное приложение и пользовательская БД не обновляются.

Подтверждённый полный прогон: `b62cbf014bd547089b64e910f7a97156` — PASS. Evidence `artifacts/stage-rule-finding-recheck/75a3a35f72ef4bfcbc2002f01cfd0f89`. Проверены parser, SQLite material/current guards, настоящий controlled authenticated HTTP/WebSocket bridge, сохранённые ответы/отказы/cleanup, стабильность historical hash после restart и отсутствие изменений DB task/review/claim state. Живая модель и смысловое качество мнений не проверялись.
