# Запуск проверяющих правил этапа

Поверх [подготовленных попыток](todograph-stage-rule-attempts.md) host может явно запустить полный закреплённый round. Каждая попытка получает отдельный зарегистрированный readonly чат и одно назначенное правило. Полнотой управляет host, не модель.

## API и активация

Префикс:

```text
/api/projects/{projectId}/tasks/{taskId}/process-runs/{runId}/stage-executions/{executionId}/rule-checks/attempts/{roundId}/dispatch
```

- `POST` принимает только обязательный `expectedInputsSha256`. Состав попыток, модель, файлы, CheckId/AttemptId и ChatId задавать нельзя: они уже закреплены host.
- `GET` читает существующую постановку; не создаёт и не активирует её.
- Ответ: `roundId`, `isCurrent`, `createdAt`, полный `attempts[{attemptId, requirementKey, phase, chatId, error, answerText}]`. `answerText` — **неподтверждённое заключение**, не accepted report. Ответы `no-store`.
- Чужие project/task/run/execution/round дают 404, повреждение/stale/lifecycle/hash mismatch — 409; некорректный JSON/request — 400.

Подготовка пакета и создание jobs сами по себе не запускают checker. Существующий stage worker автоматически эту операцию не вызывает. Новая постановка требует текущего активного execution неархивной задачи, полного неповреждённого batch/round, прежних DB/file editions и отсутствия блокирующих task supplements.

Для batch активен один **явно запущенный** round. Постановка нового round транзакционно меняет предыдущий current на historical и создаёт manifest + все child dispatch rows либо откатывается целиком. Prepare нового round не заменяет работающий dispatch.

Повтор уже поставленного round возвращает сохранённое состояние без новых попыток и без переключения current назад, включая stop/history. Пустой round имеет пустой manifest, не fake outcome. `IsCurrent` не означает достаточность доказательств или разрешение перехода.

## Durable worker и неизвестные исходы

`StageRuleCheckerWorker` выбирает только eligible текущие записи и передаёт их `StageRuleCheckerRunner`. Один host обрабатывает выбранные попытки последовательно; отдельные host согласуются через SQLite CAS lease. Создаются отдельные чаты, а не один агент, выбирающий список правил.

Жизненный цикл:

```text
Queued → CreatingChat → Ready → Sending → AnswerSaved
                         ошибки → Blocked / NeedsReconciliation
```

- Перед внешним созданием чата сохраняется `CreatingChat`. У чата нет parent; заголовок содержит точный AttemptId, каталог взят из pinned input. Используется только `IChatSessions`, сохраняющий связь registered ChatId ↔ native session и создающий deny-all session.
- Возврат из create сохраняет ChatId и `Ready` только под прежними owner/epoch/live lifecycle. Чужие title/directory не принимаются. Чат после ошибки не удаляется компенсацией.
- Перед model POST сохраняется `Sending`. Native message ID стабилен: `msg_stage_rule_<AttemptId:N>`.
- Восстановленный `CreatingChat` переходит в `NeedsReconciliation` без повторного create.
- Восстановленный `Sending` допускает только чтение уже сохранённого ответа. Если ответа нет, требуется сверка; слепой повтор `AnswerAsync` запрещён. Автоматического нового turn или восстановления unknown send предположением «он не дошёл» нет.
- Lease имеет случайного владельца, срок 60 секунд, heartbeat 10 секунд и возрастающий epoch. CAS проверяет owner/epoch/expiry, текущий dispatch и активный run/execution/архивность/supplements. Потерявший lease владелец не может сохранить поздний ответ или освободить чужой lease.
- Host shutdown сохраняет durable фазу для восстановления. Ошибки unknown create/send не ремонтируются автоматически. UI/API ручной сверки в этот срез не входит.

До создания/отправки и перед сохранением ответа выполняется полная проверка integrity и свежести DB/file editions. Чтение материалов инструментами проверяет lease/lifecycle/current-round, но читает только pinned содержимое. Изменение живых данных не подменяет входы модели; позднее заключение не сохраняется как актуальное. Файловая система и SQLite всё ещё не являются общей атомарной транзакцией.

## Native contract и права

`OpenCodeStageRuleChecker` использует registered `ISessionTransport` и существующий authenticated `RuleReviewReadBridge`. Модель получает только одно требование с provenance/citations и неизменным nullable verification kind, точные AttemptId/CheckId/RequirementKey/InputsSha256 и имена двух tools.

Виртуальные материалы:

- `materials/task-stage.json` — закреплённые DB task/stage/log/artifact/comment/image editions;
- `rules/assignment.json` — одно назначенное требование и identity;
- `files/<относительный путь>` — только явно выбранные file editions.

`files` выдаёт страницы по 20 элементов; `read` — UTF-16 фрагменты до 16384 символов по числовому alias. Caller native session привязан к конкретному registered chat. Произвольные пути, посторонние caller/аргументы/tools запрещены. Shell, network, writes, delegation, live FS/control API и runtime execution инструменты не выдаются.

Native session permissions проверяются до работы и после ответа: разрешены deny-all либо deny-all + точные два material grants. Начальная broad policy не сбрасывается молча: adapter отказывает до отправки. После работы grants отзываются; при ошибке/отзыве полномочий прерывается только собственный native turn. Это ограничения инструментария, **не OS-песочница** и не гарантия полной изоляции от native config/автоматических инструкций среды.

Стабильный reply проверяется на JSON envelope, отсутствие повторяющихся полей и точное совпадение четырёх identity-полей. Неподтверждённый текст ограничен 100000 символов. Own verification kind `null` не превращается в Source. Недостаток доказательств должен выражаться Blocked; чтение кода/сборка/ссылка на сессию/base64 не подтверждают runtime или реальные действия.

## Что означает AnswerSaved

Сохранено полученное заключение модели с checksum, привязанным к AttemptId/RoundId/ChatId/InputHash. **Это не успешная проверка.** Отдельная [структурная валидация отчёта](todograph-stage-rule-reports.md) проверяет поля/identity/диапазоны и сохраняет WellFormed/Invalid, не превращая мнение в доказательство. [Явные решения оператора](todograph-stage-rule-decisions.md) отдельно фиксируют неприменимость и разбор находок; смысловая достаточность не доказывается структурой, разрешение перехода этапа ещё не подключено.

Даже raw `NoViolation` или structurally WellFormed не завершают этап, не закрывают findings и не делают набор verified. Отдельные operator actions также не подменяют последующий gate полноты и применимости. Реальная модель/качество/стоимость этим срезом не проверялись.

## Хранение и проверки

Additive migration `20261117173716_DispatchStageRuleCheckers` добавляет:

- `stage_rule_dispatch_rounds`: RoundId, BatchId, current flag, время, dispatch contract, InputsSha256 и checksum полного списка AttemptId. Filtered unique BatchId допускает только один current round;
- `stage_rule_attempt_dispatches`: AttemptId/RoundId, phase, registered ChatId, owner/expiry/epoch, error и raw answer/checksum. PK/FK сохраняют связи; unique ChatId запрещает использовать один чат для разных попыток.

Read/replay требуют exact child coverage и integrity исходных jobs/attempts/input snapshots. Частичная/подменённая постановка не чинится автоматически. Checksum — контроль случайного повреждения, не подпись против оператора БД, который способен согласованно переписать или удалить записи.

`tests/StageRuleDispatchSmoke` проверяет настоящий HTTP/SQLite/production runner с управляемым registered-chat/checker adapter. `tests/RuleReviewNativeSmoke` отдельно проверяет production stage native adapter по настоящим HTTP/WebSocket с authenticated fixture, не живой моделью.

Повтор из корня:

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File scripts/invoke-verify.ps1 -SessionId rule-review-design-7e81a4cf -Command '& ./.agent-work/tasks/rule-driven-review/verify-stage-rule-dispatch.ps1'
```

Runner включает выбранные прежние attempts/jobs/plan/capture/recovery/resume/native/storage/collector/review регрессии и прежние сценарии видимого Google Chrome. Новый UI не добавляется; installed TodoGraph и пользовательская БД не обновляются.

Подтверждённый прогон 2026-11-17: полный runner `e4484259666d4c3e96eeb67846dffbcf` — PASS. Evidence `artifacts/stage-rule-dispatch/45701a932f2c4d6d9f1e99d111027e7d`; сохранённый `dispatch.json` различает recovered AnswerSaved и неизвестный Sending → NeedsReconciliation без повторной отправки. Проверены два host, полная постановка, отдельные чаты/одно правило, stale/stop/supersession/epoch fencing, rollback без потери старого current, read corruption/ownership и native readonly tool/permission contract. Качество реальной модели, принятие semantic report и stage gate этим прогоном не подтверждаются.
